using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

internal sealed class ImageSequenceDialog : Window
{
    public ToolParameters? Result { get; private set; }
    internal ImageSequenceDialog(string source, string? ffmpeg)
    {
        Title = "Export Frames"; Width = 470; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MaxHeight = SystemParameters.WorkArea.Height - 48;
        UtilitySurface.Apply(this);
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(UtilitySurface.Title("Export video frames"));
        var message = UtilitySurface.Description("Reading video details…"); message.Margin = new Thickness(0, 10, 0, 10); panel.Children.Add(message);
        TextBox Field(string label, string value)
        {
            var caption = UtilitySurface.Label(label); caption.Margin = new Thickness(0, 8, 0, 4); panel.Children.Add(caption);
            var box = new TextBox { Text = value }; panel.Children.Add(box); System.Windows.Automation.AutomationProperties.SetName(box, label); return box;
        }
        var start = Field("Start (seconds)", "0"); var end = Field("End (blank = end of video)", "");
        var fps = Field("Frames per second", "1"); var max = Field("Frame limit (1–10,000)", "300"); var size = Field("Longest edge (16–8192 pixels)", "1920");
        var format = new ComboBox { Margin = new Thickness(0, 12, 0, 8) }; format.Items.Add("PNG (RGBA)"); format.SelectedIndex = 0; panel.Children.Add(format);
        var confirmLarge = new CheckBox { Content = "I have enough space for a large export", Margin = new Thickness(0, 8, 0, 8) }; panel.Children.Add(confirmLarge);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = UtilitySurface.Secondary("Cancel"); cancel.IsCancel = true;
        var export = UtilitySurface.Primary("Export"); export.IsDefault = true; export.IsEnabled = false; export.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(cancel); buttons.Children.Add(export); panel.Children.Add(buttons);
        MediaInfo? info = null;
        var cancellation = new System.Threading.CancellationTokenSource(); bool finished = false, closed = false;
        Closed += (_, _) => { closed = true; if (!finished) cancellation.Cancel(); else cancellation.Dispose(); };
        ImageSequenceOptions Options() => new()
        {
            StartSeconds = double.Parse(start.Text, CultureInfo.CurrentCulture), EndSeconds = string.IsNullOrWhiteSpace(end.Text) ? null : double.Parse(end.Text, CultureInfo.CurrentCulture),
            FramesPerSecond = double.Parse(fps.Text, CultureInfo.CurrentCulture), MaxFrames = int.Parse(max.Text), MaxDimension = int.Parse(size.Text), Format = format.SelectedIndex == 1 ? "exr" : "png"
        };
        void Update()
        {
            if (info == null) return;
            try
            {
                var estimate = ImageSequenceService.Estimate(info, Options());
                message.Text = estimate.Description + $" Source: {info.Fps:0.##} fps; higher rates may repeat frames.";
                message.SetResourceReference(TextBlock.ForegroundProperty, estimate.NeedsWarning ? "WarningBrush" : "TextSecondaryBrush");
                export.IsEnabled = !estimate.NeedsWarning || confirmLarge.IsChecked == true;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
            { message.Text = ex.Message; message.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); export.IsEnabled = false; }
        }
        foreach (var field in new[] { start, end, fps, max, size }) field.TextChanged += (_, _) => Update();
        confirmLarge.Checked += (_, _) => Update(); confirmLarge.Unchecked += (_, _) => Update(); format.SelectionChanged += (_, _) => Update();
        export.Click += (_, _) => { Update(); if (!export.IsEnabled) return; Result = new ToolParameters { Sequence = Options() }; DialogResult = true; };
        Loaded += async (_, _) =>
        {
            try
            {
                if (ffmpeg == null) throw new InvalidOperationException("Install FFmpeg to export frames.");
                info = await MediaToolkit.ProbeAsync(ffmpeg, source, cancellation.Token, localOnly: true);
                if ((await MediaToolkit.GetEncodersAsync(ffmpeg).WaitAsync(cancellation.Token)).Contains("exr")) format.Items.Add("EXR (RGB 32-bit float)");
                Update();
            }
            catch (Exception ex) { message.Text = ex.Message; message.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush"); }
            finally { finished = true; if (closed) cancellation.Dispose(); }
        };
    }
}
