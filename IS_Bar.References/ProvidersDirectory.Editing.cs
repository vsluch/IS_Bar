using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using Npgsql;
using NpgsqlTypes;

namespace IS_Bar.References;

internal static partial class ProvidersDirectory
{
    private sealed record ProviderSnapshot(int Id, string Version, ProviderInput Input);

    private static async Task<(bool Add, bool Edit, bool Delete)> ReadRightsAsync(
    NpgsqlConnection connection, int userId, int menuItemId)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT w, e, d {ReferenceModule.PermissionSql}", connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? (reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2))
            : (false, false, false);
    }

    private static async Task<ProviderRow?> ShowEditorAsync(
        TableView source, Window owner, string connectionString,
        int userId, int menuItemId, ProviderRow? selected)
    {
        ProviderSnapshot? original = null;
        List<ReferenceRow> cities;
        List<ReferenceRow> streets;
        List<ReferenceRow> banks;

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();

            if (selected is not null)
            {
                original = await ReadSnapshotAsync(connection, userId, menuItemId, selected.Id);
                if (original is null)
                {
                    if (source.IsVisible && owner.IsVisible)
                        BarDialog.Show(owner, "Запись недоступна для изменения.", "Поставщики");
                    return null;
                }
            }

            cities = await LoadChoicesAsync(connection, "public.cities");
            streets = await LoadChoicesAsync(connection, "public.streets");
            banks = await LoadChoicesAsync(connection, "public.banks");
        }

        if (!source.IsVisible || !owner.IsVisible)
            return null;

        var dialog = new ProviderEditorWindow(
            cities, streets, banks,
            input => SaveAsync(connectionString, userId, menuItemId, input, original),
            original?.Input)
        {
            Owner = owner
        };

        return dialog.ShowDialog() == true ? dialog.SavedProvider : null;
    }

    private static async Task<List<ReferenceRow>> LoadChoicesAsync(
        NpgsqlConnection connection, string tableName)
    {
        var rows = new List<ReferenceRow>();
        await using var command = new NpgsqlCommand(
            $"SELECT id, name FROM {tableName} ORDER BY name, id", connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
            rows.Add(new ReferenceRow(reader.GetInt32(0), reader.GetString(1)));

        return rows;
    }

    private static async Task<ProviderSnapshot?> ReadSnapshotAsync(
        NpgsqlConnection connection, int userId, int menuItemId, int providerId)
    {
        string sql = $"""
            SELECT name, surname, first_name, patronymic, phone_number, email, fax,
                   city_id, street_id, house_number, apartment_number, postal_code,
                   bank_id, inn, payment_account, xmin::text
            FROM public.providers
            WHERE id = @providerId
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
            """;

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("providerId", providerId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;

        var input = new ProviderInput(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6),
            reader.GetInt32(7), reader.GetInt32(8), reader.GetString(9), reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.GetInt32(12), reader.GetString(13), reader.GetString(14));

        return new ProviderSnapshot(providerId, reader.GetString(15), input);
    }

    private static async Task<ProviderRow?> SaveAsync(
        string connectionString, int userId, int menuItemId,
        ProviderInput input, ProviderSnapshot? original)
    {
        string write = original is null
            ? $"""
                INSERT INTO public.providers (
                    name, surname, first_name, patronymic, phone_number, email, fax,
                    city_id, street_id, house_number, apartment_number, postal_code,
                    bank_id, inn, payment_account
                )
                SELECT @name, @surname, @firstName, @patronymic, @phone, @email, @fax,
                       @cityId, @streetId, @houseNumber, @apartmentNumber, @postalCode,
                       @bankId, @inn, @paymentAccount
                WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND w)
                """
            : $"""
                UPDATE public.providers
                SET name = @name, surname = @surname, first_name = @firstName,
                    patronymic = @patronymic, phone_number = @phone, email = @email, fax = @fax,
                    city_id = @cityId, street_id = @streetId, house_number = @houseNumber,
                    apartment_number = @apartmentNumber, postal_code = @postalCode,
                    bank_id = @bankId, inn = @inn, payment_account = @paymentAccount
                WHERE id = @providerId AND xmin::text = @version
                  AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
                """;

        string sql = $"""
            WITH saved AS (
                {write}
                RETURNING id, name, surname, first_name, patronymic, phone_number, email, fax,
                          city_id, street_id, house_number, apartment_number, postal_code,
                          bank_id, inn, payment_account
            )
            SELECT {ProviderColumnsSql}
            FROM saved p
            {ProviderJoinsSql}
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("name", input.Name);
        command.Parameters.AddWithValue("surname", input.Surname);
        command.Parameters.AddWithValue("firstName", input.FirstName);
        command.Parameters.AddWithValue(
            "patronymic", NpgsqlDbType.Varchar, (object?)input.Patronymic ?? DBNull.Value);
        command.Parameters.AddWithValue("phone", input.Phone);
        command.Parameters.AddWithValue("email", input.Email);
        command.Parameters.AddWithValue("fax", input.Fax);
        command.Parameters.AddWithValue("cityId", input.CityId);
        command.Parameters.AddWithValue("streetId", input.StreetId);
        command.Parameters.AddWithValue("houseNumber", input.HouseNumber);
        command.Parameters.AddWithValue("apartmentNumber", input.ApartmentNumber);
        command.Parameters.AddWithValue(
            "postalCode", NpgsqlDbType.Varchar, (object?)input.PostalCode ?? DBNull.Value);
        command.Parameters.AddWithValue("bankId", input.BankId);
        command.Parameters.AddWithValue("inn", input.Inn);
        command.Parameters.AddWithValue("paymentAccount", input.PaymentAccount);

        if (original is not null)
        {
            command.Parameters.AddWithValue("providerId", original.Id);
            command.Parameters.AddWithValue("version", original.Version);
        }

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadProvider(reader) : null;
    }
}