using System.Windows.Controls;

namespace IS_Bar.Settings;

public static class SettingsModule
{
    private static bool initialized;

    public static void InitializeAppearance()
    {
        if (initialized)
            return;

        AppearanceResources.Apply(AppearanceProfile.Load(AppearanceProfile.FilePath));
        initialized = true;
    }

    public static Task<UserControl> Appearance(string connectionString, int userId, int menuItemId)
    {
        InitializeAppearance();
        return Task.FromResult<UserControl>(new AppearanceView());
    }

    public static async Task<UserControl> ChangePassword(string connectionString, int userId, int menuItemId)
    {
        var account = new PasswordService(connectionString, userId, menuItemId);
        string? login = await account.GetLoginAsync();
        if (login is null)
            throw new InvalidOperationException("Смена пароля недоступна для этой учётной записи.");

        return new ChangePasswordView(account, login);
    }
}
