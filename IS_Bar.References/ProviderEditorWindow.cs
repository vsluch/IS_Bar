using IS_Bar.Presentation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Npgsql;

namespace IS_Bar.References;

internal sealed class ProviderEditorWindow : Window
{
    private bool _saving;
    internal ProviderRow? SavedProvider { get; private set; }

    internal ProviderEditorWindow(
        IReadOnlyList<ReferenceRow> cities,
        IReadOnlyList<ReferenceRow> streets,
        IReadOnlyList<ReferenceRow> banks,
        Func<ProviderInput, Task<ProviderRow?>> saveAsync,
        ProviderInput? original = null)
    {
        Title = original is null ? "Новый поставщик" : "Изменить поставщика";
        Width = 680;
        MaxHeight = 720;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, "AppWindowStyle");

        var fields = new UniformGrid { Columns = 2 };
        var inputs = new List<(TextBox Box, string Label, int Max, bool Required)>();
        var form = new StackPanel();
        form.Children.Add(fields);

        var name = AddText("Название поставщика", original?.Name, 100);
        var phone = AddText("Телефон", original?.Phone, 15);
        var email = AddText("Почта", original?.Email, 255);
        var fax = AddText("Факс", original?.Fax, 15);
        var surname = AddText("Фамилия контакта", original?.Surname, 100);
        var firstName = AddText("Имя контакта", original?.FirstName, 100);
        var patronymic = AddText("Отчество", original?.Patronymic, 100, false);
        var postalCode = AddText("Почтовый индекс", original?.PostalCode, 12, false);

        int? cityId = original?.CityId
            ?? cities.FirstOrDefault(x => x.Name == "Новосибирск")?.Id;

        var city = AddChoice("Город", cities, cityId);
        var street = AddChoice("Улица", streets, original?.StreetId);
        var house = AddText("Дом", original?.HouseNumber, 15);
        var apartment = AddText("Квартира / офис", original?.ApartmentNumber, 15);
        var bank = AddChoice("Банк", banks, original?.BankId);
        var inn = AddText("ИНН", original?.Inn, 12);
        var account = AddText("Расчётный счёт", original?.PaymentAccount, 20);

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
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var save = new Button
        {
            Content = "Сохранить",
            IsDefault = true,
            Padding = new Thickness(14, 6, 14, 6)
        };

        save.SetResourceReference(StyleProperty, "Bar.PrimaryButtonStyle");

        actions.Children.Add(cancel);
        actions.Children.Add(save);
        form.Children.Add(actions);

        Content = BarDialog.CreatePanel(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = form
        });

        save.Click += async (_, _) =>
        {
            if (_saving)
                return;

            foreach (var field in inputs)
            {
                int count = Value(field.Box).EnumerateRunes().Count();

                if (field.Required && count == 0)
                {
                    error.Text = $"Заполни поле «{field.Label}».";
                    field.Box.Focus();
                    return;
                }

                if (count > field.Max)
                {
                    error.Text = $"Поле «{field.Label}» допускает до {field.Max} символов.";
                    field.Box.Focus();
                    return;
                }
            }

            string emailValue = Value(email);
            if (!MailAddress.TryCreate(emailValue, out var address) ||
                !string.Equals(address.Address, emailValue, StringComparison.OrdinalIgnoreCase))
            {
                error.Text = "Введи адрес электронной почты.";
                email.Focus();
                return;
            }

            string innValue = Value(inn);
            string accountValue = Value(account);

            if (innValue.Length is not (10 or 12) || !innValue.All(char.IsAsciiDigit))
            {
                error.Text = "ИНН должен состоять из 10 или 12 цифр.";
                inn.Focus();
                return;
            }

            if (accountValue.Length != 20 || !accountValue.All(char.IsAsciiDigit))
            {
                error.Text = "Расчётный счёт должен состоять из 20 цифр.";
                account.Focus();
                return;
            }

            if (city.SelectedItem is not ReferenceRow selectedCity ||
                street.SelectedItem is not ReferenceRow selectedStreet ||
                bank.SelectedItem is not ReferenceRow selectedBank)
            {
                error.Text = "Выбери город, улицу и банк.";
                return;
            }

            var input = new ProviderInput(
                Value(name), Value(surname), Value(firstName), Optional(patronymic),
                Value(phone), emailValue, Value(fax), selectedCity.Id, selectedStreet.Id,
                Value(house), Value(apartment), Optional(postalCode),
                selectedBank.Id, innValue, accountValue);

            _saving = true;
            form.IsEnabled = false;
            error.Text = "";

            try
            {
                SavedProvider = await saveAsync(input);
                if (SavedProvider is null)
                    error.Text = "Запись изменилась, была удалена или доступ отозван. Открой список заново.";
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                error.Text = ex.ConstraintName switch
                {
                    "providers_name_key" => "Поставщик с таким названием уже есть.",
                    "providers_email_key" => "Эта почта уже используется.",
                    "providers_inn_key" => "Этот ИНН уже используется.",
                    "providers_payment_account_key" => "Этот расчётный счёт уже используется.",
                    "providers_phone_number_key" => "Этот телефон уже используется.",
                    _ => "Запись нарушает ограничение уникальности."
                };
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                error.Text = "Город, улица или банк больше недоступны. Открой форму заново.";
            }
            catch (NpgsqlException ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                error.Text = "Не удалось сохранить поставщика.";
            }
            finally
            {
                _saving = false;
                form.IsEnabled = true;
            }

            if (SavedProvider is not null)
                DialogResult = true;
        };

        void AddField(string label, Control control)
        {
            var field = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
            field.Children.Add(new Label { Content = label, Target = control });
            field.Children.Add(control);
            fields.Children.Add(field);
        }

        TextBox AddText(string label, string? text, int max, bool required = true)
        {
            var box = new TextBox { Text = text ?? "" };
            AddField(label, box);
            inputs.Add((box, label, max, required));
            return box;
        }

        ComboBox AddChoice(string label, IReadOnlyList<ReferenceRow> options, int? id)
        {
            var box = new ComboBox
            {
                ItemsSource = options,
                DisplayMemberPath = nameof(ReferenceRow.Name),
                SelectedValuePath = nameof(ReferenceRow.Id),
                SelectedValue = id
            };

            AddField(label, box);
            return box;
        }

        static string Value(TextBox box) => box.Text.Trim();

        static string? Optional(TextBox box)
            => Value(box) is { Length: > 0 } value ? value : null;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving)
            e.Cancel = true;
    }
}

internal sealed record ProviderInput(
    string Name, string Surname, string FirstName, string? Patronymic, string Phone,
    string Email, string Fax, int CityId, int StreetId, string HouseNumber,
    string ApartmentNumber, string? PostalCode, int BankId, string Inn, string PaymentAccount);
