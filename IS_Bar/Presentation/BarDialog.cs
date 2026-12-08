using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace IS_Bar.Presentation;

internal static class BarDialog
{
    internal static Border CreatePanel(UIElement content)
    {
        var panel = new Border { Child = content, Margin = new Thickness(12) };
        panel.SetResourceReference(FrameworkElement.StyleProperty, "Bar.PanelStyle");
        return panel;
    }

    internal static MessageBoxResult Show(
        Window? owner, string message, string title = "ИС «Бар»",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        bool confirmation = buttons == MessageBoxButton.YesNo;
        MessageBoxResult result = confirmation ? MessageBoxResult.No : MessageBoxResult.OK;

        var window = new Window
        {
            Title = title,
            Width = 480,
            MaxHeight = SystemParameters.WorkArea.Height,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = owner is not null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen
        };
        if (owner is not null)
            window.Owner = owner;

        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Focusable = false };
        if (image is MessageBoxImage.Error or MessageBoxImage.Warning)
            text.SetResourceReference(TextBlock.ForegroundProperty,
                image == MessageBoxImage.Error ? "Bar.ErrorText" : "Bar.WarningText");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };

        if (confirmation)
        {
            var yes = AddButton("Да", MessageBoxResult.Yes, defaultResult == MessageBoxResult.Yes);
            yes.Margin = new Thickness(0, 0, 8, 0);
        }

        var close = AddButton(confirmation ? "Нет" : "ОК", result, defaultResult != MessageBoxResult.Yes);
        close.IsCancel = true;
        close.SetResourceReference(FrameworkElement.StyleProperty, "Bar.PrimaryButtonStyle");
        FocusManager.SetFocusedElement(window, close);

        var body = new DockPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        body.Children.Add(actions);
        body.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = text
        });
        window.Content = CreatePanel(body);
        window.ShowDialog();
        return result;

        Button AddButton(string label, MessageBoxResult value, bool isDefault)
        {
            var button = new Button { Content = label, IsDefault = isDefault, MinWidth = 72 };
            button.Click += (_, _) =>
            {
                result = value;
                window.DialogResult = true;
            };
            actions.Children.Add(button);
            return button;
        }
    }
}
