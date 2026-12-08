using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Npgsql;

namespace IS_Bar.Settings;

public partial class ChangePasswordView : UserControl
{
    private readonly PasswordService account;
    private CancellationTokenSource? activeRequest;

    internal ChangePasswordView(PasswordService account, string login)
    {
        this.account = account;
        InitializeComponent();
        AccountText.Text = $"Учётная запись «{login}»";
    }

    private async void ChangeClick(object sender, RoutedEventArgs e)
    {
        if (activeRequest is not null)
            return;

        string current = CurrentPasswordBox.Password;
        string next = NewPasswordBox.Password;
        if (string.IsNullOrEmpty(current))
        {
            ShowStatus("Введи текущий пароль.", "Bar.ErrorText");
            CurrentPasswordBox.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(next) || Encoding.UTF8.GetByteCount(next) > 72)
        {
            ShowStatus("Введи новый пароль длиной до 72 байт. Для кириллицы и эмодзи допустимо меньше символов.", "Bar.ErrorText");
            NewPasswordBox.Focus();
            return;
        }

        if (next != ConfirmPasswordBox.Password)
        {
            ShowStatus("Новый пароль и подтверждение различаются.", "Bar.ErrorText");
            ConfirmPasswordBox.Focus();
            return;
        }

        if (next == current)
        {
            ShowStatus("Введи пароль, который отличается от текущего.", "Bar.ErrorText");
            NewPasswordBox.Focus();
            return;
        }

        using var request = new CancellationTokenSource();
        activeRequest = request;
        FormPanel.IsEnabled = false;
        ShowStatus("Проверяется текущий пароль…", "Bar.MutedText");
        try
        {
            var result = await account.ChangeAsync(current, next, request.Token);
            switch (result)
            {
                case PasswordChangeResult.Changed:
                    CurrentPasswordBox.Clear();
                    NewPasswordBox.Clear();
                    ConfirmPasswordBox.Clear();
                    ShowStatus("Пароль изменён. При следующем входе используй новый пароль.", "Bar.SuccessText");
                    break;
                case PasswordChangeResult.IncorrectCurrentPassword:
                    CurrentPasswordBox.Clear();
                    ShowStatus("Текущий пароль введён неверно.", "Bar.ErrorText");
                    break;
                case PasswordChangeResult.AccountChanged:
                    ShowStatus("Данные учётной записи или права изменились. Войди в приложение заново.", "Bar.ErrorText");
                    break;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            StatusText.Text = "";
        }
        catch (NpgsqlException ex)
        {
            Debug.WriteLine(ex);
            ShowStatus(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }
                ? "База данных отклонила смену пароля из-за недостаточных прав (SQLSTATE 42501)."
                : "Не удалось изменить пароль в базе данных.", "Bar.ErrorText");
        }
        catch (Exception ex) when (ex is BCrypt.Net.SaltParseException or ArgumentException)
        {
            Debug.WriteLine(ex.GetType().Name);
            ShowStatus("Не удалось проверить сохранённый пароль. Обратись к администратору.", "Bar.ErrorText");
        }
        finally
        {
            activeRequest = null;
            FormPanel.IsEnabled = true;
        }
    }

    private void ViewUnloaded(object sender, RoutedEventArgs e) => activeRequest?.Cancel();

    private void ShowStatus(string message, string foregroundKey)
    {
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
        StatusText.Text = message;
    }
}
