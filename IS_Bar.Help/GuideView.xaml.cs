using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IS_Bar.Help;

public partial class GuideView : UserControl
{
    public GuideView()
    {
        InitializeComponent();
        Topics.ItemsSource = GuideContent.Topics;
        Topics.SelectedIndex = 0;
    }

    private void Topics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ReadingPane?.ScrollToTop();
    }

    private void OpenFigure_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: GuideContent.Figure figure })
            return;

        var owner = Window.GetWindow(this);
        var preview = new Window
        {
            Owner = owner,
            Title = figure.Caption,
            Width = 1080,
            Height = 750,
            MinWidth = 480,
            MinHeight = 350,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            WindowState = owner?.WindowState == WindowState.Maximized
                ? WindowState.Maximized
                : WindowState.Normal,
            ShowInTaskbar = false
        };

        var body = new DockPanel();
        var close = new Button
        {
            Content = "Закрыть",
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        close.Click += (_, _) => preview.Close();
        DockPanel.SetDock(close, Dock.Bottom);
        body.Children.Add(close);
        body.Children.Add(new Image
        {
            Source = new BitmapImage(figure.ImageUri),
            Stretch = Stretch.Uniform
        });

        var panel = new Border { Child = body, Margin = new Thickness(12) };
        panel.SetResourceReference(StyleProperty, "Bar.PanelStyle");
        preview.Content = panel;
        preview.ShowDialog();
    }
}
