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

internal static partial class ProvidersDirectory
{
    private const string ProviderColumnsSql = """
        p.id, p.name,
        concat_ws(' ', p.surname, p.first_name, NULLIF(btrim(p.patronymic), '')),
        p.phone_number, p.email, p.fax,
        concat_ws(', ', NULLIF(btrim(p.postal_code), ''), c.name, s.name,
                  'д. ' || p.house_number, 'кв. ' || p.apartment_number),
        b.name, p.inn, p.payment_account
        """;

    private const string ProviderJoinsSql = """
        JOIN public.cities c ON c.id = p.city_id
        JOIN public.streets s ON s.id = p.street_id
        JOIN public.banks b ON b.id = p.bank_id
        """;

    internal static async Task<UserControl> OpenAsync(
        string connectionString, int userId, int menuItemId)
    {
        string sql = $"""
            SELECT {ProviderColumnsSql}
            FROM public.providers p
            {ProviderJoinsSql}
            WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
            ORDER BY p.name, p.id
            """;

        var rows = new ObservableCollection<ProviderRow>();
        (bool Add, bool Edit, bool Delete) rights;

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            rights = await ReadRightsAsync(connection, userId, menuItemId);

            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("menuItemId", menuItemId);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(ReadProvider(reader));
        }

        var view = new TableView { DataContext = rows };
        view.TableTitle.Text = "Поставщики";
        view.SearchLabel.Content = "_Поиск по названию поставщика";
        view.DetailsButton.Content = "Ассортимент";
        view.DetailsButton.Visibility = Visibility.Visible;

        AddColumn(view, "Код", nameof(ProviderRow.Id), 65);
        AddColumn(view, "Поставщик", nameof(ProviderRow.Name), 190);
        AddColumn(view, "Контактное лицо", nameof(ProviderRow.Contact), 210);
        AddColumn(view, "Телефон", nameof(ProviderRow.Phone), 150);
        AddColumn(view, "Почта", nameof(ProviderRow.Email), 220);
        AddColumn(view, "Банк", nameof(ProviderRow.Bank), 160);

        var collection = CollectionViewSource.GetDefaultView(rows);
        collection.Filter = item => item is ProviderRow row &&
            row.Name.Contains(view.SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);

        view.SearchBox.TextChanged += (_, _) => collection.Refresh();

        bool openingDialog = false;
        view.RecordsGrid.SelectionChanged += (_, _) => UpdateButtons();

        view.AddRecordButton.Click += async (_, _) =>
        {
            if (rights.Add)
                await RunDialogAsync(owner => EditAsync(owner, null));
        };

        view.EditRecordButton.Click += async (_, _) =>
        {
            if (rights.Edit && view.RecordsGrid.SelectedItem is ProviderRow selected)
                await RunDialogAsync(owner => EditAsync(owner, selected));
        };

        view.DetailsButton.Click += async (_, _) =>
        {
            if (view.RecordsGrid.SelectedItem is ProviderRow selected)
            {
                await RunDialogAsync(owner => ShowAssortmentAsync(
                    view, owner, connectionString, userId, menuItemId, selected.Id));
            }
        };

        view.DeleteRecordButton.Click += async (_, _) =>
        {
            if (rights.Delete && view.RecordsGrid.SelectedItem is ProviderRow selected)
            {
                await RunDialogAsync(owner => DeleteSelectedAsync(owner, selected),
                    "Не удалось удалить поставщика.");
            }
        };

        UpdateButtons();
        return view;

        async Task EditAsync(Window owner, ProviderRow? selected)
        {
            var saved = await ShowEditorAsync(
                view, owner, connectionString, userId, menuItemId, selected);

            if (saved is null)
                return;

            if (selected is null)
                rows.Add(saved);
            else
                rows[rows.IndexOf(selected)] = saved;

            view.RecordsGrid.SelectedItem = saved;
        }

        async Task DeleteSelectedAsync(Window owner, ProviderRow selected)
        {
            var answer = BarDialog.Show(
                owner, $"Удалить поставщика «{selected.Name}» (код {selected.Id})?",
                "Удаление поставщика", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
                return;

            var result = await ReferenceModule.DeleteRowAsync(
                connectionString, userId, menuItemId,
                "public.providers", selected.Id, selected.Name,
                "SELECT EXISTS (SELECT 1 FROM public.providers_ingredients WHERE provider_id = @rowId)");

            if (result == ReferenceModule.DeleteResult.Deleted)
            {
                rows.Remove(selected);
                return;
            }

            if (view.IsVisible && owner.IsVisible)
            {
                string message = result == ReferenceModule.DeleteResult.InUse
                    ? "У поставщика есть позиции в ассортименте. Удалить его нельзя."
                    : "Запись изменилась, была удалена или право отозвано. Открой список заново.";

                BarDialog.Show(owner, message, "Удаление поставщика",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        async Task RunDialogAsync(Func<Window, Task> open, string errorMessage = "Не удалось загрузить данные поставщика.")
        {
            if (openingDialog || Window.GetWindow(view) is not Window owner)
                return;

            openingDialog = true;
            UpdateButtons();

            try
            {
                await open(owner);
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, "Не удалось загрузить данные поставщика.", "Поставщики");
            }
            finally
            {
                openingDialog = false;
                UpdateButtons();
            }
        }

        void UpdateButtons()
        {
            bool selected = view.RecordsGrid.SelectedItem is ProviderRow;
            view.AddRecordButton.IsEnabled = rights.Add && !openingDialog;
            view.EditRecordButton.IsEnabled = rights.Edit && !openingDialog && selected;
            view.DetailsButton.IsEnabled = !openingDialog && selected;
            view.DeleteRecordButton.IsEnabled = rights.Delete && !openingDialog && selected;
        }
    }

    private static async Task ShowAssortmentAsync(
        TableView source, Window owner, string connectionString,
        int userId, int menuItemId, int providerId)
    {
        string sql = $"""
            SELECT {ProviderColumnsSql}, pi.id, pi.ingredient_id, i.name, m.name, pi.price
            FROM public.providers p
            {ProviderJoinsSql}
            LEFT JOIN public.providers_ingredients pi ON pi.provider_id = p.id
            LEFT JOIN public.ingredients i ON i.id = pi.ingredient_id
            LEFT JOIN public.measures m ON m.id = i.measure_id
            WHERE p.id = @providerId
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
            ORDER BY i.name, pi.id
            """;

        ProviderRow? provider = null;
        var offers = new ObservableCollection<ProviderOfferRow>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();

            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("userId", userId);
            command.Parameters.AddWithValue("menuItemId", menuItemId);
            command.Parameters.AddWithValue("providerId", providerId);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                provider ??= ReadProvider(reader);
                if (!reader.IsDBNull(10))
                {
                    offers.Add(new ProviderOfferRow(
                        reader.GetInt32(10),
                        reader.GetInt32(11),
                        reader.GetString(12),
                        reader.GetString(13),
                        reader.GetDecimal(14)));
                }
            }
        }

        if (!source.IsVisible || !owner.IsVisible)
            return;

        if (provider is null)
        {
            BarDialog.Show(owner, "Поставщик недоступен для просмотра.", "Поставщики");
            return;
        }

        var table = new TableView { DataContext = offers };
        table.TableTitle.Text = offers.Count == 0 ? "Ассортимент пока пуст" : "Ассортимент";
        table.SearchLabel.Content = "_Поиск по товару";

        AddColumn(table, "Товар / ингредиент", nameof(ProviderOfferRow.Ingredient), 290);
        AddColumn(table, "Единица измерения", nameof(ProviderOfferRow.Measure), 190);
        AddColumn(table, "Оптовая цена", nameof(ProviderOfferRow.Price), 160, "N2");

        var collection = CollectionViewSource.GetDefaultView(offers);
        collection.Filter = item => item is ProviderOfferRow row &&
            row.Ingredient.Contains(table.SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);

        table.SearchBox.TextChanged += (_, _) => collection.Refresh();

        var info = new TextBlock
        {
            Text = $"Контакт: {provider.Contact}  •  Телефон: {provider.Phone}  •  Факс: {provider.Fax}\n" +
                   $"Почта: {provider.Email}\nАдрес: {provider.Address}\n" +
                   $"Банк: {provider.Bank}  •  ИНН: {provider.Inn}  •  Счёт: {provider.PaymentAccount}",
            TextWrapping = TextWrapping.Wrap
        };

        var content = new DockPanel { Margin = new Thickness(10) };
        var contactPanel = BarDialog.CreatePanel(info);
        contactPanel.Margin = new Thickness(0, 0, 0, 12);
        contactPanel.Padding = new Thickness(16);
        DockPanel.SetDock(contactPanel, Dock.Top);
        content.Children.Add(contactPanel);
        content.Children.Add(table);

        var dialog = new Window
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Title = provider.Name,
            Width = 900,
            Height = 520,
            Content = content
        };

        dialog.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        await ConfigureOffersAsync(table, dialog, offers, connectionString, userId, menuItemId, providerId);

        if (!source.IsVisible || !owner.IsVisible)
            return;
        dialog.ShowDialog();
    }

    private static ProviderRow ReadProvider(NpgsqlDataReader reader)
        => new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9));

    private static void AddColumn(
        TableView view, string header, string propertyName, double width, string? format = null)
    {
        view.RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(propertyName) { StringFormat = format },
            Width = width
        });
    }
}

public sealed record ProviderRow(
    int Id, string Name, string Contact, string Phone, string Email, string Fax,
    string Address, string Bank, string Inn, string PaymentAccount);

public sealed record ProviderOfferRow(
    int Id, int IngredientId, string Ingredient, string Measure, decimal Price);

