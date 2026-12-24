using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

/// <summary>Small option forms for image resizing and PDF raster export.</summary>
internal sealed class CoreOptionsDialog : Window
{
    public ToolParameters? Result { get; private set; }
    internal CoreOptionsDialog(string source, bool resize)
    {
        Title = resize ? "Resize image" : "Export PDF pages";
        Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "WindowBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = panel;
        panel.Children.Add(new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = resize
            ? "The original stays unchanged. GIF animation and transparency are preserved; JPEG remains opaque."
            : "Choose page ranges and resolution. Each page is flattened onto white. Picture slides contain images, not editable text.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16) });
        var mode = new ComboBox { ItemsSource = new[] { "Pixels", "Percentage" }, SelectedIndex = 0 };
        var width = Field("Width (0 = automatic)", "1280");
        var height = Field("Height (0 = automatic)", "0");
        var percent = Field("Percentage", "50");
        var aspect = new CheckBox { Content = "Keep aspect ratio (fit inside both dimensions)", IsChecked = true, Margin = new Thickness(0, 12, 0, 8) };
        var ranges = Field("Pages (blank = all; for example 1-3, 5)", "");
        var dpi = Field("DPI (36–600)", "192");
        if (resize)
        {
            panel.Children.Add(mode); panel.Children.Add(width.Parent as UIElement ?? width);
            panel.Children.Add(height.Parent as UIElement ?? height); panel.Children.Add(percent.Parent as UIElement ?? percent); panel.Children.Add(aspect);
            void UpdateMode() { width.IsEnabled = height.IsEnabled = aspect.IsEnabled = mode.SelectedIndex == 0; percent.IsEnabled = mode.SelectedIndex == 1; }
            mode.SelectionChanged += (_, _) => UpdateMode(); UpdateMode();
        }
        else { panel.Children.Add((UIElement)ranges.Parent); panel.Children.Add((UIElement)dpi.Parent); }
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 7, 14, 7) };
        var confirm = new Button { Content = resize ? "Resize" : "Export", IsDefault = true, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        confirm.Click += (_, _) =>
        {
            try
            {
                if (resize)
                {
                    var options = new ResizeOptions { KeepAspectRatio = aspect.IsChecked == true };
                    if (mode.SelectedIndex == 1) options.Percent = double.Parse(percent.Text, CultureInfo.CurrentCulture);
                    else { options.Width = int.Parse(width.Text); options.Height = int.Parse(height.Text); }
                    MediaEditService.ResizeDimensions(100, 100, options);
                    Result = new ToolParameters { Resize = options };
                }
                else
                {
                    int resolution = int.Parse(dpi.Text);
                    if (resolution is < 36 or > 600) throw new ArgumentException("DPI must be between 36 and 600.");
                    if (!string.IsNullOrWhiteSpace(ranges.Text)) PdfToolsService.ParsePageRanges(ranges.Text, PdfToolsService.GetPageCount(source));
                    Result = new ToolParameters { PdfExport = new PdfExportOptions { PageRanges = ranges.Text, Dpi = resolution } };
                }
                DialogResult = true;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or System.IO.IOException)
            { error.Text = ex.Message; }
        };
        buttons.Children.Add(cancel); buttons.Children.Add(confirm); panel.Children.Add(buttons);
    }

    private static TextBox Field(string label, string value)
    {
        var box = new TextBox { Text = value };
        var container = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        container.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5) });
        container.Children.Add(box);
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        return box;
    }
}
