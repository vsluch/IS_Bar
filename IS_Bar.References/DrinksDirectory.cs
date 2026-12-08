using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Npgsql;
using System.Collections.ObjectModel;

namespace IS_Bar.References;

internal static partial class DrinksDirectory
{
    private sealed record Catalog(
        string Table, string RecipeTable, string RecipeKey, string ItemName, string RecipeTitle);

    private static readonly Catalog Drinks = new(
        "public.drinks", "public.ingredients_drinks", "drink_id", "напиток", "Состав напитка");

    private static readonly Catalog Dishes = new(
        "public.dishes", "public.ingredients_dishes", "dish_id", "закуску", "Состав закуски");

    internal static async Task<UserControl> OpenAsync(
        string connectionString, int userId, int menuItemId, string title,
        bool isDish = false, bool editCatalog = false)
    {
        var catalog = isDish ? Dishes : Drinks;
        var rows = new ObservableCollection<DrinkRow>();
        var view = new TableView { DataContext = rows };
        view.TableTitle.Text = title;
        view.SearchLabel.Content = "_Поиск по названию";
        view.DetailsButton.Content = "Состав";
        view.DetailsButton.Visibility = Visibility.Visible;

        var access = await LoadCatalogAsync(connectionString, userId, menuItemId, catalog, rows);
        bool canAdd = editCatalog && access.Add;
        bool canEdit = editCatalog && access.Edit;
        bool canDelete = editCatalog && access.Delete;

        view.AddRecordButton.Visibility = canAdd ? Visibility.Visible : Visibility.Collapsed;
        view.EditRecordButton.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        view.DeleteRecordButton.Visibility = canDelete ? Visibility.Visible : Visibility.Collapsed;

        AddColumn(view, "Код", nameof(DrinkRow.Id), 65);
        AddColumn(view, isDish ? "Закуска" : "Напиток", nameof(DrinkRow.Name), 205);
        AddColumn(view, "Порция", nameof(DrinkRow.ServingSize), 110);
        if (!isDish)
        {
            AddColumn(view, "Ёмкость", nameof(DrinkRow.Container), 165);
            AddColumn(view, "Крепость, %", nameof(DrinkRow.Strength), 120, "0.##");
        }
        AddColumn(view, isDish ? "Цена" : "Расчётная цена", nameof(DrinkRow.Price), 135, "N2");
        ConfigureSearch(view, rows, row => row.Name);

        bool busy = false;
        view.RecordsGrid.SelectionChanged += (_, _) => UpdateButtons();
        view.AddRecordButton.Click += async (_, _) => await ShowEditorAsync(null);
        view.EditRecordButton.Click += async (_, _) =>
        {
            if (view.RecordsGrid.SelectedItem is DrinkRow selected)
                await ShowEditorAsync(selected);
        };

        view.DeleteRecordButton.Click += async (_, _) =>
        {
            if (!canDelete || busy || view.RecordsGrid.SelectedItem is not DrinkRow selected ||
                Window.GetWindow(view) is not Window owner)
                return;

            if (BarDialog.Show(owner, $"Удалить {catalog.ItemName} «{selected.Name}»?", title,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            busy = true;
            UpdateButtons();
            try
            {
                string usageSql = $"SELECT EXISTS (SELECT 1 FROM {catalog.RecipeTable} WHERE {catalog.RecipeKey} = @rowId)";
                var result = await ReferenceModule.DeleteRowAsync(
                    connectionString, userId, menuItemId, catalog.Table, selected.Id, selected.Name,
                    usageSql, selected.Version);
                if (result == ReferenceModule.DeleteResult.Deleted)
                    rows.Remove(selected);
                else if (owner.IsVisible && view.IsVisible)
                    BarDialog.Show(owner, result == ReferenceModule.DeleteResult.InUse
                        ? "Сначала удалите ингредиенты из состава выбранной позиции."
                        : "Запись изменилась или недоступна. Откройте справочник заново.", title);
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (owner.IsVisible && view.IsVisible)
                    BarDialog.Show(owner, "Не удалось удалить запись.", title);
            }
            finally
            {
                busy = false;
                UpdateButtons();
            }
        };

        view.DetailsButton.Click += async (_, _) =>
        {
            if (busy || view.RecordsGrid.SelectedItem is not DrinkRow selected ||
                Window.GetWindow(view) is not Window owner)
                return;

            busy = true;
            UpdateButtons();

            try
            {
                await ShowRecipeAsync(view, owner, connectionString, userId, menuItemId, selected.Id, catalog);
                if (!isDish && view.IsVisible && owner.IsVisible)
                {
                    var refreshed = new List<DrinkRow>(1);
                    await using var connection = new NpgsqlConnection(connectionString);
                    await connection.OpenAsync();
                    await LoadCatalogRowsAsync(connection, userId, menuItemId, catalog, refreshed, selected.Id);
                    var current = refreshed.Count == 0 ? null : refreshed[0];
                    int index = rows.IndexOf(selected);
                    if (index >= 0)
                    {
                        if (current is null)
                            rows.RemoveAt(index);
                        else
                        {
                            rows[index] = current;
                            view.RecordsGrid.SelectedItem = current;
                        }
                    }
                }
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, "Не удалось загрузить состав или обновить цену.", "Рецептура");
            }
            finally
            {
                busy = false;
                UpdateButtons();
            }
        };

        UpdateButtons();
        return view;

        async Task ShowEditorAsync(DrinkRow? original)
        {
            if (busy || (original is null ? !canAdd : !canEdit) ||
                Window.GetWindow(view) is not Window owner)
                return;

            busy = true;
            UpdateButtons();
            try
            {
                var containers = new List<ReferenceRow>();
                if (!isDish)
                {
                    await using var connection = new NpgsqlConnection(connectionString);
                    await connection.OpenAsync();
                    containers = await LoadRecipeChoicesAsync(connection, "public.beverage_containers");
                    if (containers.Count == 0)
                    {
                        if (view.IsVisible && owner.IsVisible)
                            BarDialog.Show(owner, "Добавьте ёмкость для подачи в справочник ёмкостей.", title);
                        return;
                    }
                }

                if (!view.IsVisible || !owner.IsVisible)
                    return;

                var editor = new CatalogItemEditorWindow(isDish, original, containers,
                    item => SaveCatalogAsync(connectionString, userId, menuItemId, catalog, original, item))
                    { Owner = owner };
                if (editor.ShowDialog() != true || editor.Saved is not DrinkRow saved)
                    return;

                if (original is null)
                    rows.Add(saved);
                else
                    rows[rows.IndexOf(original)] = saved;
                view.RecordsGrid.SelectedItem = saved;
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, "Не удалось открыть форму записи.", title);
            }
            finally
            {
                busy = false;
                UpdateButtons();
            }
        }

        void UpdateButtons()
        {
            bool selected = view.RecordsGrid.SelectedItem is DrinkRow;
            view.AddRecordButton.IsEnabled = canAdd && !busy;
            view.EditRecordButton.IsEnabled = canEdit && !busy && selected;
            view.DeleteRecordButton.IsEnabled = canDelete && !busy && selected;
            view.DetailsButton.IsEnabled = !busy && selected;
        }
    }

    private static async Task<(bool Add, bool Edit, bool Delete)> LoadCatalogAsync(
        string connectionString, int userId, int menuItemId, Catalog catalog,
        ObservableCollection<DrinkRow> rows)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await LoadCatalogRowsAsync(connection, userId, menuItemId, catalog, rows);

        await using var rights = new NpgsqlCommand($"SELECT w, e, d {ReferenceModule.PermissionSql}", connection);
        AddAccessParameters(rights, userId, menuItemId);
        await using var permission = await rights.ExecuteReaderAsync();
        return await permission.ReadAsync()
            ? (permission.GetBoolean(0), permission.GetBoolean(1), permission.GetBoolean(2))
            : (false, false, false);
    }

    private static async Task LoadCatalogRowsAsync(
        NpgsqlConnection connection, int userId, int menuItemId, Catalog catalog,
        ICollection<DrinkRow> rows, int? itemId = null)
    {
        string columns = catalog == Dishes
            ? "NULL::text, NULL::float8, d.price, NULL::integer"
            : "c.name, d.strength, p.calculated_price, d.container_id";
        string joins = catalog == Dishes ? "" : """
            JOIN public.beverage_containers c ON c.id = d.container_id
            LEFT JOIN public.drink_price_calculation p ON p.drink_id = d.id
            """;

        string sql = $"""
            SELECT d.id, d.name, d.serving_size, {columns}, d.xmin::text
            FROM {catalog.Table} d
            {joins}
            WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
              AND (@itemId IS NULL OR d.id = @itemId)
            ORDER BY d.name, d.id
            """;

        await using var command = new NpgsqlCommand(sql, connection);
        AddAccessParameters(command, userId, menuItemId);
        command.Parameters.AddWithValue("itemId", NpgsqlTypes.NpgsqlDbType.Integer, (object?)itemId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(ReadCatalogRow(reader));
    }

    private static DrinkRow ReadCatalogRow(NpgsqlDataReader reader) => new(
        reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetDouble(4),
        reader.IsDBNull(5) ? null : reader.GetDecimal(5),
        reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.GetString(7));

    private static async Task ShowRecipeAsync(
        TableView source, Window owner, string connectionString,
        int userId, int menuItemId, int drinkId, Catalog catalog)
    {
        string sql = $"""
            SELECT d.name, r.id, i.name, r.quantity, m.name, r.ingredient_id, r.recipe_measure_id
            FROM {catalog.Table} d
            LEFT JOIN {catalog.RecipeTable} r ON r.{catalog.RecipeKey} = d.id
            LEFT JOIN public.ingredients i ON i.id = r.ingredient_id
            LEFT JOIN public.measures m ON m.id = r.recipe_measure_id
            WHERE d.id = @drinkId
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
            ORDER BY r.id
            """;

        string? drinkName = null;
        var rows = new ObservableCollection<DrinkRecipeRow>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();

            await using var command = new NpgsqlCommand(sql, connection);
            AddAccessParameters(command, userId, menuItemId);
            command.Parameters.AddWithValue("drinkId", drinkId);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                drinkName ??= reader.GetString(0);

                if (!reader.IsDBNull(1))
                {
                    rows.Add(new DrinkRecipeRow(
                            reader.GetInt32(1), reader.GetInt32(5), reader.GetInt32(6),
                            reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetDecimal(3),
                            reader.GetString(4)));
                }
            }
        }

        if (!source.IsVisible || !owner.IsVisible)
            return;

        if (drinkName is null)
        {
            BarDialog.Show(owner, "Позиция недоступна для просмотра.", "Рецептура");
            return;
        }

        var table = new TableView { DataContext = rows };
        table.TableTitle.Text = rows.Count == 0 ? "Состав пока не задан" : catalog.RecipeTitle;
        table.SearchLabel.Content = "_Поиск по ингредиенту";

        AddColumn(table, "Ингредиент", nameof(DrinkRecipeRow.Ingredient), 270);
        AddColumn(table, "Количество", nameof(DrinkRecipeRow.Quantity), 130, "0.##");
        AddColumn(table, "Единица измерения", nameof(DrinkRecipeRow.Measure), 190);
        ConfigureSearch(table, rows, row => row.Ingredient);

        var dialog = new Window
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Title = $"Рецептура — {drinkName}",
            Width = 740,
            Height = 460,
            Content = new Border { Padding = new Thickness(10), Child = table }
        };

        dialog.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        await ConfigureRecipeActionsAsync(table, dialog, rows, connectionString, userId, menuItemId, drinkId, catalog);

        if (source.IsVisible && owner.IsVisible)
            dialog.ShowDialog();
    }

    private static void ConfigureSearch<T>(
        TableView view, IEnumerable<T> rows, Func<T, string> name)
    {
        var collection = CollectionViewSource.GetDefaultView(rows);
        collection.Filter = item => item is T row &&
            name(row).Contains(
                view.SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);

        view.SearchBox.TextChanged += (_, _) => collection.Refresh();
    }

    private static void AddColumn(
        TableView table, string header, string property, double width, string? format = null)
    {
        table.RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = header,
            Width = width,
            Binding = new Binding(property) { StringFormat = format, TargetNullValue = "—" }
        });
    }

    private static void AddAccessParameters(NpgsqlCommand command, int userId, int menuItemId)
    {
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
    }
}

public sealed record DrinkRow(
    int Id, string Name, string ServingSize, string? Container, double? Strength,
    decimal? Price, int? ContainerId, string Version);

public sealed record DrinkRecipeRow(
    int Id, int IngredientId, int MeasureId,
    string Ingredient, decimal? Quantity, string Measure);
