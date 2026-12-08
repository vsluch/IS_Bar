using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Npgsql;
using System.Windows.Controls;

namespace IS_Bar.References;

public partial class EmployeeAddWindow : Window
{
    private readonly Func<NewEmployee, EmployeeTransfer?, Task<EmployeeRow?>> _saveAsync;
    private readonly NewEmployee? _original;
    private bool _isSaving;

    internal EmployeeRow? SavedEmployee { get; private set; }

    internal EmployeeAddWindow(
    IReadOnlyList<ReferenceRow> posts,
    IReadOnlyList<ReferenceRow> cities,
    IReadOnlyList<ReferenceRow> streets,
    Func<NewEmployee, EmployeeTransfer?, Task<EmployeeRow?>> saveAsync,
    NewEmployee? original = null)
    {
        _saveAsync = saveAsync;
        _original = original;
        InitializeComponent();

        PostBox.ItemsSource = posts;
        CityBox.ItemsSource = cities;
        StreetBox.ItemsSource = streets;
        BirthDatePicker.DisplayDateEnd = DateTime.Today;
        DismissedOnPicker.DisplayDateEnd = DateTime.Today;
        if (original is null)
        {
            if (posts.Count > 0) PostBox.SelectedIndex = 0;
            if (cities.Count > 0) CityBox.SelectedIndex = 0;
            if (streets.Count > 0) StreetBox.SelectedIndex = 0;
        }

        if (original is not null)
        {
            Title = "Изменить сотрудника";
            SurnameBox.Text = original.Surname;
            FirstNameBox.Text = original.FirstName;
            PatronymicBox.Text = original.Patronymic ?? "";
            HouseBox.Text = original.HouseNumber;

            DateTime originalBirthDate = original.BirthDate.ToDateTime(TimeOnly.MinValue);
            if (originalBirthDate <= DateTime.Today)
                BirthDatePicker.SelectedDate = originalBirthDate;

            SalaryBox.Text = original.Salary.ToString("0.##", CultureInfo.CurrentCulture);

            PostBox.SelectedValuePath = nameof(ReferenceRow.Id);
            CityBox.SelectedValuePath = nameof(ReferenceRow.Id);
            StreetBox.SelectedValuePath = nameof(ReferenceRow.Id);
            StatusBox.SelectedValuePath = "Tag";

            PostBox.SelectedValue = original.PostId;
            CityBox.SelectedValue = original.CityId;
            StreetBox.SelectedValue = original.StreetId;
            StatusBox.SelectedValue = original.Status;
            DismissedOnPicker.SelectedDate = original.DismissedOn?.ToDateTime(TimeOnly.MinValue);
            OrderDatePicker.SelectedDate = DateTime.Today;
        }
    }

    private void Status_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DismissalGroup is null)
            return;
        bool dismissed = StatusBox.SelectedItem is ComboBoxItem { Tag: "dismissed" };
        DismissalGroup.Visibility = dismissed ? Visibility.Visible : Visibility.Collapsed;
        if (dismissed && DismissedOnPicker.SelectedDate is null && _original?.Status != "dismissed")
            DismissedOnPicker.SelectedDate = DateTime.Today;
    }

    private void Post_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TransferGroup is not null)
        {
            bool isTransfer = _original is not null &&
                PostBox.SelectedItem is ReferenceRow post && post.Id != _original.PostId;

            TransferGroup.Visibility = isTransfer ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving)
            return;

        string surname = SurnameBox.Text.Trim();
        string firstName = FirstNameBox.Text.Trim();
        string patronymic = PatronymicBox.Text.Trim();
        string houseNumber = HouseBox.Text.Trim();

        if (surname.Length == 0 || firstName.Length == 0 ||
            surname.EnumerateRunes().Count() > 100 ||
            firstName.EnumerateRunes().Count() > 100 ||
            patronymic.EnumerateRunes().Count() > 100)
        {
            ErrorText.Text = "Укажи фамилию и имя. В каждом поле ФИО допускается до 100 символов.";
            return;
        }

        if (BirthDatePicker.SelectedDate is not DateTime birthDate ||
            birthDate.Date > DateTime.Today)
        {
            ErrorText.Text = "Укажи дату рождения, которая не позже сегодняшнего дня.";
            return;
        }

        string salaryText = SalaryBox.Text.Trim().Replace(',', '.');
        if (!decimal.TryParse(salaryText, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal salary) ||
            salary < 0 || salary > 9_999_999_999_999.99m ||
            salary != decimal.Round(salary, 2))
        {
            ErrorText.Text = "Укажи неотрицательный оклад с точностью до двух знаков после запятой.";
            return;
        }

        if (PostBox.SelectedItem is not ReferenceRow post ||
            CityBox.SelectedItem is not ReferenceRow city ||
            StreetBox.SelectedItem is not ReferenceRow street)
        {
            ErrorText.Text = "Выбери должность, город и улицу.";
            return;
        }

        if (houseNumber.Length == 0 || houseNumber.EnumerateRunes().Count() > 15)
        {
            ErrorText.Text = "Укажи номер дома длиной от 1 до 15 символов.";
            return;
        }

        if (StatusBox.SelectedItem is not ComboBoxItem { Tag: string status })
        {
            ErrorText.Text = "Выбери статус сотрудника.";
            return;
        }

        DateOnly? dismissedOn = null;
        if (status == "dismissed")
        {
            if (DismissedOnPicker.SelectedDate is DateTime dismissalDate &&
                dismissalDate.Date >= birthDate.Date && dismissalDate.Date <= DateTime.Today)
                dismissedOn = DateOnly.FromDateTime(dismissalDate);
            else
            {
                ErrorText.Text = "Укажи дату увольнения между датой рождения и сегодняшним днём.";
                return;
            }
        }

        EmployeeTransfer? transfer = null;

        if (_original is not null && post.Id != _original.PostId)
        {
            string reason = TransferReasonBox.Text.Trim();
            string orderNumber = OrderNumberBox.Text.Trim();

            if (reason.Length == 0 || reason.EnumerateRunes().Count() > 250 ||
                orderNumber.Length == 0 || orderNumber.EnumerateRunes().Count() > 20 ||
                OrderDatePicker.SelectedDate is not DateTime orderDate)
            {
                ErrorText.Text = "Для перевода укажи причину до 250 символов, номер до 20 символов и дату приказа.";
                return;
            }

            transfer = new EmployeeTransfer(reason, orderNumber, DateOnly.FromDateTime(orderDate));
        }

        var employee = new NewEmployee(
            surname, firstName, patronymic.Length == 0 ? null : patronymic,
            DateOnly.FromDateTime(birthDate), salary, post.Id, city.Id, street.Id,
            houseNumber, status, dismissedOn);

        _isSaving = true;
        Form.IsEnabled = false;
        ErrorText.Text = "";

        try
        {
            SavedEmployee = await _saveAsync(employee, transfer);

            if (SavedEmployee is null)
            {
                ErrorText.Text = _original is null
                    ? "У вас нет права на добавление сотрудников."
                    : "Запись изменилась, была удалена или право отозвано. Откройте карточку заново.";
            }
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                                           && ex.ConstraintName == "employment_history_order_number_key")
        {
            ErrorText.Text = "Приказ с таким номером уже внесён в историю.";
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            ErrorText.Text = "Должность, город или улица больше недоступны. Откройте список сотрудников заново.";
        }
        catch (NpgsqlException ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            ErrorText.Text = "Не удалось сохранить сотрудника.";
        }
        finally
        {
            _isSaving = false;
            Form.IsEnabled = true;
        }

        if (SavedEmployee is not null)
            DialogResult = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isSaving)
            e.Cancel = true;
    }
}

internal sealed record NewEmployee(
    string Surname, string FirstName, string? Patronymic, DateOnly BirthDate,
    decimal Salary, int PostId, int CityId, int StreetId,
    string HouseNumber, string Status, DateOnly? DismissedOn);

internal sealed record EmployeeTransfer(string Reason, string OrderNumber, DateOnly OrderDate);