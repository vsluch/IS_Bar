using System.Configuration;
using System.Data;
using System.Windows;

namespace IS_Bar;


public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var login = new LoginWindow();
        login.ShowDialog();

    }
}

