using System.Windows;
using System.Windows.Controls;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

internal sealed class PresetWindow : Window
{
    internal event Action<SavedPreset>? RunRequested;
    internal PresetWindow(IReadOnlyList<string> sources, SettingsService settings, Func<WheelItem, ToolParameters?> configure)
    {
        Title = "Named presets"; Width = 560; SizeToContent = SizeToContent.Height; MaxHeight = SystemParameters.WorkArea.Height - 48; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "Presets", FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Save reusable options for the first selected file. Presets contain no passwords or selected file paths.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) });
        var saved = new ListBox { Height = 125, DisplayMemberPath = "Name" }; panel.Children.Add(saved);
        saved.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush"); saved.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        saved.SetResourceReference(Control.BorderBrushProperty, "BorderBrush"); saved.ItemContainerStyle = (Style)FindResource("PlainListItem");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) }; panel.Children.Add(message);
        var operation = new ComboBox();
        var choices = Enum.GetValues<WheelMode>().SelectMany(mode => OperationRegistry.Query(sources[0], mode))
            .Where(item => item.UnavailableReason == null && PresetService.Supports(item.ToWheelItem(), sources[0])).ToArray();
        foreach (var choice in choices) operation.Items.Add(new ComboBoxItem { Content = choice.Title, Tag = choice });
        operation.SelectedIndex = choices.Length > 0 ? 0 : -1;
        panel.Children.Add(new TextBlock { Text = "New preset operation", Margin = new Thickness(0, 8, 0, 4) }); panel.Children.Add(operation);
        panel.Children.Add(new TextBlock { Text = "Preset name", Margin = new Thickness(0, 8, 0, 4) });
        var name = new TextBox(); panel.Children.Add(name);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var create = new Button { Content = "Configure & save" }; var remove = new Button { Content = "Delete", Margin = new Thickness(8, 0, 0, 0) };
        var run = new Button { Content = "Run selected", Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        buttons.Children.Add(create); buttons.Children.Add(remove); buttons.Children.Add(run); panel.Children.Add(buttons);
        void Refresh() { saved.ItemsSource = null; saved.ItemsSource = settings.Current.Presets; }
        Refresh();
        saved.SelectionChanged += (_, _) =>
        {
            string? reason = saved.SelectedItem is SavedPreset preset ? PresetService.Incompatibility(preset, sources) : "Select a saved preset.";
            message.Text = reason ?? "Ready for this selection."; run.IsEnabled = reason == null;
        };
        create.Click += (_, _) =>
        {
            try
            {
                if (operation.SelectedItem is not ComboBoxItem { Tag: OperationDescriptor item }) return;
                if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("Enter a preset name first.");
                var parameters = configure(item.ToWheelItem());
                if (parameters == null) return;
                PresetService.Save(settings.Current, PresetService.Create(name.Text, sources[0], item.ToWheelItem(), parameters));
                settings.SaveSettings(settings.Current); settings.Flush(); Refresh(); message.Text = settings.HasPendingSave ? "Preset is pending; settings could not be written." : "Preset saved.";
            }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        remove.Click += (_, _) => { if (saved.SelectedItem is SavedPreset preset) { settings.Current.Presets.Remove(preset); settings.SaveSettings(settings.Current); settings.Flush(); Refresh(); } };
        run.Click += (_, _) => { if (saved.SelectedItem is SavedPreset preset && PresetService.Incompatibility(preset, sources) == null) { Close(); RunRequested?.Invoke(preset); } };
    }
}
