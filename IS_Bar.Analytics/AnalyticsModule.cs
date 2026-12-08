using System.Windows.Controls;

namespace IS_Bar.Analytics;

public static class AnalyticsModule
{
    public static Task<UserControl> Dashboard(string connectionString, int userId, int menuItemId) =>
        Task.FromResult<UserControl>(new AnalyticsView(new AnalyticsStore(connectionString, userId, menuItemId)));
}
