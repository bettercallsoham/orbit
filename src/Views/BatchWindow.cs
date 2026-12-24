using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

internal sealed class BatchWindow : Window
{
    private readonly ObservableCollection<ConversionJob> _rows;
    private readonly TextBlock _summary = UtilitySurface.Description("");
    private readonly ProgressBar _progress = new() { Height = 5, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 12, 0, 16) };
    private readonly Button _cancel = UtilitySurface.Secondary("Cancel batch");
    private readonly Button _retry = UtilitySurface.Secondary("Retry failed");
    private readonly ListView _list;
    private bool _finished;
    internal bool IsClosed { get; private set; }
    internal event Action<IReadOnlyList<string>>? RetryRequested;

    internal BatchWindow(IReadOnlyList<string> files, WheelItem operation, Action cancel)
    {
        Title = $"{operation.Title} · {files.Count} selected";
        Width = 850; Height = 500; MinWidth = 600; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UtilitySurface.Apply(this);
        _retry.IsEnabled = false; _retry.Margin = new Thickness(8, 0, 0, 0);
        _rows = new(files.Select(path => new ConversionJob { SourcePath = path, Option = operation, State = JobState.Queued }));
        var root = new DockPanel { Margin = new Thickness(24) }; Content = root;
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        top.Children.Add(UtilitySurface.Title(operation.Title));
        _summary.Text = $"0 of {files.Count} finished"; _summary.Margin = new Thickness(0, 5, 0, 0); top.Children.Add(_summary); top.Children.Add(_progress);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        _cancel.Click += (_, _) => { cancel(); _cancel.IsEnabled = false; _summary.Text = "Canceling; waiting for safe cleanup…"; };
        _retry.Click += (_, _) => RetryRequested?.Invoke(_rows.Where(job => job.State == JobState.Failed).Select(job => job.SourcePath).ToArray());
        var reveal = UtilitySurface.Primary("Show output"); reveal.Margin = new Thickness(8, 0, 0, 0); reveal.ToolTip = "Reveal the selected result, or the first output";
        buttons.Children.Add(_cancel); buttons.Children.Add(_retry); buttons.Children.Add(reveal);
        var columns = new GridView();
        foreach (var (name, binding, width) in new[] { ("Input", "SourceFileName", 190d), ("State", "State", 85d), ("Output", "TargetFileName", 190d), ("Details", "ErrorDetails", 290d) })
        {
            var column = new GridViewColumn { Header = name, Width = width };
            if (name == "State") column.CellTemplate = (DataTemplate)FindResource("UtilityJobState");
            else column.DisplayMemberBinding = new Binding(binding);
            columns.Columns.Add(column);
        }
        _list = new ListView { ItemsSource = _rows, View = columns };
        _list.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        _list.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _list.BorderThickness = new Thickness(0);
        var rowStyle = new Style(typeof(ListViewItem), (Style)FindResource("UtilityGridRow"));
        rowStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("SourcePath")));
        _list.ItemContainerStyle = rowStyle;
        var headerStyle = new Style(typeof(GridViewColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SurfaceRaisedBrush")));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextSecondaryBrush")));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("BorderBrush")));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
        _list.Resources[typeof(GridViewColumnHeader)] = headerStyle;
        var listCard = UtilitySurface.Card(_list); listCard.Padding = new Thickness(4);
        root.Children.Add(listCard);
        reveal.Click += (_, _) =>
        {
            var selected = _list.SelectedItem as ConversionJob;
            string? path = selected?.OutputPaths.FirstOrDefault();
            if (string.IsNullOrEmpty(path)) path = _rows.SelectMany(job => job.OutputPaths).FirstOrDefault();
            if (path != null && File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path }, UseShellExecute = true });
            else if (path != null && Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        };
        Closed += (_, _) => { IsClosed = true; if (!_finished) cancel(); };
    }

    internal void Report(BatchProgress progress)
    {
        if (IsClosed || _finished) return;
        _rows[progress.Index] = progress.Job;
        _summary.Text = $"{progress.Completed} of {progress.Total} finished";
        _progress.Value = progress.Fraction;
    }

    internal void Finish(BatchResult result)
    {
        _finished = true;
        if (IsClosed) return;
        for (int i = 0; i < result.Jobs.Count; i++) _rows[i] = result.Jobs[i];
        _summary.Text = result.Summary; _progress.Value = 1; _cancel.IsEnabled = false; _retry.IsEnabled = result.Failed > 0;
    }
}
