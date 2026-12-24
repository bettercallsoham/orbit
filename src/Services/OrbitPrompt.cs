using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orbit.Views;

namespace Orbit.Services;

/// <summary>Orbit-styled modal prompts with the same results as the WPF message box calls they replace.</summary>
internal static class OrbitPrompt
{
    internal static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage icon) =>
        Show(null, message, title, buttons, icon);

    internal static MessageBoxResult Show(Window? owner, string message, string title, MessageBoxButton buttons, MessageBoxImage icon)
    {
        owner ??= Application.Current?.MainWindow is { IsVisible: true } main ? main : null;
        var prompt = new Window
        {
            Title = title, Width = 470, MinWidth = 380, SizeToContent = SizeToContent.Height,
            MaxHeight = SystemParameters.WorkArea.Height - 48, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false
        };
        UtilitySurface.Apply(prompt);
        if (owner is { IsVisible: true }) prompt.Owner = owner;

        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        prompt.Content = root;

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        string color = icon switch
        {
            MessageBoxImage.Error => "DangerBrush",
            MessageBoxImage.Warning => "WarningBrush",
            _ => "AccentBrush"
        };
        string subtle = icon switch
        {
            MessageBoxImage.Error => "DangerSubtleBrush",
            MessageBoxImage.Warning => "WarningSubtleBrush",
            _ => "AccentSubtleBrush"
        };
        string glyph = icon switch
        {
            MessageBoxImage.Error => "\uE783",
            MessageBoxImage.Warning => "\uE7BA",
            MessageBoxImage.Question => "\uE897",
            _ => "\uE946"
        };
        var iconBadge = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 12, 0) };
        iconBadge.SetResourceReference(Border.BackgroundProperty, subtle);
        var iconText = new TextBlock { Text = glyph, FontFamily = (FontFamily)prompt.FindResource("IconFont"), FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        iconText.SetResourceReference(TextBlock.ForegroundProperty, color);
        iconBadge.Child = iconText;
        header.Children.Add(iconBadge);
        var heading = UtilitySurface.Title(title); heading.FontSize = 18; heading.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(heading);
        root.Children.Add(header);

        var body = UtilitySurface.Description(message);
        body.FontSize = 13;
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height - 240) };
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0) };
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        MessageBoxResult result = buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.No : MessageBoxResult.Cancel;
        void Add(string label, MessageBoxResult value, bool primary, bool isDefault = false, bool isCancel = false)
        {
            var button = primary ? UtilitySurface.Primary(label) : UtilitySurface.Secondary(label);
            button.Margin = new Thickness(8, 0, 0, 0);
            button.IsDefault = isDefault; button.IsCancel = isCancel;
            button.Click += (_, _) => { result = value; prompt.Close(); };
            footer.Children.Add(button);
        }
        switch (buttons)
        {
            case MessageBoxButton.OK:
                result = MessageBoxResult.OK;
                Add("OK", MessageBoxResult.OK, true, isDefault: true, isCancel: true);
                break;
            case MessageBoxButton.OKCancel:
                Add("Cancel", MessageBoxResult.Cancel, false, isCancel: true);
                Add("OK", MessageBoxResult.OK, true, isDefault: true);
                break;
            case MessageBoxButton.YesNo:
                Add("No", MessageBoxResult.No, false, isCancel: true);
                Add("Yes", MessageBoxResult.Yes, true, isDefault: true);
                break;
            case MessageBoxButton.YesNoCancel:
                Add("Cancel", MessageBoxResult.Cancel, false, isCancel: true);
                Add("No", MessageBoxResult.No, false);
                Add("Yes", MessageBoxResult.Yes, true, isDefault: true);
                break;
        }
        prompt.ShowDialog();
        return result;
    }
}
