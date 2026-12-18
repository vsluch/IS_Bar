using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Npgsql;

namespace IS_Bar.Analytics;

internal sealed class DashboardBrowser : IDisposable
{
    private const string Origin = "https://is-bar-analytics.local";
    private const string Page = Origin + "/index.html";
    private const string ContentPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data: blob:; base-uri 'none'; form-action 'none'";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, string> AvailableFiles = new()
    {
        ["/index.html"] = "text/html; charset=utf-8",
        ["/dashboard.css"] = "text/css; charset=utf-8",
        ["/dashboard.js"] = "text/javascript; charset=utf-8",
        ["/plotly-basic.min.js"] = "text/javascript; charset=utf-8"
    };

    private static readonly Dictionary<string, string> ExportNames = new()
    {
        ["warehouse"] = "Наличие товаров",
        ["prices"] = "Себестоимость и цена напитков",
        ["suppliers"] = "Цены поставщиков",
        ["transfers"] = "Кадровые переводы",
        ["dashboard"] = "Аналитика ИС Бар"
    };

    private readonly WebView2 browser;
    private readonly AnalyticsStore store;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken token;
    private readonly DispatcherTimer periodicRefresh = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer notificationDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly TaskCompletionSource webReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DashboardFilter? filter;
    private int filterVersion;
    private bool ready;
    private bool refreshing;
    private bool queued;
    private bool exporting;
    private bool disposed;

    internal DashboardBrowser(WebView2 browser, AnalyticsStore store)
    {
        this.browser = browser;
        this.store = store;
        token = lifetime.Token;

        periodicRefresh.Tick += (_, _) => RequestRefresh();
        notificationDelay.Tick += (_, _) =>
        {
            notificationDelay.Stop();
            RequestRefresh();
        };
    }

    internal async Task StartAsync()
    {
        await browser.EnsureCoreWebView2Async();
        token.ThrowIfCancellationRequested();

        var core = browser.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
        core.NavigationCompleted += (_, e) =>
        {
            if (!e.IsSuccess)
                webReady.TrySetException(new InvalidOperationException($"WebView2: {e.WebErrorStatus}"));
        };
        core.WebResourceRequested += ServeAsset;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebMessageReceived += MessageReceived;
        core.Navigate(Page);

        await webReady.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
        ready = true;
        if (Application.Current.TryFindResource("Bar.Text") is SolidColorBrush brush)
        {
            var color = brush.Color;
            Send(new { kind = "appearance", textColor = $"#{color.R:X2}{color.G:X2}{color.B:X2}" });
        }

        periodicRefresh.Start();
        RequestRefresh();
        _ = store.ListenAsync(status => Dispatch(() => Send(new { kind = "connection", status })),
            () => Dispatch(() =>
            {
                if (!notificationDelay.IsEnabled)
                    notificationDelay.Start();
            }), token);
    }

    private void ServeAsset(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = browser.CoreWebView2.Environment;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) ||
            uri.GetLeftPart(UriPartial.Authority) != Origin ||
            !AvailableFiles.TryGetValue(uri.AbsolutePath, out string? type))
        {
            e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }

        string asset = uri.AbsolutePath.TrimStart('/');
        Stream? source = typeof(DashboardBrowser).Assembly.GetManifestResourceStream("Analytics.Web." + asset);
        if (source is null)
        {
            e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        // WebView2 consumes the stream after returning from the event handler.
        string headers = $"Content-Type: {type}\r\nCache-Control: no-store\r\nContent-Security-Policy: {ContentPolicy}";
        e.Response = environment.CreateWebResourceResponse(source, 200, "OK", headers);
    }

    private async void MessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (disposed || e.Source != Page)
            return;

        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var message = document.RootElement;
            switch (GetString(message, "action"))
            {
                case "ready":
                    webReady.TrySetResult();
                    break;
                case "refresh":
                    RequestRefresh();
                    break;
                case "reset":
                    filter = null;
                    filterVersion++;
                    RequestRefresh();
                    break;
                case "filter":
                    if (TryReadFilter(message, out var updated))
                    {
                        filter = updated;
                        filterVersion++;
                        RequestRefresh();
                    }
                    break;
                case "exportPng":
                    await ExportAsync(message, pdf: false);
                    break;
                case "exportPdf":
                    await ExportAsync(message, pdf: true);
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            Debug.WriteLine(ex.GetType().Name);
            Send(new { kind = "error", message = "Не удалось обработать действие на панели." });
        }
    }

    private bool TryReadFilter(JsonElement value, out DashboardFilter result)
    {
        result = new DashboardFilter(null, null, null);
        string? from = GetString(value, "from");
        string? to = GetString(value, "to");
        string? product = GetString(value, "product");
        DateOnly? start = null;
        DateOnly? end = null;
        if (!string.IsNullOrEmpty(from) || !string.IsNullOrEmpty(to))
        {
            const string datePattern = "yyyy-MM-dd";
            if (!DateOnly.TryParseExact(from, datePattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
                !DateOnly.TryParseExact(to, datePattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ||
                !DashboardFilter.IsValidPeriod(first, last))
            {
                Send(new { kind = "error", message = "Проверь обе даты. Начало должно быть не позже конца, период — до 120 месяцев." });
                return false;
            }
            start = first;
            end = last;
        }

        if (product is { Length: > 200 })
            return false;
        result = new DashboardFilter(start, end, product);
        return true;
    }

    private async void RequestRefresh()
    {
        if (!ready || disposed)
            return;
        queued = true;
        if (refreshing)
            return;

        refreshing = true;
        try
        {
            while (queued && !disposed)
            {
                queued = false;
                int version = filterVersion;
                Send(new { kind = "loading" });
                try
                {
                    var snapshot = await store.ReadAsync(filter, token);
                    if (version == filterVersion)
                        Send(new { kind = "snapshot", data = snapshot, updatedAt = DateTimeOffset.Now });
                }
                catch (InvalidOperationException ex)
                {
                    Send(new { kind = "denied", message = ex.Message });
                }
                catch (NpgsqlException ex)
                {
                    Debug.WriteLine(ex);
                    string message = ex is PostgresException pgError
                        ? $"Не удалось получить данные (SQLSTATE {pgError.SqlState})."
                        : "Не удалось подключиться к базе данных. Повторим автоматически.";
                    Send(new { kind = "error", message });
                }
                catch (TimeoutException)
                {
                    Send(new { kind = "error", message = "База не ответила вовремя. Повторим автоматически." });
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            refreshing = false;
        }
    }

    private async Task ExportAsync(JsonElement message, bool pdf)
    {
        if (!ready || exporting)
            return;

        exporting = true;
        string? temporary = null;
        try
        {
            // Return from WebMessageReceived before opening the modal Windows dialog.
            await Dispatcher.Yield(DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();

            string key = GetString(message, "chart") ?? "";
            if (!ExportNames.TryGetValue(key, out string? filename) || (!pdf && key == "dashboard"))
                throw new FormatException("Неизвестный график.");

            byte[]? png = pdf ? null : ReadPng(GetString(message, "data"));
            string extension = pdf ? ".pdf" : ".png";
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить график",
                FileName = filename,
                DefaultExt = extension,
                AddExtension = true,
                Filter = pdf ? "Документ PDF (*.pdf)|*.pdf" : "Изображение PNG (*.png)|*.png"
            };

            bool selected = Window.GetWindow(browser) is Window window
                ? dialog.ShowDialog(window) == true
                : dialog.ShowDialog() == true;
            if (!selected)
            {
                Send(new { kind = "exportResult", message = "Сохранение отменено." });
                return;
            }

            string path = dialog.FileName;
            temporary = Path.Combine(Path.GetDirectoryName(path)!, $".is-bar-{Guid.NewGuid():N}{extension}");
            if (pdf)
            {
                var core = browser.CoreWebView2;
                var settings = core.Environment.CreatePrintSettings();
                settings.Orientation = CoreWebView2PrintOrientation.Landscape;
                settings.PageWidth = 8.27;
                settings.PageHeight = 11.69;
                settings.MarginTop = settings.MarginBottom = 0.32;
                settings.MarginLeft = settings.MarginRight = 0.32;
                settings.ShouldPrintBackgrounds = true;
                settings.ShouldPrintHeaderAndFooter = false;
                if (!await core.PrintToPdfAsync(temporary, settings))
                    throw new IOException("WebView2 не сформировал PDF.");
            }
            else
            {
                await File.WriteAllBytesAsync(temporary, png!, token);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            Send(new { kind = "exportResult", message = pdf ? "PDF сохранён." : "PNG сохранён." });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or FormatException or InvalidOperationException or
                                   System.Runtime.InteropServices.COMException)
        {
            Debug.WriteLine(ex.GetType().Name);
            Send(new { kind = "exportResult", message = "Не удалось сохранить файл. Проверь папку и повтори экспорт.", error = true });
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine(ex.GetType().Name);
                }
            }
            exporting = false;
        }
    }

    private static byte[] ReadPng(string? image)
    {
        const string prefix = "data:image/png;base64,";
        if (image is null || image.Length > 20_000_000 || !image.StartsWith(prefix, StringComparison.Ordinal))
            throw new FormatException("Ожидалось изображение PNG.");

        var data = Convert.FromBase64String(image[prefix.Length..]);
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!data.AsSpan().StartsWith(signature))
            throw new FormatException("Неверная сигнатура PNG.");
        return data;
    }

    private static string? GetString(JsonElement message, string field) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty(field, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private void Send(object message)
    {
        if (!ready || disposed)
            return;
        try
        {
            browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonOptions));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Debug.WriteLine(ex.GetType().Name);
        }
    }

    private void Dispatch(Action action)
    {
        if (token.IsCancellationRequested)
            return;
        browser.Dispatcher.InvokeAsync(() =>
        {
            if (!disposed)
                action();
        });
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        lifetime.Cancel();
        periodicRefresh.Stop();
        notificationDelay.Stop();
        browser.Dispose();
        lifetime.Dispose();
    }
}
