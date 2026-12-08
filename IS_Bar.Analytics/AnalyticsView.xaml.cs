using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace IS_Bar.Analytics;

public partial class AnalyticsView : UserControl
{
    private readonly AnalyticsStore store;
    private DashboardBrowser? session;

    internal AnalyticsView(AnalyticsStore store)
    {
        this.store = store;
        InitializeComponent();
    }

    private async void ViewLoaded(object sender, RoutedEventArgs e)
    {
        if (session is not null)
            return;

        var browser = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                Language = "ru-RU",
                UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "IS_Bar", "AnalyticsWebView")
            }
        };
        var current = new DashboardBrowser(browser, store);
        session = current;
        WebHost.Content = browser;
        WebHost.Visibility = Visibility.Visible;
        StartupStatus.Text = "Открывается аналитика…";
        StartupStatus.Visibility = Visibility.Visible;

        try
        {
            await current.StartAsync();
            if (session == current)
                StartupStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (session != current)
                return;

            Debug.WriteLine(ex);
            current.Dispose();
            WebHost.Content = null;
            WebHost.Visibility = Visibility.Hidden;
            StartupStatus.Text = ex is WebView2RuntimeNotFoundException
                ? "Для аналитики установи Microsoft Edge WebView2 Runtime и заново открой раздел."
                : "Не удалось открыть панель аналитики. Закрой раздел и попробуй открыть его снова.";
        }
    }

    private void ViewUnloaded(object sender, RoutedEventArgs e)
    {
        var current = session;
        session = null;
        current?.Dispose();
        WebHost.Content = null;
        WebHost.Visibility = Visibility.Hidden;
    }
}
