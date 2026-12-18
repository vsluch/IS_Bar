using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace IS_Bar.Settings;

public partial class AppearanceView : UserControl
{
    private bool loading = true;

    public AppearanceView()
    {
        InitializeComponent();
        FontBox.ItemsSource = AppearanceProfile.Fonts;
        SizeBox.ItemsSource = AppearanceProfile.FontSizes;
        TextColorBox.ItemsSource = AppearanceProfile.TextColors;
        ThemeBox.ItemsSource = AppearanceProfile.Themes;
        RegionBox.ItemsSource = AppearanceProfile.Regions;
        SetChoices(AppearanceResources.Current);
    }

    private AppearanceProfile ReadChoices() => new(
        (string)FontBox.SelectedItem, (int)SizeBox.SelectedItem,
        (string)ThemeBox.SelectedValue, (string)RegionBox.SelectedValue, (string)TextColorBox.SelectedValue);

    private void SetChoices(AppearanceProfile profile)
    {
        loading = true;
        FontBox.SelectedItem = profile.FontFamily;
        SizeBox.SelectedItem = profile.FontSize;
        TextColorBox.SelectedValue = profile.TextColor;
        ThemeBox.SelectedValue = profile.Theme;
        RegionBox.SelectedValue = profile.Region;
        loading = false;
        RefreshPreview();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading)
            return;

        StatusText.Text = "";
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var pending = ReadChoices();
        var culture = CultureInfo.GetCultureInfo(pending.Region);
        Preview.Background = AppearanceResources.Background(pending.Theme);
        SampleText.FontFamily = new FontFamily(pending.FontFamily);
        SampleText.FontSize = pending.FontSize;
        SampleText.Foreground = AppearanceResources.Foreground(pending.TextColor);
        SampleText.Text = $"{DateOnly.FromDateTime(DateTime.Today).ToString("d", culture)} · {1234.56m.ToString("N2", culture)} ₽";
        SaveButton.IsEnabled = pending != AppearanceResources.Current;
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        var pending = ReadChoices();

        try
        {
            pending.Save(AppearanceProfile.FilePath);
            AppearanceResources.Apply(pending);
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Bar.SuccessText");
            StatusText.Text = "Настройки сохранены для следующих запусков на этом компьютере.";
            SaveButton.IsEnabled = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(ex);
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Bar.ErrorText");
            StatusText.Text = "Не удалось записать настройки. Изменения ещё можно сохранить повторно.";
        }
    }

    private void RestoreClick(object sender, RoutedEventArgs e)
    {
        SetChoices(AppearanceProfile.Default);
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Bar.MutedText");
        StatusText.Text = SaveButton.IsEnabled
            ? "Выбраны стандартные параметры. Нажми «Сохранить», чтобы применить их."
            : "Стандартные параметры уже действуют.";
    }
}
