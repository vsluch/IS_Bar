using IS_Bar.Presentation;
using Npgsql;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace IS_Bar;


public partial class MainWindow : Window
{
    private readonly int _userId;
    private readonly List<MenuItem> _activeMenuItems = new();
    private bool _isClosed;
    private int _viewRequest;

    public MainWindow(int userId)
    {
        _userId = userId;
        InitializeComponent();
    }


    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        const string sql = """
        SELECT m.id, m.parent_id, m.title, m.dll_name, m.function_name
        FROM public.menu_app_items m
        JOIN public.effective_user_permissions p ON p.menu_app_item_id = m.id
        WHERE p.user_id = @userId AND p.r = TRUE
        ORDER BY m.display_order, m.id
        """;

        var rows = new List<(int Id, int? ParentId, string Title, string? DllName, string? FunctionName)>();

        try
        {
            await using var connection = new NpgsqlConnection(App.ConnectionString);
            await connection.OpenAsync();

            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("userId", _userId);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                int? parentId = reader.IsDBNull(1) ? null : reader.GetInt32(1);
                rows.Add((reader.GetInt32(0),
                            parentId,
                            reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.IsDBNull(4) ? null : reader.GetString(4)));
            }
        }
        catch (NpgsqlException)
        {
            if (!_isClosed)
            {
                WorkspaceHint.Text = "Не удалось загрузить меню.";
                BarDialog.Show(this, "Не удалось загрузить меню из базы данных.");
            }
            return;
        }

        if (_isClosed)
            return;

        var itemsById = rows.ToDictionary(
            row => row.Id,
            row => new MenuItem { Header = row.Title });

        MainMenu.Items.Clear();

        foreach (var row in rows)
        {
            var item = itemsById[row.Id];
            item.SetResourceReference(StyleProperty, "Bar.MenuItemStyle");

            if (row.DllName is string dllName &&
                    GetModuleTypeName(dllName) is not null &&
                    row.FunctionName is string functionName)
            {
                item.Click += async (_, args) =>
                {
                    args.Handled = true;
                    await OpenTableAsync(dllName, functionName, row.Id, item);
                };
            }

            if (row.ParentId == null)
            {
                item.Icon = FindResource(GetMenuIconKey(row.Title));
                MainMenu.Items.Add(item);
            }
            else if (itemsById.TryGetValue(row.ParentId.Value, out var parent))
                parent.Items.Add(item);
        }

        WorkspaceHint.Text = MainMenu.Items.Count > 0
            ? "Выберите раздел в верхнем меню."
            : "Для вашей роли нет доступных разделов.";
    }


    private static string GetMenuIconKey(string title) => title.Trim().ToLowerInvariant() switch
    {
        "справочники" => "Bar.Icon.Directories",
        "производство" => "Bar.Icon.Production",
        "документы" => "Bar.Icon.Documents",
        "аналитика" => "Bar.Icon.Analytics",
        "разное" => "Bar.Icon.Settings",
        "справка" => "Bar.Icon.Help",
        _ => "Bar.Icon.Section"
    };

    private static string? GetModuleTypeName(string dllName) => dllName switch
    {
        "IS_Bar.References.dll" => "IS_Bar.References.ReferenceModule",
        "IS_Bar.Documents.dll" => "IS_Bar.Documents.DocumentModule",
        "IS_Bar.Analytics.dll" => "IS_Bar.Analytics.AnalyticsModule",
        "IS_Bar.Settings.dll" => "IS_Bar.Settings.SettingsModule",
        "IS_Bar.Help.dll" => "IS_Bar.Help.HelpModule",
        _ => null
    };

    private async Task OpenTableAsync(string dllName, string functionName, int menuItemId, MenuItem menuItem)
    {
        string? moduleType = GetModuleTypeName(dllName);
        if (moduleType is null)
            return;

        int request = ++_viewRequest;
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, dllName);
            var assembly = Assembly.LoadFrom(path);
            var module = assembly.GetType(moduleType);

            var method = module?.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException(moduleType, functionName);

            var loadView = method.CreateDelegate<Func<string, int, int, Task<UserControl>>>();
            var view = await loadView(App.ConnectionString, _userId, menuItemId);

            if (!_isClosed && request == _viewRequest)
            {
                TableContent.Content = view;
                SetActiveMenuItem(menuItem);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);

            if (!_isClosed && request == _viewRequest)
            {
                string details = ex is PostgresException databaseError
                    ? $" Код PostgreSQL: {databaseError.SqlState}."
                    : "";
                BarDialog.Show(this, "Не удалось открыть выбранный раздел." + details);
            }
        }
    }

    private void SetActiveMenuItem(MenuItem menuItem)
    {
        foreach (var item in _activeMenuItems)
            item.ClearValue(TagProperty);

        _activeMenuItems.Clear();

        for (MenuItem? item = menuItem;
             item is not null;
             item = ItemsControl.ItemsControlFromItemContainer(item) as MenuItem)
        {
            item.Tag = "Active";
            _activeMenuItems.Add(item);
        }
    }


    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).SignOut(this);
    }
    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        base.OnClosed(e);
    }
}
