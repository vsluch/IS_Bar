using System.Data;
using Npgsql;

namespace IS_Bar.Analytics;

internal sealed record DashboardFilter(DateOnly? From, DateOnly? To, string? Product)
{
    internal static bool IsValidPeriod(DateOnly from, DateOnly to) =>
        from <= to && (to.Year - from.Year) * 12 + to.Month - from.Month < 120;
}

internal sealed record WarehouseStatus(int Available, int Empty, int Unknown);
internal sealed record DrinkPrice(string Name, decimal Cost, decimal Price);
internal sealed record PriceSummary(int Count, decimal? Average, IReadOnlyList<DrinkPrice> Samples);
internal sealed record SupplierOffer(string Name, decimal Price);
internal sealed record SupplierSummary(
    IReadOnlyList<string> Products, string? Unit, int Count, IReadOnlyList<SupplierOffer> Samples);
internal sealed record MonthlyTransfers(DateOnly Month, int Count);
internal sealed record DashboardSnapshot(
    DashboardFilter Filters, WarehouseStatus? Warehouse, PriceSummary? Prices,
    SupplierSummary? Suppliers, IReadOnlyList<MonthlyTransfers>? Transfers);

internal sealed class AnalyticsStore(string connectionString, int userId, int menuItemId)
{
    private sealed record Rights(bool Warehouse, bool Prices, bool Suppliers, bool Transfers);

    internal async Task<DashboardSnapshot> ReadAsync(DashboardFilter? requested, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

        await using (var readOnly = new NpgsqlCommand(
            "SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = '10s';", connection, transaction))
        {
            await readOnly.ExecuteNonQueryAsync(token);
        }

        var rights = await ReadRightsAsync(connection, transaction, token);
        await using (var role = new NpgsqlCommand("SET LOCAL ROLE is_bar_reports_reader", connection, transaction))
            await role.ExecuteNonQueryAsync(token);

        var filter = requested ?? new DashboardFilter(null, null, null);
        WarehouseStatus? warehouse = rights.Warehouse
            ? await ReadWarehouseAsync(connection, transaction, token)
            : null;
        PriceSummary? prices = rights.Prices
            ? await ReadPricesAsync(connection, transaction, token)
            : null;

        SupplierSummary? suppliers = null;
        if (rights.Suppliers)
        {
            var result = await ReadSuppliersAsync(connection, transaction, filter.Product, token);
            filter = filter with { Product = result.Product };
            suppliers = result.Summary;
        }

        List<MonthlyTransfers>? transfers = null;
        if (rights.Transfers)
        {
            var (from, to) = await ResolvePeriodAsync(connection, transaction, filter, token);
            filter = filter with { From = from, To = to };
            transfers = await ReadTransfersAsync(connection, transaction, from, to, token);
        }

        await transaction.CommitAsync(token);
        return new DashboardSnapshot(filter, warehouse, prices, suppliers, transfers);
    }

    private async Task<Rights> ReadRightsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token)
    {
        const string sql = """
            SELECT COALESCE(bool_or(m.id = @menuId AND m.dll_name = 'IS_Bar.Analytics.dll'
                AND m.function_name = 'Dashboard'), false),
                COALESCE(bool_or(
                    (m.dll_name = 'IS_Bar.References.dll' AND m.function_name = 'WarehouseStock') OR
                    (m.dll_name = 'IS_Bar.Documents.dll' AND m.function_name = 'Stock')), false),
                COALESCE(bool_or(
                    (m.dll_name = 'IS_Bar.References.dll' AND m.function_name = 'DrinkPricing') OR
                    (m.dll_name = 'IS_Bar.Documents.dll' AND m.function_name = 'DrinkCosts')), false),
                COALESCE(bool_or(m.dll_name = 'IS_Bar.Documents.dll'
                    AND m.function_name = 'Suppliers'), false),
                COALESCE(bool_or(m.dll_name = 'IS_Bar.References.dll'
                    AND m.function_name = 'Employees'), false)
            FROM public.effective_user_permissions p
            JOIN public.menu_app_items m ON m.id = p.menu_app_item_id
            WHERE p.user_id = @userId AND p.r
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuId", menuItemId);
        await using var reader = await command.ExecuteReaderAsync(token);

        if (!await reader.ReadAsync(token) || !reader.GetBoolean(0))
            throw new InvalidOperationException("Для этой учётной записи раздел «Аналитика» недоступен.");

        return new Rights(reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4));
    }

    private static async Task<WarehouseStatus> ReadWarehouseAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token)
    {
        const string sql = """
            SELECT (count(*) FILTER (WHERE quantity > 0))::int,
                   (count(*) FILTER (WHERE quantity = 0))::int,
                   (count(*) FILTER (WHERE quantity IS NULL))::int
            FROM public.bar_stock
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        return new WarehouseStatus(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private static async Task<PriceSummary> ReadPricesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token)
    {
        const string sql = """
            SELECT drink, cost, price, (count(*) OVER ())::int, round(avg(price) OVER (), 2)
            FROM public.bar_drink_costs
            WHERE price IS NOT NULL AND cost IS NOT NULL
            ORDER BY price DESC, drink, cost
            LIMIT 12
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<DrinkPrice>();
        int count = 0;
        decimal? average = null;
        while (await reader.ReadAsync(token))
        {
            rows.Add(new DrinkPrice(reader.GetString(0), reader.GetDecimal(1), reader.GetDecimal(2)));
            count = reader.GetInt32(3);
            average = reader.GetDecimal(4);
        }

        return new PriceSummary(count, average, rows);
    }

    private static async Task<(string? Product, SupplierSummary Summary)> ReadSuppliersAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string? requested, CancellationToken token)
    {
        const string loadProducts = "SELECT DISTINCT product FROM public.bar_suppliers ORDER BY product";
        var products = new List<string>();
        await using (var command = new NpgsqlCommand(loadProducts, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                products.Add(reader.GetString(0));
        }

        string? product = requested is not null && products.Contains(requested)
            ? requested
            : products.FirstOrDefault();
        if (product is null)
            return (null, new SupplierSummary(products, null, 0, []));

        const string sql = """
            SELECT supplier, price, unit, (count(*) OVER ())::int
            FROM public.bar_suppliers
            WHERE product = @product
            ORDER BY price, supplier
            LIMIT 12
            """;

        await using var offers = new NpgsqlCommand(sql, connection, transaction);
        offers.Parameters.AddWithValue("product", product);
        await using var entries = await offers.ExecuteReaderAsync(token);
        var rows = new List<SupplierOffer>();
        string? unit = null;
        int count = 0;
        while (await entries.ReadAsync(token))
        {
            rows.Add(new SupplierOffer(entries.GetString(0), entries.GetDecimal(1)));
            unit = entries.GetString(2);
            count = entries.GetInt32(3);
        }

        return (product, new SupplierSummary(products, unit, count, rows));
    }

    private static async Task<(DateOnly From, DateOnly To)> ResolvePeriodAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DashboardFilter filter, CancellationToken token)
    {
        if (filter.From is DateOnly from && filter.To is DateOnly to)
            return (from, to);

        const string sql = "SELECT COALESCE(max(transfer_date), CURRENT_DATE) FROM public.bar_staff_transfer_days";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        DateOnly end = reader.GetFieldValue<DateOnly>(0);
        DateOnly month = new(end.Year, end.Month, 1);
        DateOnly start = month.Year == 1 ? new DateOnly(1, 1, 1) : month.AddMonths(-11);
        return (start, end);
    }

    private static async Task<List<MonthlyTransfers>> ReadTransfersAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateOnly from, DateOnly to,
        CancellationToken token)
    {
        const string sql = """
            WITH totals AS (
                SELECT date_trunc('month', transfer_date::timestamp)::date AS month,
                       sum(transfer_count)::int AS count
                FROM public.bar_staff_transfer_days
                WHERE transfer_date BETWEEN @fromDate AND @toDate
                GROUP BY 1
            )
            SELECT months.month::date, COALESCE(totals.count, 0)
            FROM generate_series(
                date_trunc('month', @fromDate::timestamp),
                date_trunc('month', @toDate::timestamp),
                interval '1 month'
            ) AS months(month)
            LEFT JOIN totals ON totals.month = months.month::date
            ORDER BY months.month
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("fromDate", from);
        command.Parameters.AddWithValue("toDate", to);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<MonthlyTransfers>();
        while (await reader.ReadAsync(token))
            rows.Add(new MonthlyTransfers(reader.GetFieldValue<DateOnly>(0), reader.GetInt32(1)));
        return rows;
    }

    internal async Task ListenAsync(Action<string> status, Action changed, CancellationToken token)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { KeepAlive = 15, Pooling = false };
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(settings.ConnectionString);
                await connection.OpenAsync(token).ConfigureAwait(false);
                connection.Notification += (_, _) => changed();
                await using var listen = new NpgsqlCommand("LISTEN bar_analytics_changed", connection);
                await listen.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                status("live");
                changed();
                while (!token.IsCancellationRequested)
                    await connection.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.IO.IOException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                status("poll");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
