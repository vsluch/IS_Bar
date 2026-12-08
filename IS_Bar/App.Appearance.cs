using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;

namespace IS_Bar;

public partial class App
{
    private void ApplySavedAppearance(object sender, StartupEventArgs e)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "IS_Bar.Settings.dll");
            var assembly = Assembly.LoadFrom(path);
            var module = assembly.GetType("IS_Bar.Settings.SettingsModule", throwOnError: true)!;
            var initialize = module.GetMethod("InitializeAppearance", BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException(module.FullName, "InitializeAppearance");
            initialize.CreateDelegate<Action>()();
        }
        catch (Exception ex)
        {
            // The styles in App.xaml remain available if the settings module cannot be loaded.
            Debug.WriteLine(ex);
        }
    }
}
