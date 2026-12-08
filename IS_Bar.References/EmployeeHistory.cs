using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Npgsql;

namespace IS_Bar.References;

internal static class EmployeeHistory
{
    internal static async Task ShowAsync(
        TableView source, Window owner, string connectionString,
        int userId, int menuItemId, EmployeeRow employee)
    {
        string sql = $"""
            SELECT h.order_date, h.order_number, p.name, h.transfer_reason
            FROM public.employment_history h
            JOIN public.posts p ON p.id = h.post_id
            WHERE h.employee_id = @employeeId
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
            ORDER BY h.order_date DESC, h.id DESC
            """;

        var rows = new List<EmployeeHistoryRow>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();

            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("menuItemId", menuItemId);
            command.Parameters.AddWithValue("employeeId", employee.Id);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(new EmployeeHistoryRow(
                    reader.GetFieldValue<DateOnly>(0), reader.GetString(1),
                    reader.GetString(2), reader.GetString(3)));
            }
        }

        if (!source.IsVisible || !owner.IsVisible)
            return;

        if (rows.Count == 0)
        {
            BarDialog.Show(
                owner, "Для сотрудника нет доступных записей истории.",
                "История перемещений");
            return;
        }

        var historyView = new TableView { DataContext = rows };
        historyView.TableTitle.Text = employee.FullName;
        historyView.SearchLabel.Content = "_Поиск по номеру приказа";
        historyView.ActionsPanel.Visibility = Visibility.Collapsed;
        historyView.RecordsGrid.RowHeight = double.NaN;
        historyView.RecordsGrid.MinRowHeight = 38;

        AddColumn("Дата приказа", nameof(EmployeeHistoryRow.OrderDate), 125, "d");
        AddColumn("Номер приказа", nameof(EmployeeHistoryRow.OrderNumber), 170);
        AddColumn("Должность", nameof(EmployeeHistoryRow.Position), 180);

        var wrap = new Style(typeof(TextBlock));
        wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        wrap.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4)));

        historyView.RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Причина",
            Binding = new Binding(nameof(EmployeeHistoryRow.Reason)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = wrap
        });

        var collectionView = CollectionViewSource.GetDefaultView(rows);
        collectionView.Filter = item =>
            item is EmployeeHistoryRow row &&
            row.OrderNumber.Contains(
                historyView.SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);

        historyView.SearchBox.TextChanged += (_, _) => collectionView.Refresh();

        var dialog = new Window
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Title = "История перемещений",
            Width = 900,
            Height = 480,
            Content = new Border { Padding = new Thickness(10), Child = historyView }
        };

        dialog.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        dialog.ShowDialog();

        void AddColumn(string header, string propertyName, double width, string? format = null)
        {
            historyView.RecordsGrid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(propertyName) { StringFormat = format },
                Width = width
            });
        }
    }
}

public sealed record EmployeeHistoryRow(
    DateOnly OrderDate, string OrderNumber, string Position, string Reason);