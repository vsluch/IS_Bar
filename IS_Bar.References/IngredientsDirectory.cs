using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Npgsql;
using NpgsqlTypes;

namespace IS_Bar.References;

internal static class IngredientsDirectory
{
    private const string Columns = "i.id, i.name, i.remaining, i.measure_id, m.name";

    private const string UsageSql = """
        SELECT EXISTS (
            SELECT 1 FROM public.providers_ingredients WHERE ingredient_id = @rowId
            UNION ALL
            SELECT 1 FROM public.ingredients_drinks WHERE ingredient_id = @rowId
            UNION ALL
            SELECT 1 FROM public.ingredients_dishes WHERE ingredient_id = @rowId
        )
        """;

    internal static async Task<UserControl> OpenAsync(
           string connectionString, int userId, int menuItemId, bool stockOnly = false)
    {
        var rows = new ObservableCollection<IngredientRow>();
        var units = new List<ReferenceRow>();
        bool canAdd = false, canEdit = false, canDelete = false;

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

            string sql = $"""
                SELECT {Columns}
                FROM public.ingredients i
                JOIN public.measures m ON m.id = i.measure_id
                WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql})
                ORDER BY i.name, i.id
                """;

            await using (var command = new NpgsqlCommand(sql, connection))
            {
                AddAccessParameters(command, userId, menuItemId);

                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    rows.Add(ReadRow(reader));
            }

            if (canAdd || canEdit)
            {
                await using var command = new NpgsqlCommand(
                    "SELECT id, name FROM public.measures ORDER BY name, id", connection);

                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    units.Add(new ReferenceRow(reader.GetInt32(0), reader.GetString(1)));
            }
        }

        var view = new TableView { DataContext = rows };
        view.TableTitle.Text = stockOnly ? "Складские остатки" : "Товары и ингредиенты";
        if (stockOnly)
        {
            view.ActionsPanel.Visibility = Visibility.Collapsed;
            view.StockFilterPanel.Visibility = Visibility.Visible;
        }
        view.SearchLabel.Content = "_Поиск по названию";

        AddColumn("Код", new Binding(nameof(IngredientRow.Id)), new DataGridLength(65));
        AddColumn("Название", new Binding(nameof(IngredientRow.Name)),
            new DataGridLength(1, DataGridLengthUnitType.Star));
        AddColumn("Остаток", new Binding(nameof(IngredientRow.Remaining))
        { StringFormat = "N2", TargetNullValue = "—" }, new DataGridLength(145));
        AddColumn("Единица измерения", new Binding(nameof(IngredientRow.Measure)),
            new DataGridLength(200));

        var collection = CollectionViewSource.GetDefaultView(rows);

        collection.Filter = item =>
        {
            if (item is not IngredientRow row ||
                !row.Name.Contains(view.SearchBox.Text.Trim(),
                    StringComparison.CurrentCultureIgnoreCase))
                return false;

            if (!stockOnly)
                return true;

            return view.StockFilterBox.SelectedValue switch
            {
                "available" => row.Remaining is > 0,
                "out" => row.Remaining is 0,
                "unknown" => row.Remaining is null,
                _ => true
            };
        };

        view.SearchBox.TextChanged += (_, _) => collection.Refresh();

        if (stockOnly)
        {
            view.StockFilterBox.SelectionChanged += (_, _) => collection.Refresh();
            return view;
        }

        bool deleting = false;
        view.RecordsGrid.SelectionChanged += (_, _) => UpdateButtons();

        view.AddRecordButton.Click += (_, _) =>
        {
            if (canAdd && !deleting)
                ShowEditor(null);
        };

        view.EditRecordButton.Click += (_, _) =>
        {
            if (canEdit && !deleting && view.RecordsGrid.SelectedItem is IngredientRow row)
                ShowEditor(row);
        };

        view.DeleteRecordButton.Click += async (_, _) =>
        {
            if (!canDelete || deleting ||
                view.RecordsGrid.SelectedItem is not IngredientRow row ||
                Window.GetWindow(view) is not Window owner)
                return;

            var answer = BarDialog.Show(
                owner, $"Удалить товар «{row.Name}»?", "Товары и ингредиенты",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
                return;

            deleting = true;
            UpdateButtons();

            try
            {
                var result = await ReferenceModule.DeleteRowAsync(
                    connectionString, userId, menuItemId,
                    "public.ingredients", row.Id, row.Name, UsageSql);

                if (result == ReferenceModule.DeleteResult.Deleted)
                {
                    rows.Remove(row);
                }
                else if (view.IsVisible && owner.IsVisible)
                {
                    string message = result == ReferenceModule.DeleteResult.InUse
                        ? "Товар используется в рецептуре или у поставщика. Удалить его нельзя."
                        : "Запись изменилась или недоступна. Открой справочник заново.";

                    BarDialog.Show(owner, message, "Товары и ингредиенты");
                }
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (view.IsVisible && owner.IsVisible)
                    BarDialog.Show(owner, "Не удалось удалить товар.", "Товары и ингредиенты");
            }
            finally
            {
                deleting = false;
                UpdateButtons();
            }
        };

        UpdateButtons();
        return view;

        void AddColumn(string header, Binding binding, DataGridLength width)
            => view.RecordsGrid.Columns.Add(new DataGridTextColumn
            { Header = header, Binding = binding, Width = width });

        void UpdateButtons()
        {
            bool selected = view.RecordsGrid.SelectedItem is IngredientRow;
            view.AddRecordButton.IsEnabled = canAdd && !deleting;
            view.EditRecordButton.IsEnabled = canEdit && !deleting && selected;
            view.DeleteRecordButton.IsEnabled = canDelete && !deleting && selected;
        }

        void ShowEditor(IngredientRow? original)
        {
            if (Window.GetWindow(view) is not Window owner)
                return;

            var dialog = new IngredientEditorWindow(
                units, original,
                (name, remaining, measureId) => SaveAsync(
                    connectionString, userId, menuItemId, name, remaining, measureId, original))
            {
                Owner = owner
            };

            if (dialog.ShowDialog() != true || dialog.Saved is not IngredientRow saved)
                return;

            if (original is null)
                rows.Add(saved);
            else
                rows[rows.IndexOf(original)] = saved;

            view.RecordsGrid.SelectedItem = saved;
        }
    }

    private static async Task<IngredientSaveResult> SaveAsync(
        string connectionString, int userId, int menuItemId,
        string name, decimal? remaining, int measureId, IngredientRow? original)
    {
        bool changingMeasure = original is not null && original.MeasureId != measureId;

        string write = original is null
            ? $"""
                INSERT INTO public.ingredients (name, remaining, measure_id)
                SELECT @name, @remaining, @measureId
                WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND w)
                """
            : $"""
                UPDATE public.ingredients
                SET name = @name, remaining = @remaining, measure_id = @measureId
                WHERE id = @rowId AND name = @oldName AND measure_id = @oldMeasureId
                  AND remaining IS NOT DISTINCT FROM @oldRemaining
                  AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
                """;

        string sql = $"""
            WITH saved AS ({write} RETURNING id, name, remaining, measure_id)
            SELECT {Columns}
            FROM saved i
            JOIN public.measures m ON m.id = i.measure_id
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var transaction = changingMeasure
            ? await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted)
            : null;

        if (changingMeasure && original is not null)
        {
            string lockSql = $"""
                SELECT 1 FROM public.ingredients WHERE id = @rowId
                AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
                FOR UPDATE
                """;

            await using var lockRow = new NpgsqlCommand(lockSql, connection, transaction);
            AddAccessParameters(lockRow, userId, menuItemId);
            lockRow.Parameters.AddWithValue("rowId", original.Id);

            if (await lockRow.ExecuteScalarAsync() is null)
                return new IngredientSaveResult(null);

            await using var usage = new NpgsqlCommand(UsageSql, connection, transaction);
            usage.Parameters.AddWithValue("rowId", original.Id);

            if (await usage.ExecuteScalarAsync() is true)
                return new IngredientSaveResult(null, MeasureInUse: true);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddAccessParameters(command, userId, menuItemId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue(
            "remaining", NpgsqlDbType.Numeric, (object?)remaining ?? DBNull.Value);
        command.Parameters.AddWithValue("measureId", measureId);

        if (original is not null)
        {
            command.Parameters.AddWithValue("rowId", original.Id);
            command.Parameters.AddWithValue("oldName", original.Name);
            command.Parameters.AddWithValue("oldMeasureId", original.MeasureId);
            command.Parameters.AddWithValue(
                "oldRemaining", NpgsqlDbType.Numeric, (object?)original.Remaining ?? DBNull.Value);
        }

        IngredientRow? saved;
        await using (var reader = await command.ExecuteReaderAsync())
            saved = await reader.ReadAsync() ? ReadRow(reader) : null;

        if (transaction is not null)
            await transaction.CommitAsync();

        return new IngredientSaveResult(saved);
    }

    private static void AddAccessParameters(NpgsqlCommand command, int userId, int menuItemId)
    {
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("menuItemId", menuItemId);
    }

    private static IngredientRow ReadRow(NpgsqlDataReader reader)
        => new(reader.GetInt32(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetDecimal(2),
            reader.GetInt32(3), reader.GetString(4));
}

public sealed record IngredientRow(
    int Id, string Name, decimal? Remaining, int MeasureId, string Measure);

internal sealed record IngredientSaveResult(IngredientRow? Row, bool MeasureInUse = false);

internal sealed class IngredientEditorWindow : Window
{
    private bool _saving;
    internal IngredientRow? Saved { get; private set; }

    internal IngredientEditorWindow(
        IReadOnlyList<ReferenceRow> units, IngredientRow? original,
        Func<string, decimal?, int, Task<IngredientSaveResult>> saveAsync)
    {
        Title = original is null ? "Новый товар" : "Изменить товар";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "AppWindowStyle");

        var form = new StackPanel();
        var name = new TextBox { Text = original?.Name ?? "" };
        var remaining = new TextBox
        {
            Text = original is null
                ? "0"
                : original.Remaining?.ToString("0.##", CultureInfo.CurrentCulture) ?? ""
        };
        var measure = new ComboBox
        {
            ItemsSource = units,
            DisplayMemberPath = nameof(ReferenceRow.Name),
            SelectedValuePath = nameof(ReferenceRow.Id),
            SelectedValue = original?.MeasureId
        };
        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
        error.SetResourceReference(StyleProperty, "Bar.ErrorStyle");

        AddField("Название товара", name);
        AddField("Остаток (пусто, если неизвестен)", remaining);
        AddField("Единица измерения", measure);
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
            Margin = new Thickness(8, 0, 0, 0),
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

            string title = name.Text.Trim();
            if (title.EnumerateRunes().Count() is 0 or > 100)
            {
                error.Text = "Введи название длиной от 1 до 100 символов.";
                return;
            }

            decimal? amount = null;
            string text = remaining.Text.Trim().Replace(',', '.');

            if (text.Length != 0)
            {
                if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out decimal value) ||
                    value < 0 || value > 9_999_999_999_999.99m ||
                    value != decimal.Round(value, 2))
                {
                    error.Text = "Укажи допустимый неотрицательный остаток с точностью до двух знаков.";
                    return;
                }

                amount = value;
            }

            if (measure.SelectedItem is not ReferenceRow unit)
            {
                error.Text = "Выбери единицу измерения.";
                return;
            }

            _saving = true;
            form.IsEnabled = false;
            error.Text = "";

            try
            {
                var result = await saveAsync(title, amount, unit.Id);
                Saved = result.Row;

                if (Saved is null)
                    error.Text = result.MeasureInUse
                        ? "Товар используется в рецептуре или у поставщика. Сменить единицу нельзя."
                        : "Запись изменилась или доступ отозван. Открой справочник заново.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                && ex.ConstraintName == "ingredients_name_key")
            {
                error.Text = "Товар с таким названием уже есть.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                error.Text = "Единица измерения больше недоступна.";
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                error.Text = "Не удалось сохранить товар.";
            }
            finally
            {
                _saving = false;
                form.IsEnabled = true;
            }

            if (Saved is not null)
                DialogResult = true;
        };

        void AddField(string label, Control control)
        {
            form.Children.Add(new Label { Content = label, Target = control });
            form.Children.Add(control);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving)
            e.Cancel = true;
    }
}