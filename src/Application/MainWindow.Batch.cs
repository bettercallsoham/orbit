using System.IO;
using System.Threading;
using System.Windows;
using Orbit.Models;
using Orbit.Services;
using Orbit.Views;

namespace Orbit;

public partial class MainWindow
{
    private readonly HashSet<CancellationTokenSource> _batchCancellations = new();

    private async Task ProcessSelectionAsync(IReadOnlyList<string> selection, WheelItem option, ToolParameters? prepared = null)
    {
        if (_exitRequested || selection.Count == 0) return;
        var files = FileSelection.Normalize(selection);
        if (prepared?.Sequence is { } sequence && _engine.FFmpegPath is { } ffmpeg)
        {
            try
            {
                var estimates = new List<SequenceEstimate>();
                foreach (string file in files) estimates.Add(ImageSequenceService.Estimate(await MediaToolkit.ProbeAsync(ffmpeg, file, localOnly: true), sequence));
                if (estimates.Any(estimate => estimate.NeedsWarning) && OrbitPrompt.Show(
                    $"This preset requests {estimates.Sum(estimate => estimate.Frames):N0} frames and up to {estimates.Sum(estimate => estimate.RawBytes) / 1048576.0:N0} MB of raw pixel data before compression. Continue?",
                    "Large frame export", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            }
            catch (Exception ex) { OrbitPrompt.Show(ex.Message, "Frame export", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        }
        if (option.Id == "tool_info") { new MetadataWindow(files, _engine, _settingsService.Current).Show(); return; }
        if (option.UnavailableReason != null)
        {
            OrbitPrompt.Show(option.UnavailableReason, option.Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (files.Count == 1) { await ProcessJobAsync(files[0], option, prepared); return; }
        var parameters = new Dictionary<string, ToolParameters?>(StringComparer.OrdinalIgnoreCase);
        var shared = new Dictionary<string, ToolParameters?>();
        bool aggregate = option.Id is "act_zip" or "tool_pdf_merge" or "act_copy_path";
        try
        {
            // Finish all dialogs before starting any writers. Cancel leaves the full selection untouched.
            foreach (string file in aggregate ? files.Take(1) : files)
            {
                if (prepared != null) { parameters[file] = prepared; continue; }
                if (!File.Exists(file) && !Directory.Exists(file)) continue; // BatchService reports disappeared inputs.
                if (!OperationRegistry.Query(file, option.Mode).Any(item => item.Id == option.Id && item.UnavailableReason == null)) continue;
                string? key = option.Id == ConversionEngine.CompressToolId ? $"compress:{CompressionService.KindOf(file)}"
                    : option.Id == "tool_resize" ? "resize"
                    : option.Id == "tool_image_sequence" ? "frames"
                    : IsPdfImageExport(file, option) ? "pdf-export" : null;
                ToolParameters? input;
                if (key != null && shared.TryGetValue(key, out input)) { parameters[file] = input; continue; }
                if (!TryCollectToolParameters(file, option, out input, files)) return;
                parameters[file] = input;
                if (option.Id == "tool_pdf_merge" && input?.MergeInputs is { Count: > 0 } approved)
                {
                    // The merge dialog is also the explicit selection editor; account for exactly that approved list.
                    files = FileSelection.Normalize(approved);
                    parameters[files[0]] = input;
                }
                if (key != null) shared[key] = input;
            }
        }
        catch (Exception ex)
        {
            OrbitPrompt.Show(ex.Message, "Could not prepare selection", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_exitRequested) return;
        using var cancellation = new CancellationTokenSource();
        _batchCancellations.Add(cancellation);
        var window = new BatchWindow(files, option, cancellation.Cancel);
        window.RetryRequested += async failed => await ProcessSelectionAsync(failed, option);
        window.Show();
        try
        {
            var result = await new BatchService(_engine).RunAsync(files, option, _settingsService.Current, parameters, cancellation.Token,
                new Progress<BatchProgress>(window.Report));
            window.Finish(result);
            foreach (var job in result.Jobs.Reverse()) _history.Insert(0, job);
            EmptyHistoryNotice.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearHistoryButton.Visibility = _history.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (!window.IsClosed) window.Close();
            OrbitPrompt.Show(ex.Message, "Batch could not finish", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _batchCancellations.Remove(cancellation); }
    }

    private static bool IsPdfImageExport(string path, WheelItem item) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
        && item.Mode == WheelMode.Convert && item.Extension is "png" or "jpg" or "webp" or "tiff" or "pptx";

    private void OnPresetsClick(object sender, RoutedEventArgs e)
    {
        if (_playgroundFiles.Count == 0) return;
        var selection = _playgroundFiles;
        var window = new PresetWindow(selection, _settingsService, option => TryCollectToolParameters(selection[0], option, out var input, selection) ? input : null);
        window.RunRequested += async preset =>
        {
            var item = OperationRegistry.Query(selection[0], preset.Mode).FirstOrDefault(item => item.Id == preset.OperationId);
            if (item == null) return;
            await ProcessSelectionAsync(selection, item.ToWheelItem(), PresetService.SafeParameters(preset.Parameters));
        };
        window.Show();
    }
}
