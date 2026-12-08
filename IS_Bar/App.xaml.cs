using System.Configuration;
using System.Data;
using System.Windows;

namespace IS_Bar;


public partial class App : Application
{
    internal const string ConnectionString = "Host=localhost;Port=5432;Database=lab3;Username=wpf;Password=wpf_password";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShowLoginWindow();
    }

    private void ShowLoginWindow()
    {
        var login = new LoginWindow();
        MainWindow = login;

        if (login.ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        var mainWindow = new MainWindow(login.AuthenticatedUserId);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();
    }


    internal void SignOut(MainWindow window)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        window.Close();
        ShowLoginWindow();
    }
}

