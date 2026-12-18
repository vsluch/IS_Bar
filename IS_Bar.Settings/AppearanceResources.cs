using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace IS_Bar.Settings;

internal static class AppearanceResources
{
    internal static AppearanceProfile Current { get; private set; } = AppearanceProfile.Default;

    internal static void Apply(AppearanceProfile profile)
    {
        var culture = CultureInfo.GetCultureInfo(profile.Region);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;

        var resources = Application.Current.Resources;
        double scale = profile.FontSize / 16.0;
        resources["WindowBackgroundBrush"] = Background(profile.Theme);
        resources["Bar.Text"] = Foreground(profile.TextColor);
        resources["UiLanguage"] = XmlLanguage.GetLanguage(profile.Region);
        resources["UiFontFamily"] = new FontFamily(profile.FontFamily);
        resources["UiFontSize"] = (double)profile.FontSize;
        resources["UiMenuFontSize"] = Math.Round(20 * scale);
        resources["UiSectionFontSize"] = Math.Round(24 * scale);
        resources["UiButtonFontSize"] = Math.Round(25 * scale);
        resources["UiLoginFieldFontSize"] = Math.Round(30 * scale);
        resources["UiLoginTitleFontSize"] = Math.Round(35 * scale);
        resources["UiTableRowHeight"] = Math.Round(38 * scale);
        Current = profile;
    }

    internal static Brush Background(string theme)
    {
        var brush = new SolidColorBrush(theme switch
        {
            "forest" => Color.FromRgb(25, 55, 48),
            "graphite" => Color.FromRgb(51, 53, 60),
            _ => Color.FromRgb(26, 37, 54)
        });
        brush.Freeze();
        return brush;
    }

    internal static Brush Foreground(string colorId)
    {
        var choice = AppearanceProfile.TextColors.First(color => color.Id == colorId);
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(choice.Hex));
        brush.Freeze();
        return brush;
    }
}
