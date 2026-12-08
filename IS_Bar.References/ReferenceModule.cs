using IS_Bar.Presentation;
using System.Data;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Npgsql;
using NpgsqlTypes;

namespace IS_Bar.References;

public static class ReferenceModule
{
    internal const string PermissionSql = """
            FROM public.effective_user_permissions
            WHERE user_id = @userId AND menu_app_item_id = @menuItemId AND r
            """;

    private static readonly ReferenceDefinition CitiesDefinition = new(
        "public.cities", "Города", "Название города", "Томск", "cities_name_key");

    private static readonly ReferenceDefinition PositionsDefinition = new(
        "public.posts", "Должности", "Название должности", "Сомелье", "posts_name_key");

    private static readonly ReferenceDefinition UnitsDefinition = new(
            "public.measures", "Единицы измерения", "Название единицы",
            "сантилитр", "measures_name_key",
            MaxNameLength: 20,
            DeleteUsageSql: "SELECT EXISTS (SELECT 1 FROM public.ingredients WHERE measure_id = @rowId)");

    private static readonly ReferenceDefinition DrinkContainersDefinition = new(
            "public.beverage_containers", "Ёмкости для напитков", "Название ёмкости",
            "кувшин", "beverage_containers_name_key",
            MaxNameLength: 50);

    private static readonly ReferenceDefinition StreetsDefinition = new(
        "public.streets", "Улицы", "Название улицы", "Улица бомжей", "streets_name_key");

    private static readonly ReferenceDefinition BanksDefinition = new(
        "public.banks", "Банки", "Название банка", "Банк ДОМ.РФ", "banks_name_key");

    public static Task<UserControl> Cities(
        string connectionString, int userId, int menuItemId)
        => OpenReferenceAsync(connectionString, userId, menuItemId, CitiesDefinition);

    public static Task<UserControl> Positions(
        string connectionString, int userId, int menuItemId)
        => OpenReferenceAsync(connectionString, userId, menuItemId, PositionsDefinition);

    public static Task<UserControl> Units(string connectionString, int userId, int menuItemId)
            => OpenReferenceAsync(connectionString, userId, menuItemId, UnitsDefinition);

    public static Task<UserControl> DrinkContainers(
            string connectionString, int userId, int menuItemId)
            => OpenReferenceAsync(connectionString, userId, menuItemId, DrinkContainersDefinition);

    public static Task<UserControl> Streets(string connectionString, int userId, int menuItemId)
            => OpenReferenceAsync(connectionString, userId, menuItemId, StreetsDefinition);

    public static Task<UserControl> Banks(string connectionString, int userId, int menuItemId)
            => OpenReferenceAsync(connectionString, userId, menuItemId, BanksDefinition);

    public static Task<UserControl> Employees(string connectionString, int userId, int menuItemId)
            => EmployeesDirectory.OpenAsync(connectionString, userId, menuItemId);

    public static Task<UserControl> Providers(
            string connectionString, int userId, int menuItemId)
            => ProvidersDirectory.OpenAsync(connectionString, userId, menuItemId);

    public static Task<UserControl> Ingredients(
            string connectionString, int userId, int menuItemId)
            => IngredientsDirectory.OpenAsync(connectionString, userId, menuItemId);

    public static Task<UserControl> WarehouseStock(string connectionString, int userId, int menuItemId)
            => IngredientsDirectory.OpenAsync(connectionString, userId, menuItemId, stockOnly: true);

    public static Task<UserControl> Drinks(string connectionString, int userId, int menuItemId)
            => DrinksDirectory.OpenAsync(connectionString, userId, menuItemId, "Напитки", editCatalog: true);

    public static Task<UserControl> DrinkRecipes(string connectionString, int userId, int menuItemId)
            => DrinksDirectory.OpenAsync(connectionString, userId, menuItemId, "Рецептуры напитков");

    public static Task<UserControl> Dishes(string connectionString, int userId, int menuItemId)
            => DrinksDirectory.OpenAsync(connectionString, userId, menuItemId, "Закуски",
                isDish: true, editCatalog: true);

    public static Task<UserControl> DishRecipes(string connectionString, int userId, int menuItemId)
            => DrinksDirectory.OpenAsync(connectionString, userId, menuItemId, "Рецептуры закусок",
                isDish: true);

    public static Task<UserControl> DrinkPricing(string connectionString, int userId, int menuItemId)
            => DrinkPricingDirectory.OpenAsync(connectionString, userId, menuItemId);


    private static async Task<UserControl> OpenReferenceAsync(
        string connectionString, int userId, int menuItemId, ReferenceDefinition reference)
    {
        var rows = new ObservableCollection<ReferenceRow>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        bool canAdd = false;
        bool canEdit = false;
        bool canDelete = false;

        await using var permission = new NpgsqlCommand(
            $"SELECT w, e, d {PermissionSql}", connection);
        permission.Parameters.AddWithValue("userId", userId);
        permission.Parameters.AddWithValue("menuItemId", menuItemId);

        await using (var reader = await permission.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync())
            {
                canAdd = reader.GetBoolean(0);
                canEdit = reader.GetBoolean(1);
                canDelete = reader.GetBoolean(2);
            }
        }

        string sql = $"""
                SELECT id, name
                FROM {reference.TableName}
                WHERE EXISTS (SELECT 1 {PermissionSql})
                ORDER BY id
                """;

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);

        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                rows.Add(new ReferenceRow(reader.GetInt32(0), reader.GetString(1)));
        }

        var view = new TableView { DataContext = rows };
        view.TableTitle.Text = reference.Title;

        var rowsView = CollectionViewSource.GetDefaultView(rows);
        string searchText = "";

        rowsView.Filter = item =>
            item is ReferenceRow row &&
            row.Name.Contains(searchText, StringComparison.CurrentCultureIgnoreCase);

        view.SearchBox.TextChanged += (_, _) =>
        {
            searchText = view.SearchBox.Text.Trim();
            rowsView.Refresh();
        };

        view.RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Код",
            Binding = new Binding(nameof(ReferenceRow.Id)),
            Width = 90
        });

        view.RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = reference.NameHeader,
            Binding = new Binding(nameof(ReferenceRow.Name)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });

        bool isDeleting = false;

        view.AddRecordButton.Click += (_, _) => ShowEditor(null);
        view.RecordsGrid.SelectionChanged += (_, _) => UpdateActionButtons();

        view.EditRecordButton.Click += (_, _) =>
        {
            if (canEdit && view.RecordsGrid.SelectedItem is ReferenceRow row)
                ShowEditor(row);
        };

        view.DeleteRecordButton.Click += async (_, _) => await DeleteSelectedRowAsync();

        UpdateActionButtons();
        return view;

        void UpdateActionButtons()
        {
            bool hasSelection = view.RecordsGrid.SelectedItem is ReferenceRow;
            view.AddRecordButton.IsEnabled = canAdd && !isDeleting;
            view.EditRecordButton.IsEnabled = canEdit && hasSelection && !isDeleting;
            view.DeleteRecordButton.IsEnabled = canDelete && hasSelection && !isDeleting;
        }

        async Task DeleteSelectedRowAsync()
        {
            if (isDeleting || !canDelete ||
                view.RecordsGrid.SelectedItem is not ReferenceRow row ||
                Window.GetWindow(view) is not Window owner)
            {
                return;
            }

            var answer = BarDialog.Show(
                owner, $"Удалить запись «{row.Name}» (код {row.Id})?", "Удаление записи",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
                return;

            isDeleting = true;
            UpdateActionButtons();
            string? error = null;

            try
            {
                var result = await DeleteRowAsync(connectionString, userId, menuItemId, reference.TableName, row.Id, row.Name, reference.DeleteUsageSql);

                if (result == DeleteResult.Deleted)
                    rows.Remove(row);
                else
                    error = result == DeleteResult.InUse
                        ? "Эта единица измерения используется в ингредиентах. Удалить её нельзя."
                        : "Запись изменилась, была удалена или право на удаление отозвано. Откройте справочник заново.";
            }
            catch (PostgresException ex) when (
                ex.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation)
            {
                error = "Эта запись используется в других таблицах. Удалить её нельзя.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                error = "У роли wpf нет права удалять записи в этой таблице.";
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                error = "Не удалось удалить запись в базе данных.";
            }
            finally
            {
                isDeleting = false;
                UpdateActionButtons();
            }

            if (error is not null && view.IsVisible && owner.IsVisible)
                BarDialog.Show(owner, error, "Удаление записи", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        void ShowEditor(ReferenceRow? row)
        {
            if (Window.GetWindow(view) is not Window owner)
                return;

            var dialog = new ReferenceNameWindow(
                reference,
                name => SaveRowAsync(connectionString, userId, menuItemId, reference, name, row),
                row)
            {
                Owner = owner
            };

            if (dialog.ShowDialog() != true || dialog.SavedRow is not ReferenceRow savedRow)
                return;

            if (row is null)
            {
                rows.Add(savedRow);
                return;
            }

            rows[rows.IndexOf(row)] = savedRow;
            view.RecordsGrid.SelectedItem = savedRow;
        }
    }


    internal enum DeleteResult
    {
        Deleted,
        NoMatch,
        InUse
    }

    internal static async Task<DeleteResult> DeleteRowAsync(
        string connectionString, int userId, int menuItemId,
        string tableName, int rowId, string oldName, string? deleteUsageSql, string? version = null)
    {
        string filter = $"""
        WHERE id = @rowId AND name = @oldName
          AND (@version IS NULL OR xmin::text = @version)
          AND EXISTS (SELECT 1 {PermissionSql} AND d)
        """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var transaction = deleteUsageSql is null
            ? null
            : await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        string deleteSql = $"DELETE FROM {tableName} {filter}";
        await using var command = new NpgsqlCommand(deleteSql, connection, transaction);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("rowId", rowId);
        command.Parameters.AddWithValue("oldName", oldName);
        command.Parameters.AddWithValue("version", NpgsqlDbType.Text, (object?)version ?? DBNull.Value);

        if (deleteUsageSql is not null)
        {
            command.CommandText = $"SELECT 1 FROM {tableName} {filter} FOR UPDATE";
            if (await command.ExecuteScalarAsync() is null)
                return DeleteResult.NoMatch;

            await using var usage = new NpgsqlCommand(deleteUsageSql, connection, transaction);
            usage.Parameters.AddWithValue("rowId", rowId);
            if (await usage.ExecuteScalarAsync() is true)
                return DeleteResult.InUse;

            command.CommandText = deleteSql;
        }

        int deleted = await command.ExecuteNonQueryAsync();

        if (transaction is not null)
            await transaction.CommitAsync();

        return deleted == 1 ? DeleteResult.Deleted : DeleteResult.NoMatch;
    }


    private static async Task<ReferenceRow?> SaveRowAsync(
        string connectionString, int userId, int menuItemId,
        ReferenceDefinition reference, string name, ReferenceRow? row)
    {
        string sql = row is null
            ? $"""
                INSERT INTO {reference.TableName} (name)
                SELECT @name
                WHERE EXISTS (SELECT 1 {PermissionSql} AND w)
                RETURNING id, name
                """
            : $"""
                UPDATE {reference.TableName}
                SET name = @name
                WHERE id = @rowId AND name = @oldName
                  AND EXISTS (SELECT 1 {PermissionSql} AND e)
                RETURNING id, name
                """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);

        if (row is not null)
        {
            command.Parameters.AddWithValue("rowId", row.Id);
            command.Parameters.AddWithValue("oldName", row.Name);
        }

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        return new ReferenceRow(reader.GetInt32(0), reader.GetString(1));
    }
}

internal sealed record ReferenceDefinition(
    string TableName, string Title, string NameHeader,
    string DefaultName, string UniqueNameConstraint,
    int MaxNameLength = 100, string? DeleteUsageSql = null);

public sealed record ReferenceRow(int Id, string Name);
