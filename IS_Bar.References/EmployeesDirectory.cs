using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Npgsql;
using NpgsqlTypes;

namespace IS_Bar.References;

internal static class EmployeesDirectory
{
    private const string EmployeeColumnsSql = """
        e.id,
        concat_ws(' ', e.surname, e.first_name, NULLIF(btrim(e.patronymic), '')),
        p.name,
        concat_ws(', ', c.name, s.name, e.house_number),
        e.salary,
        e.date_of_birth,
        CASE e.status::text
            WHEN 'employed' THEN 'Работает'
            WHEN 'dismissed' THEN 'Уволен'
            ELSE '—'
        END, e.dismissed_on, e.xmin::text
        """;

    private const string EmployeeJoinsSql = """
        JOIN public.posts p ON p.id = e.post_id
        JOIN public.cities c ON c.id = e.city_id
        JOIN public.streets s ON s.id = e.street_id
        """;

    internal static async Task<UserControl> OpenAsync(
        string connectionString, int userId, int menuItemId)
    {
        string sql = $"""
            SELECT {EmployeeColumnsSql}
            FROM public.employees e
            {EmployeeJoinsSql}
            WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
            ORDER BY e.surname, e.first_name, e.patronymic, e.id
            """;

        var rows = new ObservableCollection<EmployeeRow>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);

        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                rows.Add(ReadEmployee(reader));
        }

        var view = new TableView { DataContext = rows };
        view.TableTitle.Text = "Сотрудники";
        view.SearchLabel.Content = "_Поиск по ФИО";


        AddColumn("Код", nameof(EmployeeRow.Id), 65);
        AddColumn("ФИО", nameof(EmployeeRow.FullName), 240);
        AddColumn("Должность", nameof(EmployeeRow.Position), 150);
        AddColumn("Адрес", nameof(EmployeeRow.Address), 260);
        AddColumn("Оклад", nameof(EmployeeRow.Salary), 110, "N2");
        AddColumn("Дата рождения", nameof(EmployeeRow.BirthDate), 135, "d");
        AddColumn("Статус", nameof(EmployeeRow.Status), 100);
        AddColumn("Дата увольнения", nameof(EmployeeRow.DismissedOn), 140, "d");

        var rowsView = CollectionViewSource.GetDefaultView(rows);
        string searchText = "";

        rowsView.Filter = item =>
            item is EmployeeRow row &&
            row.FullName.Contains(searchText, StringComparison.CurrentCultureIgnoreCase);

        view.SearchBox.TextChanged += (_, _) =>
        {
            searchText = view.SearchBox.Text.Trim();
            rowsView.Refresh();
        };

        bool canAdd = false;
        bool canEdit = false;
        bool canDelete = false;

        await using var permission = new NpgsqlCommand(
            $"SELECT w, e, d {ReferenceModule.PermissionSql}", connection);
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

        bool openingEditor = false;
        view.DeleteRecordButton.Visibility = canDelete ? Visibility.Visible : Visibility.Collapsed;
        view.DeleteRecordButton.ToolTip = "Удаление доступно через пять лет после увольнения.";

        view.DeleteRecordButton.Click += async (_, _) =>
        {
            if (!canDelete || openingEditor ||
                view.RecordsGrid.SelectedItem is not EmployeeRow selected ||
                Window.GetWindow(view) is not Window owner)
                return;

            if (selected.DismissedOn is null)
            {
                BarDialog.Show(owner, "Для удаления сотрудник должен быть уволен, а дата увольнения указана.", "Сотрудники");
                return;
            }

            if (DateOnly.FromDateTime(DateTime.Today) < selected.DismissedOn.Value.AddYears(5))
            {
                BarDialog.Show(owner, "Данные и история сохраняются пять лет после увольнения.", "Сотрудники");
                return;
            }

            var answer = BarDialog.Show(owner,
                $"Удалить карточку «{selected.FullName}» вместе с историей перемещений?", "Сотрудники",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
                return;

            openingEditor = true;
            UpdateEmployeeButtons();
            try
            {
                string? result = await DeleteEmployeeAsync(connectionString, userId, menuItemId, selected);
                if (result == "deleted")
                    rows.Remove(selected);
                else if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, result == "retained"
                        ? "Срок хранения ещё не истёк или дата увольнения неизвестна."
                        : "Запись изменилась или недоступна. Откройте справочник заново.", "Сотрудники");
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, "Не удалось удалить сотрудника.", "Сотрудники");
            }
            finally
            {
                openingEditor = false;
                UpdateEmployeeButtons();
            }
        };

        if (canAdd || canEdit)
        {
            var posts = await LoadChoicesAsync(connection, "public.posts");
            var cities = await LoadChoicesAsync(connection, "public.cities");
            var streets = await LoadChoicesAsync(connection, "public.streets");

            view.AddRecordButton.Click += (_, _) =>
            {
                if (Window.GetWindow(view) is not Window owner)
                    return;

                var dialog = new EmployeeAddWindow(
                    posts, cities, streets,
                    (employee, _) => AddEmployeeAsync(connectionString, userId, menuItemId, employee))
                {
                    Owner = owner
                };

                if (dialog.ShowDialog() == true && dialog.SavedEmployee is EmployeeRow added)
                    rows.Add(added);
            };

            view.EditRecordButton.Click += async (_, _) =>
            {
                if (!canEdit || openingEditor ||
                    view.RecordsGrid.SelectedItem is not EmployeeRow selected ||
                    Window.GetWindow(view) is not Window owner)
                    return;

                openingEditor = true;
                UpdateEmployeeButtons();

                try
                {
                    var original = await LoadEmployeeForEditAsync(
                        connectionString, userId, menuItemId, selected.Id);

                    if (!view.IsVisible || !owner.IsVisible)
                        return;

                    if (original is null)
                    {
                        BarDialog.Show(owner, "Запись недоступна для изменения.", "Сотрудники");
                        return;
                    }

                    var dialog = new EmployeeAddWindow(
                        posts, cities, streets,
                        (employee, transfer) => UpdateEmployeeAsync(
                            connectionString, userId, menuItemId, selected.Id,
                            original.Version, employee, transfer),
                        original.Employee)
                    {
                        Owner = owner
                    };

                    if (dialog.ShowDialog() == true && dialog.SavedEmployee is EmployeeRow edited)
                    {
                        rows[rows.IndexOf(selected)] = edited;
                        view.RecordsGrid.SelectedItem = edited;
                    }
                }
                catch (NpgsqlException ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    if (view.IsVisible && owner.IsVisible)
                        BarDialog.Show(owner, "Не удалось открыть карточку сотрудника.", "Сотрудники");
                }
                finally
                {
                    openingEditor = false;
                    UpdateEmployeeButtons();
                }
            };
        }

        view.DetailsButton.Content = new TextBlock
        {
            Text = "История перемещений",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center
        };

        view.DetailsButton.Visibility = Visibility.Visible;

        view.RecordsGrid.SelectionChanged += (_, _) => UpdateEmployeeButtons();

        view.DetailsButton.Click += async (_, _) =>
        {
            if (openingEditor ||
                view.RecordsGrid.SelectedItem is not EmployeeRow selected ||
                Window.GetWindow(view) is not Window owner)
                return;

            openingEditor = true;
            UpdateEmployeeButtons();

            try
            {
                await EmployeeHistory.ShowAsync(
                    view, owner, connectionString, userId, menuItemId, selected);
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, "Не удалось загрузить историю перемещений.", "Сотрудники");
            }
            finally
            {
                openingEditor = false;
                UpdateEmployeeButtons();
            }
        };

        UpdateEmployeeButtons();

        void UpdateEmployeeButtons()
        {
            bool hasSelection = view.RecordsGrid.SelectedItem is EmployeeRow;
            view.AddRecordButton.IsEnabled = canAdd && !openingEditor;
            view.EditRecordButton.IsEnabled = canEdit && !openingEditor && hasSelection;
            view.DetailsButton.IsEnabled = !openingEditor && hasSelection;
            view.DeleteRecordButton.IsEnabled = canDelete && !openingEditor && hasSelection;
        }

        return view;

        void AddColumn(string header, string propertyName, double width, string? format = null)
        {
            view.RecordsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(propertyName) { StringFormat = format, TargetNullValue = "—" },
                Width = width
            });
        }
    }

    private static async Task<List<ReferenceRow>> LoadChoicesAsync(
        NpgsqlConnection connection, string tableName)
    {
        var values = new List<ReferenceRow>();

        await using var command = new NpgsqlCommand(
            $"SELECT id, name FROM {tableName} ORDER BY name, id", connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
            values.Add(new ReferenceRow(reader.GetInt32(0), reader.GetString(1)));

        return values;
    }

    private static async Task<EmployeeRow?> AddEmployeeAsync(
        string connectionString, int userId, int menuItemId, NewEmployee employee)
    {
        string sql = $"""
            WITH added AS (
                INSERT INTO public.employees (
                    surname, first_name, patronymic, date_of_birth, salary,
                    post_id, city_id, street_id, house_number, status, dismissed_on
                )
                SELECT @surname, @firstName, @patronymic, @birthDate, @salary,
                   @postId, @cityId, @streetId, @houseNumber,
                   CAST(@status AS public.employee_status), @dismissedOn
            WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND w)
                RETURNING id, surname, first_name, patronymic, date_of_birth, salary,
                          post_id, city_id, street_id, house_number, status, dismissed_on, xmin
            )
            SELECT {EmployeeColumnsSql}
            FROM added e
            {EmployeeJoinsSql}
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        AddEmployeeParameters(command, employee);

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadEmployee(reader) : null;
    }

    private static async Task<EmployeeEditSnapshot?> LoadEmployeeForEditAsync(
    string connectionString, int userId, int menuItemId, int employeeId)
    {
        string sql = $"""
        SELECT surname, first_name, patronymic, date_of_birth, salary,
               post_id, city_id, street_id, house_number, status::text, xmin::text, dismissed_on
        FROM public.employees
        WHERE id = @employeeId
          AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
        """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("employeeId", employeeId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        var employee = new NewEmployee(
            reader.GetString(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetFieldValue<DateOnly>(3), reader.GetDecimal(4),
            reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7),
            reader.GetString(8), reader.IsDBNull(9) ? "" : reader.GetString(9),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateOnly>(11));

        return new EmployeeEditSnapshot(employee, reader.GetString(10));
    }

    private static async Task<EmployeeRow?> UpdateEmployeeAsync(
        string connectionString, int userId, int menuItemId, int employeeId,
        string version, NewEmployee employee, EmployeeTransfer? transfer)
    {
        string sql = $"""
        WITH edited AS (
            UPDATE public.employees
            SET surname = @surname, first_name = @firstName, patronymic = @patronymic,
                date_of_birth = @birthDate, salary = @salary, post_id = @postId,
                city_id = @cityId, street_id = @streetId, house_number = @houseNumber,
                status = CAST(@status AS public.employee_status), dismissed_on = @dismissedOn
            WHERE id = @employeeId AND xmin::text = @version
              AND ((post_id <> @postId) = (CAST(@transferReason AS varchar) IS NOT NULL))
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
            RETURNING id, surname, first_name, patronymic, date_of_birth, salary,
                      post_id, city_id, street_id, house_number, status, dismissed_on, xmin
        ),
        recorded AS (
            INSERT INTO public.employment_history (
                transfer_reason, order_number, order_date, post_id, employee_id
            )
            SELECT @transferReason, @orderNumber, @orderDate, post_id, id
            FROM edited
            WHERE CAST(@transferReason AS varchar) IS NOT NULL
        )
        SELECT {EmployeeColumnsSql}
        FROM edited e
        {EmployeeJoinsSql}
        """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("employeeId", employeeId);
        command.Parameters.AddWithValue("version", version);
        AddEmployeeParameters(command, employee);

        command.Parameters.AddWithValue(
            "transferReason", NpgsqlDbType.Varchar, (object?)transfer?.Reason ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "orderNumber", NpgsqlDbType.Varchar, (object?)transfer?.OrderNumber ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "orderDate", NpgsqlDbType.Date, (object?)transfer?.OrderDate ?? DBNull.Value);

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadEmployee(reader) : null;
    }

    private static void AddEmployeeParameters(NpgsqlCommand command, NewEmployee employee)
    {
        command.Parameters.AddWithValue("surname", employee.Surname);
        command.Parameters.AddWithValue("firstName", employee.FirstName);
        command.Parameters.AddWithValue(
            "patronymic", NpgsqlDbType.Varchar, (object?)employee.Patronymic ?? DBNull.Value);
        command.Parameters.AddWithValue("birthDate", NpgsqlDbType.Date, employee.BirthDate);
        command.Parameters.AddWithValue("salary", employee.Salary);
        command.Parameters.AddWithValue("postId", employee.PostId);
        command.Parameters.AddWithValue("cityId", employee.CityId);
        command.Parameters.AddWithValue("streetId", employee.StreetId);
        command.Parameters.AddWithValue("houseNumber", employee.HouseNumber);
        command.Parameters.AddWithValue("status", employee.Status);
        command.Parameters.AddWithValue("dismissedOn", NpgsqlDbType.Date, (object?)employee.DismissedOn ?? DBNull.Value);
    }

    private static async Task<string?> DeleteEmployeeAsync(
        string connectionString, int userId, int menuItemId, EmployeeRow employee)
    {
        const string sql = "SELECT public.lr7_delete_employee(@userId, @menuItemId, @employeeId, @version)";
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("employeeId", employee.Id);
        command.Parameters.AddWithValue("version", employee.Version);
        return (string?)await command.ExecuteScalarAsync();
    }

    private sealed record EmployeeEditSnapshot(NewEmployee Employee, string Version);


    private static EmployeeRow ReadEmployee(NpgsqlDataReader reader)
        => new(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetDecimal(4),
            reader.GetFieldValue<DateOnly>(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateOnly>(7),
            reader.GetString(8));
}

public sealed record EmployeeRow(
    int Id, string FullName, string Position, string Address,
    decimal Salary, DateOnly BirthDate, string Status, DateOnly? DismissedOn, string Version);
