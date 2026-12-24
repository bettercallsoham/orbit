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
        UtilitySurface.Apply(this);
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(UtilitySurface.Title("Presets"));
        var guidance = UtilitySurface.Description("Save reusable options for the first selected file. Presets contain no passwords or selected file paths.");
        guidance.Margin = new Thickness(0, 8, 0, 14); panel.Children.Add(guidance);
        var savedHost = new Grid { Height = 125 }; panel.Children.Add(savedHost);
        var saved = new ListBox { DisplayMemberPath = "Name" }; savedHost.Children.Add(saved);
        saved.Style = (Style)FindResource("UtilityList"); saved.ItemContainerStyle = (Style)FindResource("UtilityListItem");
        var empty = UtilitySurface.Description("No presets yet. Choose an operation below to save one.");
        empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center;
        empty.IsHitTestVisible = false; savedHost.Children.Add(empty);
        var message = UtilitySurface.Description(""); message.Margin = new Thickness(0, 8, 0, 8); panel.Children.Add(message);
        var operation = new ComboBox();
        var choices = Enum.GetValues<WheelMode>().SelectMany(mode => OperationRegistry.Query(sources[0], mode))
            .Where(item => item.UnavailableReason == null && PresetService.Supports(item.ToWheelItem(), sources[0])).ToArray();
        foreach (var choice in choices) operation.Items.Add(new ComboBoxItem { Content = choice.Title, Tag = choice });
        operation.SelectedIndex = choices.Length > 0 ? 0 : -1;
        var operationLabel = UtilitySurface.Label("New preset operation"); operationLabel.Margin = new Thickness(0, 8, 0, 4); panel.Children.Add(operationLabel); panel.Children.Add(operation);
        var nameLabel = UtilitySurface.Label("Preset name"); nameLabel.Margin = new Thickness(0, 8, 0, 4); panel.Children.Add(nameLabel);
        var name = new TextBox(); panel.Children.Add(name);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var create = UtilitySurface.Secondary("Configure & save");
        var remove = UtilitySurface.Secondary("Delete"); remove.Margin = new Thickness(8, 0, 0, 0);
        var run = UtilitySurface.Primary("Run selected"); run.Margin = new Thickness(8, 0, 0, 0); run.IsEnabled = false;
        buttons.Children.Add(create); buttons.Children.Add(remove); buttons.Children.Add(run); panel.Children.Add(buttons);
        void Refresh()
        {
            saved.ItemsSource = null; saved.ItemsSource = settings.Current.Presets;
            empty.Visibility = settings.Current.Presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Refresh();
        saved.SelectionChanged += (_, _) =>
        {
            string? reason = saved.SelectedItem is SavedPreset preset ? PresetService.Incompatibility(preset, sources) : "Select a saved preset.";
            message.Text = reason ?? "Ready for this selection.";
            message.SetResourceReference(TextBlock.ForegroundProperty, reason == null ? "SuccessBrush" : "TextSecondaryBrush");
            run.IsEnabled = reason == null;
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
                message.SetResourceReference(TextBlock.ForegroundProperty, settings.HasPendingSave ? "WarningBrush" : "SuccessBrush");
            }
            catch (Exception ex) { message.Text = ex.Message; message.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); }
        };
        remove.Click += (_, _) => { if (saved.SelectedItem is SavedPreset preset) { settings.Current.Presets.Remove(preset); settings.SaveSettings(settings.Current); settings.Flush(); Refresh(); } };
        run.Click += (_, _) => { if (saved.SelectedItem is SavedPreset preset && PresetService.Incompatibility(preset, sources) == null) { Close(); RunRequested?.Invoke(preset); } };
    }
}
