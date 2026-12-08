using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Npgsql;
using NpgsqlTypes;

namespace IS_Bar.References;

internal static partial class DrinksDirectory
{
    private static async Task<DrinkRow?> SaveCatalogAsync(
        string connectionString, int userId, int menuItemId, Catalog catalog,
        DrinkRow? original, CatalogItem item)
    {
        bool isDish = catalog == Dishes;
        string extraColumns = isDish ? "price" : "container_id, strength";
        string extraValues = isDish ? "@price" : "@containerId, @strength";
        string extraUpdate = isDish ? "price = @price" : "container_id = @containerId, strength = @strength";

        string write = original is null
            ? $"""
                INSERT INTO {catalog.Table} (name, serving_size, {extraColumns})
                SELECT @name, @portion, {extraValues}
                WHERE EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND w)
                """
            : $"""
                UPDATE {catalog.Table}
                SET name = @name, serving_size = @portion, {extraUpdate}
                WHERE id = @id AND xmin::text = @version
                  AND EXISTS (SELECT 1 {ReferenceModule.PermissionSql} AND e)
                """;

        string read = isDish
            ? "NULL::text, NULL::float8, d.price, NULL::integer"
            : "c.name, d.strength, p.calculated_price, d.container_id";
        string joins = isDish ? "" : """
            JOIN public.beverage_containers c ON c.id = d.container_id
            LEFT JOIN public.drink_price_calculation p ON p.drink_id = d.id
            """;

        string sql = $"""
            WITH saved AS (
                {write}
                RETURNING id, name, serving_size, {extraColumns}, xmin::text AS version
            )
            SELECT d.id, d.name, d.serving_size, {read}, d.version
            FROM saved d
            {joins}
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        AddAccessParameters(command, userId, menuItemId);
        command.Parameters.AddWithValue("name", item.Name);
        command.Parameters.AddWithValue("portion", item.Portion);
        if (isDish)
            command.Parameters.AddWithValue("price", NpgsqlDbType.Numeric, (object?)item.Price ?? DBNull.Value);
        else
        {
            command.Parameters.AddWithValue("containerId", item.ContainerId!.Value);
            command.Parameters.AddWithValue("strength", NpgsqlDbType.Double, (object?)item.Strength ?? DBNull.Value);
        }

        if (original is not null)
        {
            command.Parameters.AddWithValue("id", original.Id);
            command.Parameters.AddWithValue("version", original.Version);
        }

        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadCatalogRow(reader) : null;
    }
}

internal sealed record CatalogItem(
    string Name, string Portion, int? ContainerId, double? Strength, decimal? Price);

internal sealed class CatalogItemEditorWindow : Window
{
    private bool saving;
    internal DrinkRow? Saved { get; private set; }

    internal CatalogItemEditorWindow(
        bool isDish, DrinkRow? original, IReadOnlyList<ReferenceRow> containers,
        Func<CatalogItem, Task<DrinkRow?>> saveAsync)
    {
        string itemName = isDish ? "закуску" : "напиток";
        Title = original is null ? $"Добавить {itemName}" : $"Изменить {itemName}";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "AppWindowStyle");

        var form = new StackPanel();
        var name = new TextBox { Text = original?.Name ?? "" };
        var portion = new TextBox
        {
            Text = original?.ServingSize ?? (isDish ? "100 г" : "100 мл")
        };

        AddField("Название", name);
        AddField("Размер порции", portion);

        var container = new ComboBox
        {
            ItemsSource = containers,
            DisplayMemberPath = nameof(ReferenceRow.Name),
            SelectedValuePath = nameof(ReferenceRow.Id)
        };
        var strength = new TextBox
        {
            Text = original is null ? "0" : original.Strength?.ToString("G", CultureInfo.CurrentCulture) ?? ""
        };
        var price = new TextBox
        {
            Text = original?.Price?.ToString("0.##", CultureInfo.CurrentCulture) ?? ""
        };

        if (isDish)
            AddField("Розничная цена, ₽ (при наличии)", price);
        else
        {
            if (original is null)
                container.SelectedIndex = 0;
            else
                container.SelectedValue = original.ContainerId;
            AddField("Ёмкость", container);
            AddField("Крепость, % (при наличии)", strength);
        }

        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
        error.SetResourceReference(StyleProperty, "Bar.ErrorStyle");
        form.Children.Add(error);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Padding = new Thickness(12, 6, 12, 6) };
        var save = new Button
        {
            Content = "Сохранить",
            IsDefault = true,
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(8, 0, 0, 0)
        };
        save.SetResourceReference(StyleProperty, "Bar.PrimaryButtonStyle");
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        form.Children.Add(buttons);

        Content = BarDialog.CreatePanel(form);
        Loaded += (_, _) => name.Focus();
        save.Click += async (_, _) =>
        {
            if (saving)
                return;

            string itemNameText = name.Text.Trim();
            string portionText = portion.Text.Trim();
            if (itemNameText.EnumerateRunes().Count() is < 1 or > 50 ||
                portionText.EnumerateRunes().Count() is < 1 or > 20)
            {
                error.Text = "Укажите название до 50 символов и размер порции до 20 символов.";
                return;
            }

            int? containerId = null;
            double? alcohol = null;
            decimal? retailPrice = null;
            if (isDish)
            {
                string priceText = price.Text.Trim().Replace(',', '.');
                if (priceText.Length > 0)
                {
                    if (!decimal.TryParse(priceText, NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out decimal amount) ||
                        amount <= 0 || amount > 99_999_999.99m || decimal.Round(amount, 2) != amount)
                    {
                        error.Text = "Укажите цену больше нуля с точностью до двух знаков после запятой.";
                        return;
                    }
                    retailPrice = amount;
                }
            }
            else
            {
                if (container.SelectedItem is not ReferenceRow selected)
                {
                    error.Text = "Выберите ёмкость для подачи.";
                    return;
                }
                containerId = selected.Id;

                string strengthText = strength.Text.Trim().Replace(',', '.');
                if (strengthText.Length > 0)
                {
                    if (!double.TryParse(strengthText, NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out double amount) || !double.IsFinite(amount) || amount is < 0 or > 100)
                    {
                        error.Text = "Крепость должна быть числом от 0 до 100.";
                        return;
                    }
                    alcohol = amount;
                }
            }

            saving = true;
            form.IsEnabled = false;
            error.Text = "";
            try
            {
                Saved = await saveAsync(new CatalogItem(itemNameText, portionText, containerId, alcohol, retailPrice));
                if (Saved is null)
                    error.Text = "Запись изменилась или недоступна. Закройте форму и откройте справочник заново.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                error.Text = "Выбранная ёмкость больше недоступна. Откройте форму заново.";
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                error.Text = "Не удалось сохранить запись.";
            }
            finally
            {
                saving = false;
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
        if (saving)
            e.Cancel = true;
    }
}
