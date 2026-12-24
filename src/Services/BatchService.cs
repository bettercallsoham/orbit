using System.IO;
using System.Threading;
using Orbit.Models;

namespace Orbit.Services;

public sealed record BatchProgress(int Index, ConversionJob Job, int Completed, int Total, double Fraction);
public sealed record BatchResult(IReadOnlyList<ConversionJob> Jobs)
{
    public int Succeeded => Jobs.Count(job => job.State == JobState.Succeeded);
    public int Failed => Jobs.Count(job => job.State == JobState.Failed);
    public int Skipped => Jobs.Count(job => job.State == JobState.Skipped);
    public int Canceled => Jobs.Count(job => job.State == JobState.Canceled);
    public string Summary => $"{Succeeded} succeeded · {Failed} failed · {Skipped} skipped · {Canceled} canceled";
    public IReadOnlyList<string> OutputPaths => Jobs.SelectMany(job => job.OutputPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

/// <summary>Selection orchestration over the existing engine/queue. Every source receives an ordered outcome.</summary>
public sealed class BatchService
{
    private readonly ConversionEngine _engine;
    public BatchService(ConversionEngine engine) => _engine = engine;

    public async Task<BatchResult> RunAsync(IEnumerable<string> sources, WheelItem option, AppSettings settings,
        IReadOnlyDictionary<string, ToolParameters?>? parameters = null, CancellationToken cancellationToken = default,
        IProgress<BatchProgress>? progress = null)
    {
        var files = FileSelection.Normalize(sources);
        if (files.Count == 0) return new(Array.Empty<ConversionJob>());
        var validation = files.Select(path => Validate(path, option)).ToArray();
        var fractions = new double[files.Count];
        var finished = new bool[files.Count];
        var sync = new object();
        void Report(int index, ConversionJob job, double fraction, bool done)
        {
            lock (sync)
            {
                fractions[index] = Math.Max(fractions[index], Math.Clamp(fraction, 0, 1));
                finished[index] |= done;
                progress?.Report(new(index, job, finished.Count(value => value), files.Count, fractions.Average()));
            }
        }
        ConversionJob ResultFor(int index, JobState state, string? reason) => new()
        {
            SourcePath = files[index], Option = option, TargetFormat = option.Title, State = state,
            ErrorMessage = reason, EndTime = DateTime.Now
        };

        bool aggregate = files.Count > 1 && option.Id is "act_zip" or "tool_pdf_merge" or "act_copy_path";
        if (aggregate)
        {
            // An aggregate never silently drops members. Let the user correct the selection before retrying.
            if (validation.Any(value => value != null))
            {
                var rejected = files.Select((_, i) => ResultFor(i, validation[i]?.State ?? JobState.Skipped,
                    validation[i]?.ErrorMessage ?? "The aggregate was not started because another selected input is unavailable.")).ToArray();
                for (int i = 0; i < rejected.Length; i++) Report(i, rejected[i], 1, true);
                return new(rejected);
            }
            ToolParameters input = parameters?.GetValueOrDefault(files[0]) ?? new();
            // Capture aggregate membership independently of caller-owned collections.
            input = CopyParameters(input);
            if (option.Id == "act_zip") input.ArchiveInputs = files.ToList();
            if (option.Id == "act_copy_path") input.SelectionInputs = files.ToList();
            if (option.Id == "tool_pdf_merge" && input.MergeInputs.Count == 0) input.MergeInputs = files.ToList();
            if (option.Id == "tool_pdf_merge" && !FileSelection.Normalize(input.MergeInputs).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(files))
                throw new ArgumentException("The merge input list must match the approved batch selection.");
            var placeholders = files.Select(path => new ConversionJob { SourcePath = path, Option = option, TargetFormat = option.Title, IsRunning = true }).ToArray();
            var job = await _engine.ExecuteAsync(files[0], option, settings, input,
                new InlineProgress<double>(fraction => { for (int i = 0; i < files.Count; i++) Report(i, placeholders[i], fraction, false); }),
                cancellationToken, state => { for (int i = 0; i < files.Count; i++) { placeholders[i].State = state; Report(i, placeholders[i], 0, false); } });
            var outcomes = files.Select(path => new ConversionJob
            {
                SourcePath = path, Option = job.Option, TargetFormat = job.TargetFormat, State = job.State,
                IsSuccess = job.IsSuccess, TargetPath = job.TargetPath, OutputPaths = job.OutputPaths.ToList(),
                ErrorMessage = job.ErrorMessage, DiagnosticCode = job.DiagnosticCode, ResultText = job.ResultText,
                ResultSummary = job.ResultSummary, Metadata = job.Metadata,
                OutcomeKind = job.OutcomeKind, StartTime = job.StartTime, EndTime = job.EndTime
            }).ToArray();
            for (int i = 0; i < outcomes.Length; i++) Report(i, outcomes[i], 1, true);
            return new(outcomes);
        }

        // Queue all members before awaiting so shutdown/update guards see the entire pending batch.
        var tasks = files.Select(async (path, index) =>
        {
            if (validation[index] is { } invalid) { Report(index, invalid, 1, true); return invalid; }
            var placeholder = new ConversionJob { SourcePath = path, Option = option, TargetFormat = option.Title, IsRunning = true };
            var job = await _engine.ExecuteAsync(path, option, settings, parameters?.GetValueOrDefault(path),
                new InlineProgress<double>(fraction => { placeholder.Progress = fraction; Report(index, placeholder, fraction, false); }),
                cancellationToken, state => { placeholder.State = state; Report(index, placeholder, 0, false); });
            Report(index, job, 1, true);
            return job;
        }).ToArray();
        return new(await Task.WhenAll(tasks));
    }

    private static ConversionJob? Validate(string path, WheelItem option)
    {
        string? reason;
        JobState state;
        if (!File.Exists(path) && !Directory.Exists(path)) { reason = "The selected input no longer exists."; state = JobState.Failed; }
        else
        {
            try
            {
                var item = OperationRegistry.Query(path, option.Mode).FirstOrDefault(item => item.Id == option.Id);
                reason = OperationRegistry.IsAlreadyTarget(path, option) ? "Already uses the requested format."
                    : item == null ? "This operation is not supported for this input. Folders are not expanded for conversions." : item.UnavailableReason;
                state = JobState.Skipped;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { reason = "The input could not be inspected. Check access permissions."; state = JobState.Failed; }
        }
        return reason == null ? null : new ConversionJob { SourcePath = path, Option = option, TargetFormat = option.Title,
            State = state, ErrorMessage = reason, EndTime = DateTime.Now };
    }

    internal static ToolParameters CopyParameters(ToolParameters parameters)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<ToolParameters>(System.Text.Json.JsonSerializer.Serialize(parameters))!;
        if (copy.Archive != null) copy.Archive.Password = parameters.Archive!.Password;
        return copy;
    }
}

internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
