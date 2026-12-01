using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using Npgsql;

namespace IS_Bar.References;

public static class ReferenceModule
{
    public static async Task<UserControl> Cities(string connectionString)
    {
        const string sql = "SELECT id, name FROM public.cities ORDER BY id";
        var rows = new List<CityRow>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            rows.Add(new CityRow(reader.GetInt32(0), reader.GetString(1)));
        }

        return new TableView { DataContext = rows };
    }
}

public record CityRow(int Id, string Name);