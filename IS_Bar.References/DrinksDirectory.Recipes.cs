using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Npgsql;
using NpgsqlTypes;

namespace IS_Bar.References;

internal static partial class DrinksDirectory
{
    private static async Task ConfigureRecipeActionsAsync(
        TableView table, Window card, ObservableCollection<DrinkRecipeRow> rows,
        string connectionString, int userId, int menuItemId, int drinkId, Catalog catalog)
    {
        bool canAdd = false, canEdit = false, canDelete = false;
        var ingredients = new List<ReferenceRow>();
        var measures = new List<ReferenceRow>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();

            await using (var rights = new NpgsqlCommand(
                $"SELECT w, e, d {ReferenceModule.PermissionSql}", connection))
            {
                AddAccessParameters(rights, userId, menuItemId);

                await using var reader = await rights.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    canAdd = reader.GetBoolean(0);
                    canEdit = reader.GetBoolean(1);
                    canDelete = reader.GetBoolean(2);
                }
            }

            if (canAdd || canEdit)
            {
                ingredients = await LoadRecipeChoicesAsync(connection, "public.ingredients");
                measures = await LoadRecipeChoicesAsync(connection, "public.measures");
            }
        }

        if (!canAdd && !canEdit && !canDelete)
        {
            table.ActionsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        table.AddRecordButton.Content = new TextBlock
        {
            Text = "Добавить ингредиент",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center
        };
        table.EditRecordButton.Content = "Изменить";
        table.DeleteRecordButton.Content = "Убрать из состава";

        bool deleting = false;
        table.RecordsGrid.SelectionChanged += (_, _) => UpdateButtons();

        table.AddRecordButton.Click += (_, _) =>
        {
            if (canAdd && !deleting)
                ShowEditor(null);
        };

        table.EditRecordButton.Click += (_, _) =>
        {
            if (canEdit && !deleting &&
                table.RecordsGrid.SelectedItem is DrinkRecipeRow selected)
                ShowEditor(selected);
        };

        table.DeleteRecordButton.Click += async (_, _) =>
        {
            if (!canDelete || deleting ||
                table.RecordsGrid.SelectedItem is not DrinkRecipeRow selected)
                return;

            var answer = BarDialog.Show(card,
                $"Убрать «{selected.Ingredient}» из состава?", "Рецептура",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
                return;

            deleting = true;
            UpdateButtons();

            try
            {
                if (await DeleteRecipeRowAsync(
                    connectionString, userId, menuItemId, drinkId, catalog, selected))
                {
                    rows.Remove(selected);
                }
                else if (card.IsVisible)
                {
                    BarDialog.Show(card,
                        "Строка изменилась или недоступна. Открой состав заново.", "Рецептура");
                }
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (card.IsVisible)
                    BarDialog.Show(card, "Не удалось удалить строку рецептуры.", "Рецептура");
            }
            finally
            {
                deleting = false;
                UpdateButtons();
            }
        };

        UpdateButtons();

        void ShowEditor(DrinkRecipeRow? original)
        {
            if (ingredients.Count == 0 || measures.Count == 0)
            {
                BarDialog.Show(card, "Для рецептуры нужны товары и единицы измерения.", "Рецептура");
                return;
            }

            var editor = new DrinkRecipeEditorWindow(
                ingredients, measures, original,
                (ingredientId, measureId, quantity) => SaveRecipeRowAsync(
                    connectionString, userId, menuItemId, drinkId, catalog,
                    ingredientId, measureId, quantity, original))
            {
                Owner = card
            };

            if (editor.ShowDialog() != true ||
                editor.Saved is not DrinkRecipeRow saved)
                return;

            if (original is null)
                rows.Add(saved);
            else
                rows[rows.IndexOf(original)] = saved;

            table.RecordsGrid.SelectedItem = saved;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool selected = table.RecordsGrid.SelectedItem is DrinkRecipeRow;
            table.TableTitle.Text = rows.Count == 0 ? "Состав пока не задан" : catalog.RecipeTitle;
            table.AddRecordButton.IsEnabled = canAdd && !deleting;
            table.EditRecordButton.IsEnabled = canEdit && !deleting && selected;
            table.DeleteRecordButton.IsEnabled = canDelete && !deleting && selected;
        }
    }

    private static async Task<List<ReferenceRow>> LoadRecipeChoicesAsync(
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

    private static string RecipeRowFilter(Catalog catalog) => $"""
        WHERE id = @rowId AND {catalog.RecipeKey} = @drinkId
          AND ingredient_id = @oldIngredientId AND recipe_measure_id = @oldMeasureId
          AND quantity IS NOT DISTINCT FROM @oldQuantity
        """;

    private static async Task<DrinkRecipeRow?> SaveRecipeRowAsync(
        string connectionString, int userId, int menuItemId, int drinkId, Catalog catalog,
        int ingredientId, int measureId, decimal quantity, DrinkRecipeRow? original)
    {
        string write = original is null
            ? $"""
                INSERT INTO {catalog.RecipeTable} ({catalog.RecipeKey}, ingredient_id, recipe_measure_id, quantity)
                SELECT @drinkId, @ingredientId, @measureId, @quantity
                WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND w)
                """
            : $"""
                UPDATE {catalog.RecipeTable}
                SET ingredient_id = @ingredientId, recipe_measure_id = @measureId, quantity = @quantity
                {RecipeRowFilter(catalog)}
                  AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
                """;

        string sql = $"""
            WITH saved AS (
                {write}
                RETURNING id, ingredient_id, recipe_measure_id, quantity
            )
            SELECT s.id, s.ingredient_id, s.recipe_measure_id, i.name, s.quantity, m.name
            FROM saved s
            JOIN public.ingredients i ON i.id = s.ingredient_id
            JOIN public.measures m ON m.id = s.recipe_measure_id
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        AddAccessParameters(command, userId, menuItemId);
        command.Parameters.AddWithValue("drinkId", drinkId);
        command.Parameters.AddWithValue("ingredientId", ingredientId);
        command.Parameters.AddWithValue("measureId", measureId);
        command.Parameters.AddWithValue("quantity", quantity);

        if (original is not null)
            AddOriginalRecipeParameters(command, original);

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync()
            ? new DrinkRecipeRow(
                reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetDecimal(4), reader.GetString(5))
            : null;
    }

    private static async Task<bool> DeleteRecipeRowAsync(
        string connectionString, int userId, int menuItemId,
        int drinkId, Catalog catalog, DrinkRecipeRow original)
    {
        string sql = $"""
            DELETE FROM {catalog.RecipeTable}
            {RecipeRowFilter(catalog)}
              AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND d)
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);
        AddAccessParameters(command, userId, menuItemId);
        command.Parameters.AddWithValue("drinkId", drinkId);
        AddOriginalRecipeParameters(command, original);

        return await command.ExecuteNonQueryAsync() == 1;
    }

    private static void AddOriginalRecipeParameters(
        NpgsqlCommand command, DrinkRecipeRow original)
    {
        command.Parameters.AddWithValue("rowId", original.Id);
        command.Parameters.AddWithValue("oldIngredientId", original.IngredientId);
        command.Parameters.AddWithValue("oldMeasureId", original.MeasureId);
        command.Parameters.AddWithValue(
            "oldQuantity", NpgsqlDbType.Numeric, (object?)original.Quantity ?? DBNull.Value);
    }
}

internal sealed class DrinkRecipeEditorWindow : Window
{
    private bool _saving;
    internal DrinkRecipeRow? Saved { get; private set; }

    internal DrinkRecipeEditorWindow(
        IReadOnlyList<ReferenceRow> ingredients,
        IReadOnlyList<ReferenceRow> measures,
        DrinkRecipeRow? original,
        Func<int, int, decimal, Task<DrinkRecipeRow?>> saveAsync)
    {
        Title = original is null ? "Добавить ингредиент" : "Изменить ингредиент";
        Width = 450;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "AppWindowStyle");

        var form = new StackPanel();
        var ingredient = AddChoice("Ингредиент", ingredients, original?.IngredientId);
        var measure = AddChoice("Единица измерения", measures, original?.MeasureId);
        var quantity = new TextBox
        {
            Text = original is null
                ? "1"
                : original.Quantity?.ToString("0.##", CultureInfo.CurrentCulture) ?? ""
        };

        form.Children.Add(new Label { Content = "Количество", Target = quantity });
        form.Children.Add(quantity);

        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
        error.SetResourceReference(StyleProperty, "Bar.ErrorStyle");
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
            Padding = new Thickness(12, 6, 12, 6)
        };
        var save = new Button
        {
            Content = "Сохранить",
            IsDefault = true,
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(8, 0, 0, 0)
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

            if (ingredient.SelectedItem is not ReferenceRow selectedIngredient ||
                measure.SelectedItem is not ReferenceRow selectedMeasure)
            {
                error.Text = "Выбери ингредиент и единицу измерения.";
                return;
            }

            string text = quantity.Text.Trim().Replace(',', '.');

            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out decimal amount) ||
                amount <= 0 || amount > 99_999_999.99m ||
                amount != decimal.Round(amount, 2))
            {
                error.Text = "Введи количество больше нуля с точностью до двух знаков после запятой.";
                quantity.Focus();
                return;
            }

            _saving = true;
            form.IsEnabled = false;
            error.Text = "";

            try
            {
                Saved = await saveAsync(selectedIngredient.Id, selectedMeasure.Id, amount);
                if (Saved is null)
                    error.Text = "Строка изменилась или доступ отозван. Открой состав заново.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                error.Text = "Позиция, ингредиент или единица измерения больше недоступны.";
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                error.Text = "Не удалось сохранить строку рецептуры.";
            }
            finally
            {
                _saving = false;
                form.IsEnabled = true;
            }

            if (Saved is not null)
                DialogResult = true;
        };

        ComboBox AddChoice(string label, IReadOnlyList<ReferenceRow> options, int? id)
        {
            var box = new ComboBox
            {
                ItemsSource = options,
                DisplayMemberPath = nameof(ReferenceRow.Name),
                SelectedValuePath = nameof(ReferenceRow.Id),
                SelectedValue = id
            };
            if (original is null && options.Count > 0)
                box.SelectedIndex = 0;
            form.Children.Add(new Label { Content = label, Target = box });
            form.Children.Add(box);
            return box;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving)
            e.Cancel = true;
    }
}