using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Npgsql;

namespace IS_Bar.References;

internal static partial class ProvidersDirectory
{
    private static async Task ConfigureOffersAsync(
        TableView table, Window card, ObservableCollection<ProviderOfferRow> offers,
        string connectionString, int userId, int menuItemId, int providerId)
    {
        (bool Add, bool Edit, bool Delete) rights;
        var ingredients = new List<ReferenceRow>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            rights = await ReadRightsAsync(connection, userId, menuItemId);

            if (rights.Add)
                ingredients = await LoadChoicesAsync(connection, "public.ingredients");
        }

        table.AddRecordButton.Content = "Добавить товар";
        table.EditRecordButton.Content = "Изменить цену";
        table.DeleteRecordButton.Content = "Убрать товар";

        bool deleting = false;
        table.RecordsGrid.SelectionChanged += (_, _) => UpdateButtons();

        table.AddRecordButton.Click += (_, _) =>
        {
            if (rights.Add && !deleting)
                ShowEditor(null);
        };

        table.EditRecordButton.Click += (_, _) =>
        {
            if (rights.Edit && !deleting &&
                table.RecordsGrid.SelectedItem is ProviderOfferRow selected)
                ShowEditor(selected);
        };

        table.DeleteRecordButton.Click += async (_, _) =>
        {
            if (!rights.Delete || deleting ||
                table.RecordsGrid.SelectedItem is not ProviderOfferRow selected)
                return;

            var answer = BarDialog.Show(
                card, $"Убрать «{selected.Ingredient}» из ассортимента поставщика?",
                "Ассортимент", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
                return;

            deleting = true;
            UpdateButtons();

            try
            {
                if (await DeleteOfferAsync(
                    connectionString, userId, menuItemId, providerId, selected))
                {
                    offers.Remove(selected);
                }
                else if (card.IsVisible)
                {
                    BarDialog.Show(card,
                        "Позиция изменилась или недоступна. Открой карточку заново.",
                        "Ассортимент");
                }
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (card.IsVisible)
                    BarDialog.Show(card, "Не удалось убрать позицию из ассортимента.", "Ассортимент");
            }
            finally
            {
                deleting = false;
                UpdateButtons();
            }
        };

        UpdateButtons();

        void ShowEditor(ProviderOfferRow? original)
        {
            var choices = original is null
                ? ingredients.Where(item => !offers.Any(row => row.IngredientId == item.Id)).ToList()
                : new List<ReferenceRow> { new(original.IngredientId, original.Ingredient) };

            if (choices.Count == 0)
            {
                BarDialog.Show(card,
                    "В справочнике нет товаров, которые можно добавить.", "Ассортимент");
                return;
            }

            var editor = new ProviderOfferEditorWindow(
                choices, original,
                (ingredientId, price) => SaveOfferAsync(
                    connectionString, userId, menuItemId, providerId,
                    ingredientId, price, original))
            {
                Owner = card
            };

            if (editor.ShowDialog() != true ||
                editor.SavedOffer is not ProviderOfferRow saved)
                return;

            if (original is null)
                offers.Add(saved);
            else
                offers[offers.IndexOf(original)] = saved;

            table.RecordsGrid.SelectedItem = saved;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool selected = table.RecordsGrid.SelectedItem is ProviderOfferRow;
            table.TableTitle.Text = offers.Count == 0 ? "Ассортимент пока пуст" : "Ассортимент";
            table.AddRecordButton.IsEnabled = rights.Add && !deleting;
            table.EditRecordButton.IsEnabled = rights.Edit && !deleting && selected;
            table.DeleteRecordButton.IsEnabled = rights.Delete && !deleting && selected;
        }
    }

    private static async Task<ProviderOfferRow?> SaveOfferAsync(
        string connectionString, int userId, int menuItemId, int providerId,
        int ingredientId, decimal price, ProviderOfferRow? original)
    {
        string write = original is null
            ? $"""
                INSERT INTO public.providers_ingredients (provider_id, ingredient_id, price)
                SELECT @providerId, @ingredientId, @price
                WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND w)
                """
            : $"""
                UPDATE public.providers_ingredients
                SET price = @price
                WHERE id = @offerId AND provider_id = @providerId
                  AND ingredient_id = @ingredientId AND price = @oldPrice
                  AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
                """;

        string sql = $"""
            WITH saved AS (
                {write}
                RETURNING id, ingredient_id, price
            )
            SELECT s.id, s.ingredient_id, i.name, m.name, s.price
            FROM saved s
            JOIN public.ingredients i ON i.id = s.ingredient_id
            JOIN public.measures m ON m.id = i.measure_id
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("providerId", providerId);
        command.Parameters.AddWithValue("ingredientId", ingredientId);
        command.Parameters.AddWithValue("price", price);

        if (original is not null)
        {
            command.Parameters.AddWithValue("offerId", original.Id);
            command.Parameters.AddWithValue("oldPrice", original.Price);
        }

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? new ProviderOfferRow(
                reader.GetInt32(0), reader.GetInt32(1),
                reader.GetString(2), reader.GetString(3), reader.GetDecimal(4))
            : null;
    }

    private static async Task<bool> DeleteOfferAsync(
        string connectionString, int userId, int menuItemId,
        int providerId, ProviderOfferRow offer)
    {
        string sql = $"""
            DELETE FROM public.providers_ingredients
            WHERE id = @offerId AND provider_id = @providerId
              AND ingredient_id = @ingredientId AND price = @oldPrice
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND d)
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
        command.Parameters.AddWithValue("providerId", providerId);
        command.Parameters.AddWithValue("offerId", offer.Id);
        command.Parameters.AddWithValue("ingredientId", offer.IngredientId);
        command.Parameters.AddWithValue("oldPrice", offer.Price);

        return await command.ExecuteNonQueryAsync() == 1;
    }
}

internal sealed class ProviderOfferEditorWindow : Window
{
    private bool _saving;
    internal ProviderOfferRow? SavedOffer { get; private set; }

    internal ProviderOfferEditorWindow(
        IReadOnlyList<ReferenceRow> choices, ProviderOfferRow? original,
        Func<int, decimal, Task<ProviderOfferRow?>> saveAsync)
    {
        Title = original is null ? "Добавить товар" : "Изменить оптовую цену";
        Width = 430;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "AppWindowStyle");

        var form = new StackPanel();
        var ingredient = new ComboBox
        {
            ItemsSource = choices,
            DisplayMemberPath = nameof(ReferenceRow.Name),
            SelectedIndex = original is null ? -1 : 0,
            IsEnabled = original is null
        };
        var price = new TextBox
        {
            Text = original?.Price.ToString("0.##", CultureInfo.CurrentCulture) ?? "0"
        };
        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
        error.SetResourceReference(StyleProperty, "Bar.ErrorStyle");

        form.Children.Add(new Label { Content = "Товар", Target = ingredient });
        form.Children.Add(ingredient);
        form.Children.Add(new Label { Content = "Оптовая цена", Target = price });
        form.Children.Add(price);
        form.Children.Add(error);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button
        {
            Content = "Отмена",
            IsCancel = true,
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var save = new Button
        {
            Content = "Сохранить",
            IsDefault = true,
            Padding = new Thickness(12, 6, 12, 6)
        };
        save.SetResourceReference(StyleProperty, "Bar.PrimaryButtonStyle");
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        form.Children.Add(actions);

        Content = BarDialog.CreatePanel(form);

        save.Click += async (_, _) =>
        {
            if (_saving)
                return;

            if (ingredient.SelectedItem is not ReferenceRow selected)
            {
                error.Text = "Выбери товар.";
                return;
            }

            string value = price.Text.Trim().Replace(',', '.');
            if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out decimal amount) ||
                amount < 0 || amount > 99_999_999.99m ||
                amount != decimal.Round(amount, 2))
            {
                error.Text = "Введи цену от 0 до 99 999 999,99 с точностью до двух знаков после запятой.";
                price.Focus();
                return;
            }

            _saving = true;
            form.IsEnabled = false;
            error.Text = "";

            try
            {
                SavedOffer = await saveAsync(selected.Id, amount);
                if (SavedOffer is null)
                    error.Text = "Позиция изменилась или доступ отозван. Открой карточку заново.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                && ex.ConstraintName == "providers_ingredients_provider_ingredient_uidx")
            {
                error.Text = "Этот товар уже есть в ассортименте поставщика.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                error.Text = "Товар или поставщик больше недоступен. Открой карточку заново.";
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                error.Text = "Не удалось сохранить позицию.";
            }
            finally
            {
                _saving = false;
                form.IsEnabled = true;
            }

            if (SavedOffer is not null)
                DialogResult = true;
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving)
            e.Cancel = true;
    }
}