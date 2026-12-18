using System.Data;
using System.Windows.Controls;
using Npgsql;

namespace IS_Bar.Documents;

public static class DocumentModule
{
    public static Task<UserControl> Stock(string connection, int userId, int menuItemId) =>
        OpenAsync(connection, userId, menuItemId, nameof(Stock));

    public static Task<UserControl> Prices(string connection, int userId, int menuItemId) =>
        OpenAsync(connection, userId, menuItemId, nameof(Prices));

    public static Task<UserControl> Suppliers(string connection, int userId, int menuItemId) =>
        OpenAsync(connection, userId, menuItemId, nameof(Suppliers));

    public static Task<UserControl> Recipes(string connection, int userId, int menuItemId) =>
        OpenAsync(connection, userId, menuItemId, nameof(Recipes));

    public static Task<UserControl> DrinkCosts(string connection, int userId, int menuItemId) =>
        OpenAsync(connection, userId, menuItemId, nameof(DrinkCosts));

    public static Task<UserControl> CustomQuery(string connection, int userId, int menuItemId) =>
        OpenAsync(connection, userId, menuItemId, nameof(CustomQuery));

    private static async Task<UserControl> OpenAsync(
        string connection, int userId, int menuItemId, string entryPoint)
    {
        var access = new ReportAccess(connection, userId, menuItemId, entryPoint);
        var view = new DocumentView(access);
        await view.InitializeAsync();
        return view;
    }
}

internal sealed record ReportColumn(string Name, string Header, bool IsNumber = false);
internal sealed record ReportDefinition(
    string EntryPoint, string Title, string Source, string QueryName, ReportColumn[] Columns, string OrderBy);

internal sealed class ReportAccess(
    string connectionString, int userId, int menuItemId, string entryPoint)
{
    internal const int MaximumRows = 10_000;

    internal static readonly ReportDefinition[] Reports =
    [
        new("Stock", "Наличие товаров на складе", "bar_stock", "stock",
            [new("product", "Товар"), new("quantity", "Остаток", true), new("unit", "Ед. изм.")],
            "product"),
        new("Prices", "Прайс-лист", "bar_prices", "price_list",
            [new("category", "Категория"), new("item", "Наименование"), new("portion", "Порция"),
             new("price", "Цена, ₽", true), new("note", "Примечание")],
            "category, item, portion"),
        new("Suppliers", "Поставщики товара", "bar_suppliers", "product_suppliers",
            [new("product", "Товар"), new("supplier", "Поставщик"), new("price", "Оптовая цена, ₽", true),
             new("unit", "Ед. изм."), new("phone", "Телефон"), new("email", "Эл. почта")],
            "supplier, price"),
        new("Recipes", "Ингредиенты напитка или закуски", "bar_recipes", "recipes",
            [new("category", "Категория"), new("item", "Наименование"), new("portion", "Порция"),
             new("ingredient", "Ингредиент"), new("quantity", "Количество", true), new("unit", "Ед. изм.")],
            "ingredient"),
        new("DrinkCosts", "Себестоимость и наценка напитков", "bar_drink_costs", "drink_price_calculation",
            [new("drink", "Напиток"), new("cost", "Себестоимость, ₽", true), new("price", "Цена, ₽", true),
             new("markup", "Наценка, ₽", true), new("note", "Состояние расчёта")],
            "drink"),
    ];

    internal string EntryPoint => entryPoint;

    internal async Task<IReadOnlyList<ReportDefinition>> GetAllowedReportsAsync()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await CheckAccessAsync(connection, null);
    }

    private async Task<IReadOnlyList<ReportDefinition>> CheckAccessAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        const string sql = """
            SELECT m.id, m.function_name
            FROM public.menu_app_items selected
            JOIN public.menu_app_items m ON m.parent_id = selected.parent_id
            JOIN public.effective_user_permissions p ON p.menu_app_item_id = m.id
            WHERE selected.id = @menuId AND m.dll_name = 'IS_Bar.Documents.dll'
              AND p.user_id = @userId AND p.r
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("menuId", menuItemId);
        command.Parameters.AddWithValue("userId", userId);

        await using var reader = await command.ExecuteReaderAsync();
        var allowedNames = new HashSet<string>(StringComparer.Ordinal);
        bool hasAccess = false;
        while (await reader.ReadAsync())
        {
            string name = reader.GetString(1);
            allowedNames.Add(name);
            if (reader.GetInt32(0) == menuItemId && name == entryPoint)
                hasAccess = true;
        }

        if (!hasAccess)
            throw new InvalidOperationException("У вашей роли нет доступа к этому документу.");

        return Reports.Where(report => allowedNames.Contains(report.EntryPoint)).ToArray();
    }

    internal async Task<DataTable> ReadTableAsync(
        Func<IReadOnlyList<ReportDefinition>, ReportQuery> buildQuery)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await using (var readOnly = new NpgsqlCommand(
            "SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = '8s';", connection, transaction))
        {
            await readOnly.ExecuteNonQueryAsync();
        }

        var allowedReports = await CheckAccessAsync(connection, transaction);
        var query = buildQuery(allowedReports);

        await using (var role = new NpgsqlCommand("SET LOCAL ROLE is_bar_reports_reader", connection, transaction))
            await role.ExecuteNonQueryAsync();

        await using var command = new NpgsqlCommand(query.Sql, connection, transaction);
        for (int i = 0; i < query.Parameters.Count; i++)
            command.Parameters.AddWithValue($"p{i}", query.Parameters[i]);

        var table = new DataTable();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            for (int index = 0; index < reader.FieldCount; index++)
            {
                string name = reader.GetName(index);
                var column = table.Columns.Add(name, reader.GetFieldType(index));
                column.Caption = query.Report?.Columns.SingleOrDefault(field => field.Name == name)?.Header ?? name;
            }

            while (await reader.ReadAsync())
            {
                if (table.Rows.Count == MaximumRows)
                    throw new InvalidOperationException($"Найдено больше {MaximumRows:N0} строк. Уточните фильтр или добавьте LIMIT.");

                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                table.Rows.Add(values);
            }
        }

        await transaction.CommitAsync();
        return table;
    }

    internal async Task<bool> IsAdministratorAsync()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await CheckAccessAsync(connection, null);
        await using var check = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM public.users WHERE id = @id AND login = 'admin')", connection);
        check.Parameters.AddWithValue("id", userId);
        return (bool)(await check.ExecuteScalarAsync())!;
    }

    internal async Task<(DataTable Table, int Affected)> ExecuteAdministratorSqlAsync(string sql)
    {
        if (entryPoint != nameof(DocumentModule.CustomQuery) || !await IsAdministratorAsync())
            throw new InvalidOperationException("Произвольный SQL доступен только администратору.");
        if (string.IsNullOrWhiteSpace(sql))
            throw new FormatException("Введите SQL-запрос.");

        // Use a dedicated connection so session settings cannot leak into the pool.
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        await using var reader = await command.ExecuteReaderAsync();
        var result = new DataTable();
        do
        {
            if (reader.FieldCount == 0)
                continue;
            var table = new DataTable();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                string name = reader.GetName(i);
                string key = "column_" + i;
                table.Columns.Add(key, typeof(object)).Caption = name;
            }
            while (await reader.ReadAsync())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                table.Rows.Add(values);
            }
            result = table;
        } while (await reader.NextResultAsync());

        return (result, reader.RecordsAffected);
    }

    internal static ReportDefinition FindReport(IEnumerable<ReportDefinition> reports, string entryPoint) =>
        reports.SingleOrDefault(report => report.EntryPoint == entryPoint)
        ?? throw new InvalidOperationException("У вашей роли нет доступа к этому источнику.");
}

internal sealed record ReportQuery(string Sql, IReadOnlyList<object> Parameters, ReportDefinition? Report = null);
