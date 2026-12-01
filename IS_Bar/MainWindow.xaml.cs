using Npgsql;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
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
        JOIN public.user_permissions p ON p.menu_app_item_id = m.id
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
            MessageBox.Show(this, "Не удалось загрузить меню из базы данных.");
            return;
        }

        var itemsById = rows.ToDictionary(
            row => row.Id,
            row => new MenuItem { Header = row.Title });

        MainMenu.Items.Clear();

        foreach (var row in rows)
        {
            var item = itemsById[row.Id];

            if (row.DllName is string dllName &&
                    dllName == "IS_Bar.References.dll" &&
                    row.FunctionName is string functionName)
            {
                item.Click += async (_, _) => await OpenTableAsync(dllName, functionName);
            }

            if (row.ParentId == null)
                MainMenu.Items.Add(item);
            else if (itemsById.TryGetValue(row.ParentId.Value, out var parent))
                parent.Items.Add(item);
        }
    }


    private async Task OpenTableAsync(string dllName, string functionName)
    {

        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, dllName);
            var assembly = Assembly.LoadFrom(path);
            var module = assembly.GetType("IS_Bar.References.ReferenceModule");
            var method = module?.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException("IS_Bar.References.ReferenceModule", functionName);

            var loadView = method.CreateDelegate<Func<string, Task<UserControl>>>();
            TableContent.Content = await loadView(App.ConnectionString);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            MessageBox.Show(this, "Не удалось открыть таблицу.");
        }
    }
}