using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Npgsql;

namespace IS_Bar.Documents;

public partial class DocumentView : UserControl
{
    private sealed record Choice(string Label, string Key, int Id = 0);
    private readonly ReportAccess access;
    private ReportDefinition? report;

    internal DocumentView(ReportAccess access)
    {
        this.access = access;
        InitializeComponent();
    }

    internal async Task InitializeAsync()
    {
        var allowed = await access.GetAllowedReportsAsync();
        if (access.EntryPoint == nameof(DocumentModule.CustomQuery))
        {
            TitleText.Text = "SQL-запрос";
            SqlPanel.Visibility = Visibility.Visible;
            SourceBox.ItemsSource = allowed;
            SourceBox.SelectedIndex = 0;
            return;
        }

        report = ReportAccess.FindReport(allowed, access.EntryPoint);
        TitleText.Text = report.Title;
        if (report.EntryPoint is nameof(DocumentModule.Suppliers) or nameof(DocumentModule.Recipes))
            await LoadChoicesAsync(report);

        if (report.EntryPoint is not (nameof(DocumentModule.Suppliers) or nameof(DocumentModule.Recipes)) ||
            FilterBox.SelectedItem is Choice)
            await RunAsync();
    }

    private async Task LoadChoicesAsync(ReportDefinition definition)
    {
        bool suppliers = definition.EntryPoint == nameof(DocumentModule.Suppliers);
        FilterPanel.Visibility = Visibility.Visible;
        FilterLabel.Content = suppliers ? "Товар" : "Напиток или закуска";

        var table = await access.ReadTableAsync(reports =>
        {
            var allowed = ReportAccess.FindReport(reports, definition.EntryPoint);
            string sql = suppliers
                ? "SELECT product FROM public.bar_stock ORDER BY product"
                : $"""
                    SELECT DISTINCT category, item, portion, item_id
                    FROM public.{allowed.Source}
                    ORDER BY category, item, portion, item_id
                    """;
            return new ReportQuery(sql, []);
        });

        var choices = table.Rows.Cast<DataRow>().Select(row => suppliers
            ? new Choice((string)row[0], (string)row[0])
            : new Choice($"{row[0]} — {row[1]} ({row[2]})", (string)row[0], (int)row[3]));
        FilterBox.ItemsSource = choices.ToArray();
        FilterBox.SelectedIndex = 0;

        if (FilterBox.SelectedItem is null)
            SetStatus(suppliers ? "Справочник товаров пока пуст." : "Каталог пока пуст.");
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SourceBox.SelectedItem is ReportDefinition selected)
        {
            ColumnNames.Text = string.Join(Environment.NewLine,
                selected.Columns.Select(column => $"{column.Header} — {column.Name}"));
            SqlText.Text = $"SELECT * FROM {selected.QueryName} LIMIT 100;";
        }
    }

    private async void RunClick(object sender, RoutedEventArgs e) => await RunAsync();

    private async Task RunAsync()
    {
        Inputs.IsEnabled = false;
        ExportButton.IsEnabled = false;
        ResultsGrid.ItemsSource = null;
        ResultsGrid.Columns.Clear();
        SetStatus("Выполняется запрос…");

        try
        {
            var selected = FilterBox.SelectedItem as Choice;
            string sqlInput = SqlText.Text;
            var table = await access.ReadTableAsync(allowed => BuildQuery(allowed, selected, sqlInput));
            foreach (DataColumn column in table.Columns)
            {
                ResultsGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = column.Caption,
                    SortMemberPath = column.ColumnName,
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                    MinWidth = 100,
                    Binding = new Binding($"[{column.ColumnName}]")
                    {
                        TargetNullValue = "—",
                        Converter = new DatabaseCellConverter()
                    }
                });
            }

            ResultsGrid.ItemsSource = table.DefaultView;
            ExportButton.IsEnabled = true;
            SetStatus(table.Rows.Count == 0 ? "Нет строк по выбранным условиям." : $"Строк: {table.Rows.Count:N0}");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            SetStatus(ex.Message, error: true);
        }
        catch (NpgsqlException ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            string message = ex switch
            {
                PostgresException { SqlState: PostgresErrorCodes.QueryCanceled } =>
                    "Запрос занял слишком много времени. Уточните условия.",
                PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege } =>
                    "База данных отклонила запрос из-за недостаточных прав (SQLSTATE 42501).",
                PostgresException error =>
                    $"Не удалось выполнить запрос к базе данных (SQLSTATE {error.SqlState}).",
                _ => "Не удалось подключиться к базе данных."
            };
            SetStatus(message, error: true);
        }
        finally
        {
            Inputs.IsEnabled = true;
        }
    }

    private ReportQuery BuildQuery(
        IReadOnlyList<ReportDefinition> allowed, Choice? selected, string input)
    {
        if (report is null)
            return ManualQuery.Build(input, allowed);

        var definition = ReportAccess.FindReport(allowed, report.EntryPoint);
        string columns = string.Join(", ", definition.Columns.Select(column => column.Name));
        string sql = $"SELECT {columns} FROM public.{definition.Source}";
        IReadOnlyList<object> parameters = [];
        if (definition.EntryPoint == nameof(DocumentModule.Suppliers))
        {
            if (selected is null)
                throw new InvalidOperationException("Выберите товар.");
            sql += " WHERE product = @p0";
            parameters = [selected.Key];
        }
        else if (definition.EntryPoint == nameof(DocumentModule.Recipes))
        {
            if (selected is null)
                throw new InvalidOperationException("Выберите напиток или закуску.");
            sql += " WHERE category = @p0 AND item_id = @p1 AND ingredient IS NOT NULL";
            parameters = [selected.Key, selected.Id];
        }

        sql += $" ORDER BY {definition.OrderBy} LIMIT {ReportAccess.MaximumRows + 1}";
        return new ReportQuery(sql, parameters, definition);
    }

    private async void ExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить документ",
            Filter = "Книга Excel (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = report?.Title ?? "Результат SQL-запроса"
        };
        bool accepted = Window.GetWindow(this) is Window window
            ? dialog.ShowDialog(window) == true
            : dialog.ShowDialog() == true;
        if (!accepted)
            return;

        Inputs.IsEnabled = false;
        try
        {
            var columns = ResultsGrid.Columns.OrderBy(column => column.DisplayIndex).ToArray();
            var headers = columns.Select(column => column.Header?.ToString() ?? "").ToArray();
            var order = columns.Select(column => column.SortMemberPath).ToArray();
            var rows = ResultsGrid.Items.OfType<DataRowView>()
                .Select(row => order.Select(column => row[column]).ToArray()).ToArray();
            await Task.Run(() => WorkbookExport.Write(dialog.FileName, headers, rows));
            SetStatus($"Сохранено в Excel. Строк: {rows.Length:N0}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            SetStatus("Не удалось сохранить файл. Проверьте папку и закройте книгу, если она открыта.", error: true);
        }
        finally
        {
            Inputs.IsEnabled = true;
        }
    }

    private void SetStatus(string status, bool error = false)
    {
        StatusText.Text = status;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, error ? "Bar.ErrorText" : "Bar.MutedText");
    }

    private sealed class DatabaseCellConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter,
            System.Globalization.CultureInfo culture) => value is DBNull ? null : value;

        public object ConvertBack(object value, Type targetType, object parameter,
            System.Globalization.CultureInfo culture) => Binding.DoNothing;
    }
}
