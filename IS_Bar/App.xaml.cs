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

        var login = new LoginWindow();
        if(login.ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        var mainWindow = new MainWindow(login.AuthenticatedUserId);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();

    }
}

