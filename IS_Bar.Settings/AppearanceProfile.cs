using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace IS_Bar.Settings;

internal sealed record AppearanceProfile(
    string FontFamily, int FontSize, string Theme, string Region, string TextColor = "default")
{
    internal static readonly AppearanceProfile Default = new("Segoe UI", 16, "navy", "ru-RU");
    internal static readonly string[] Fonts = ["Segoe UI", "Arial", "Tahoma"];
    internal static readonly int[] FontSizes = [14, 16, 18, 20];
    internal static readonly TextColorChoice[] TextColors =
    [
        new("default", "Светлый", "#EBF1F7"),
        new("ivory", "Кремовый", "#FFE6BF"),
        new("ice", "Голубой", "#BFDFFF"),
        new("sage", "Светло-зелёный", "#BEEBCE"),
        new("lilac", "Сиреневый", "#E6D0FF"),
        new("rose", "Розовый", "#FFD5E4")
    ];
    internal static readonly Choice[] Themes =
    [
        new("navy", "Тёмно-синий"),
        new("forest", "Тёмно-зелёный"),
        new("graphite", "Графитовый")
    ];
    internal static readonly Choice[] Regions =
    [
        new("ru-RU", "Россия"),
        new("en-GB", "Великобритания"),
        new("en-US", "США")
    ];

    internal static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IS_Bar", "appearance.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static AppearanceProfile Load(string path)
    {
        try
        {
            if (File.Exists(path) &&
                JsonSerializer.Deserialize<AppearanceProfile>(File.ReadAllText(path)) is { } stored)
            {
                return stored.Normalize();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine(ex);
        }

        return Default;
    }

    internal void Save(string path)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".appearance-{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(Normalize(), JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private AppearanceProfile Normalize() => new(
        Fonts.Contains(FontFamily) ? FontFamily : Default.FontFamily,
        FontSizes.Contains(FontSize) ? FontSize : Default.FontSize,
        Themes.Any(theme => theme.Id == Theme) ? Theme : Default.Theme,
        Regions.Any(region => region.Id == Region) ? Region : Default.Region,
        TextColors.Any(color => color.Id == TextColor) ? TextColor : Default.TextColor);

    internal sealed record Choice(string Id, string Title);
    internal sealed record TextColorChoice(string Id, string Title, string Hex);
}
