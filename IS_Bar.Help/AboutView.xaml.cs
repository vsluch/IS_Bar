using System.Reflection;
using System.Windows.Controls;

namespace IS_Bar.Help;

public partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        VersionText.Text = version is null ? "" : $"Версия {version}";
    }
}
