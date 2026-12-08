using System.Windows.Controls;

namespace IS_Bar.Help;

public static class HelpModule
{
    public static Task<UserControl> UserGuide(string connectionString, int userId, int menuItemId) =>
        Task.FromResult<UserControl>(new GuideView());

    public static Task<UserControl> About(string connectionString, int userId, int menuItemId) =>
        Task.FromResult<UserControl>(new AboutView());
}
