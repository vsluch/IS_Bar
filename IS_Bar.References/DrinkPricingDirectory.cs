using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Npgsql;

namespace IS_Bar.References;

internal static class DrinkPricingDirectory
{
    internal static async Task<UserControl> OpenAsync(
        string connectionString, int userId, int menuItemId)
    {
        string sql = $"""
            SELECT name, cost, calculated_price, calculation_status
            FROM public.drink_price_calculation
            WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
            ORDER BY name, drink_id
            """;

        var rows = new List<DrinkPriceRow>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();

            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("menuItemId", menuItemId);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(new DrinkPriceRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetDecimal(1),
                    reader.IsDBNull(2) ? null : reader.GetDecimal(2),
                    reader.GetString(3)));
            }
        }

        var view = new TableView { DataContext = rows };
        view.TableTitle.Text = "Ценообразование напитков";
        view.SearchLabel.Content = "_Поиск по названию напитка";
        view.ActionsPanel.Visibility = Visibility.Collapsed;
        view.RecordsGrid.RowHeight = double.NaN;
        view.RecordsGrid.MinRowHeight = 38;

        AddColumn("Напиток", nameof(DrinkPriceRow.Name), 195);
        AddColumn("Себестоимость, руб.", nameof(DrinkPriceRow.Cost), 175, "N2");
        AddColumn("Цена +30%, руб.", nameof(DrinkPriceRow.Price), 150, "N2");

        var wrap = new Style(typeof(TextBlock));
        wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        wrap.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4)));

        view.RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Результат расчёта",
            Binding = new Binding(nameof(DrinkPriceRow.Status)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = wrap
        });

        var collection = CollectionViewSource.GetDefaultView(rows);
        collection.Filter = item => item is DrinkPriceRow row &&
            row.Name.Contains(view.SearchBox.Text.Trim(),
                StringComparison.CurrentCultureIgnoreCase);

        view.SearchBox.TextChanged += (_, _) => collection.Refresh();

        return view;

        void AddColumn(string header, string property, double width, string? format = null)
        {
            view.RecordsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Width = width,
                Binding = new Binding(property) { StringFormat = format, TargetNullValue = "—" }
            });
        }
    }
}

public sealed record DrinkPriceRow(
    string Name, decimal? Cost, decimal? Price, string Status);