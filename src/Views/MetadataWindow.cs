using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

internal sealed class MetadataWindow : Window
{
    internal bool HasResult { get; private set; }
    internal bool HasPreview { get; private set; }

    internal MetadataWindow(IReadOnlyList<string> sources, ConversionEngine engine, AppSettings settings)
    {
        Title = "File information";
        Width = 690; Height = 520; MinWidth = 520; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UtilitySurface.Apply(this);

        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        header.Children.Add(UtilitySurface.Title("File information"));
        var subtitle = UtilitySurface.Description(sources.Count == 1 ? "Properties of the selected file · read only" : $"Properties of {sources.Count} selected items · read only");
        subtitle.Margin = new Thickness(0, 5, 0, 0);
        header.Children.Add(subtitle);
        root.Children.Add(header);

        var items = new StackPanel();
        var scroll = new ScrollViewer { Content = items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        items.Children.Add(UtilitySurface.Card(UtilitySurface.Description("Reading file properties…")));

        var footer = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = UtilitySurface.Description(""); status.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(actions, 1); footer.Children.Add(actions);
        var previewButton = UtilitySurface.Secondary("Show preview");
        previewButton.Visibility = sources.Count == 1 && PreviewService.Supports(sources[0]) ? Visibility.Visible : Visibility.Collapsed;
        previewButton.IsEnabled = false;
        var copy = UtilitySurface.Secondary("Copy details"); copy.IsEnabled = false;
        System.Windows.Automation.AutomationProperties.SetName(copy, "Copy file information to clipboard");
        var close = UtilitySurface.Primary("Close"); close.Margin = new Thickness(8, 0, 0, 0); close.IsCancel = true;
        actions.Children.Add(previewButton); copy.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(copy); actions.Children.Add(close);
        Grid.SetRow(footer, 2); root.Children.Add(footer);

        close.Click += (_, _) => Close();
        string details = "";
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(details); status.Text = "Copied to clipboard."; }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = "Clipboard is unavailable. Try again."; }
        };

        var cancellation = new CancellationTokenSource();
        bool closed = false, finished = false;
        CancellationTokenSource? previewCancellation = null;
        Border? previewCard = null;
        Image? previewImage = null;
        Closed += (_, _) =>
        {
            closed = true;
            previewCancellation?.Cancel();
            if (previewImage != null) previewImage.Source = null;
            if (!finished) cancellation.Cancel(); else cancellation.Dispose();
        };
        previewButton.Click += async (_, _) =>
        {
            if (previewCard != null)
            {
                previewCancellation?.Cancel();
                HasPreview = false;
                if (previewImage != null) previewImage.Source = null;
                items.Children.Remove(previewCard);
                previewCard = null; previewImage = null;
                previewButton.Content = "Show preview";
                return;
            }
            var request = new CancellationTokenSource();
            previewCancellation = request;
            var previewBody = new StackPanel();
            var previewCaption = UtilitySurface.Label(Path.GetExtension(sources[0]).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                ? "PREVIEW · FIRST PAGE TEXT" : "PREVIEW · FIRST FRAME");
            previewCaption.Margin = new Thickness(0, 0, 0, 12);
            previewBody.Children.Add(previewCaption);
            var image = new Image { Height = 250, Stretch = System.Windows.Media.Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center };
            var loading = UtilitySurface.Description("Preparing local preview…");
            previewBody.Children.Add(loading);
            var card = UtilitySurface.Card(previewBody); card.Margin = new Thickness(0, 0, 8, 10);
            previewCard = card; previewImage = image;
            items.Children.Insert(0, card);
            previewButton.Content = "Hide preview";
            try
            {
                var preview = await PreviewService.LoadAsync(sources[0], request.Token);
                if (closed || request.IsCancellationRequested || previewCard != card) return;
                previewBody.Children.Remove(loading);
                if (preview.Image != null)
                {
                    image.Source = preview.Image;
                    previewBody.Children.Add(image);
                }
                else
                {
                    var text = UtilitySurface.Description(preview.Text ?? "No preview available.");
                    text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                    previewBody.Children.Add(text);
                }
                HasPreview = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!closed && previewCard == card)
                {
                    loading.Text = ex.Message;
                    loading.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                }
            }
            finally
            {
                if (previewCancellation == request) previewCancellation = null;
                request.Dispose();
            }
        };
        Loaded += async (_, _) =>
        {
            try
            {
                var result = await new BatchService(engine).RunAsync(sources,
                    new WheelItem { Id = "tool_info", Title = "File Info", Mode = WheelMode.Tools },
                    settings, cancellationToken: cancellation.Token);
                if (closed) return;
                items.Children.Clear();
                details = string.Join("\n\n", result.Jobs.Select(job => job.SourcePath + "\n" +
                    (job.Metadata == null ? job.ErrorMessage : string.Join("\n", job.Metadata.Select(field => $"{field.Key}: {field.Value}")))));
                foreach (var job in result.Jobs)
                {
                    var card = BuildFileCard(job);
                    card.Margin = new Thickness(0, 0, 8, 10);
                    items.Children.Add(card);
                }
                if (result.Jobs.Count == 0) items.Children.Add(UtilitySurface.Card(UtilitySurface.Description("No files to inspect.")));
                copy.IsEnabled = details.Length > 0;
                previewButton.IsEnabled = previewButton.Visibility == Visibility.Visible && File.Exists(sources[0]);
                status.Text = result.Failed > 0 ? $"{result.Failed} could not be read" : "No files were changed";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!closed)
                {
                    items.Children.Clear();
                    var error = new TextBlock { Text = ex.Message, Style = (Style)FindResource("UtilityDangerText") };
                    items.Children.Add(UtilitySurface.Card(error));
                }
            }
            finally { finished = true; HasResult = true; if (closed) cancellation.Dispose(); }
        };
    }

    private Border BuildFileCard(ConversionJob job)
    {
        var content = new StackPanel();
        var name = UtilitySurface.Label(Path.GetFileName(job.SourcePath));
        name.FontSize = 14; name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        content.Children.Add(name);
        var path = UtilitySurface.Description(job.SourcePath);
        path.FontSize = 11; path.Margin = new Thickness(0, 3, 0, 12);
        content.Children.Add(path);
        if (job.Metadata == null)
        {
            content.Children.Add(new TextBlock { Text = job.ErrorMessage ?? "Could not read this item.", Style = (Style)FindResource("UtilityDangerText") });
        }
        else
        {
            foreach (var field in job.Metadata)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var label = UtilitySurface.Description(field.Key); label.FontSize = 12;
                var value = new TextBlock { Text = field.Value, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
                value.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                Grid.SetColumn(value, 1);
                row.Children.Add(label); row.Children.Add(value);
                content.Children.Add(row);
            }
        }
        return UtilitySurface.Card(content);
    }
}
