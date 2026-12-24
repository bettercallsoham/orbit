using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Views;

internal sealed class MetadataWindow : Window
{
    internal bool HasResult { get; private set; }
    internal MetadataWindow(IReadOnlyList<string> sources, ConversionEngine engine, AppSettings settings)
    {
        Title = "File Info (read only)"; Width = 690; Height = 520; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var text = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = "Reading file properties…", Margin = new Thickness(20), VerticalContentAlignment = VerticalAlignment.Top };
        Content = text; var cancellation = new CancellationTokenSource(); bool closed = false, finished = false;
        Closed += (_, _) => { closed = true; if (!finished) cancellation.Cancel(); else cancellation.Dispose(); };
        Loaded += async (_, _) =>
        {
            try
            {
                var result = await new BatchService(engine).RunAsync(sources, new WheelItem { Id = "tool_info", Title = "File Info", Mode = WheelMode.Tools }, settings, cancellationToken: cancellation.Token);
                if (!closed) text.Text = string.Join("\n\n", result.Jobs.Select(job => job.SourcePath + "\n" +
                    (job.Metadata == null ? job.ErrorMessage : string.Join("\n", job.Metadata.Select(field => $"{field.Key}: {field.Value}")))));
            }
            catch (Exception ex) { if (!closed) text.Text = ex.Message; }
            finally { finished = true; HasResult = true; if (closed) cancellation.Dispose(); }
        };
    }
}
