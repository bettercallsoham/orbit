using System.IO;
using System.Text.Json;
using System.Threading;
using Orbit.Models;
using Orbit.Services;

namespace Orbit;

public static class CommandLine
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private sealed class Request
    {
        internal List<string> Inputs = new();
        internal string? Choice, Preset, OptionsFile, Output;
        internal bool Json, Overwrite, Batch;
    }

    public static async Task<int> ConvertAsync(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try { return await RunAsync(args, new SettingsService().Current, Console.Out, Console.Error, cancellation.Token); }
        finally { Console.CancelKeyPress -= handler; }
    }

    internal static async Task<int> RunAsync(string[] args, AppSettings configuration, TextWriter output, TextWriter error, CancellationToken token = default)
    {
        try
        {
            if (args.Length > 0 && args[0] == "--presets")
            {
                if (args.Skip(1).Any(arg => arg != "--json")) throw new ArgumentException("Use --presets [--json].");
                if (args.Contains("--json")) await output.WriteLineAsync(JsonSerializer.Serialize(configuration.Presets.Select(preset => new { preset.Name, preset.OperationId, Mode = preset.Mode.ToString(), preset.Version }), Json));
                else foreach (var entry in configuration.Presets) await output.WriteLineAsync($"{entry.Name}: {entry.OperationId}");
                return 0;
            }
            var request = Parse(args);
            var files = FileSelection.Normalize(request.Inputs);
            // Overrides must not mutate live settings or their pending save.
            var settings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(configuration))!;
            if (request.Output != null) { settings.SaveInSameDirectory = false; settings.CustomOutputDirectory = request.Output; }
            if (request.Overwrite) settings.OverwriteExisting = true;
            var choices = files.SelectMany(file => OperationRegistry.Query(file, WheelMode.Convert)
                .Concat(OperationRegistry.Query(file, WheelMode.Tools))
                .Concat(request.Batch ? OperationRegistry.Query(file, WheelMode.Actions).Where(item => item.Id is "act_zip" or "act_copy_file" or "act_copy_path" or "act_base64" or "act_sha256") : Array.Empty<OperationDescriptor>()))
                .DistinctBy(item => (item.Id, item.Mode)).ToList();
            SavedPreset? preset = null;
            if (request.Preset != null)
            {
                preset = settings.Presets.FirstOrDefault(preset => preset.Name.Equals(request.Preset, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException("No preset has that name. Use --presets to list saved names.");
                if (PresetService.Incompatibility(preset, files) is { } reason) throw new ArgumentException(reason);
            }
            if (request.Choice == null && preset == null)
            {
                if (request.Batch) throw new ArgumentException("A batch requires --to, --operation or --preset.");
                if (request.Json) await output.WriteLineAsync(JsonSerializer.Serialize(choices, Json));
                else foreach (var choice in choices) await output.WriteLineAsync($"{(choice.Mode == WheelMode.Convert ? choice.Extension : choice.Id),-22} {choice.Title}: {choice.UnavailableReason ?? choice.Description}");
                return 0;
            }
            string requested = request.Choice ?? preset!.OperationId;
            string normalized = FormatRegistry.NormalizeExtension(requested);
            var descriptor = choices.FirstOrDefault(item => item.Id.Equals(requested, StringComparison.OrdinalIgnoreCase)
                || item.Mode == WheelMode.Convert && item.Extension.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (descriptor == null && preset != null)
                descriptor = new OperationDescriptor(preset.OperationId, preset.Mode, preset.Name, preset.Mode == WheelMode.Convert ? preset.OperationId : "", "Saved options", "");
            if (descriptor == null && request.Batch && files.All(file => FormatRegistry.NormalizeExtension(Path.GetExtension(file)) == normalized)
                && FormatRegistry.DetectCategory("file." + normalized) != FileCategory.Other)
                descriptor = new OperationDescriptor(normalized, WheelMode.Convert, normalized.ToUpperInvariant(), normalized, "Already in the requested format", "");
            if (descriptor == null) throw new ArgumentException("The operation is not offered for these inputs.");
            if (preset != null && (descriptor.Id != preset.OperationId || descriptor.Mode != preset.Mode))
                throw new ArgumentException("The requested operation and preset do not match.");
            ToolParameters? parameters = preset == null ? null : PresetService.SafeParameters(preset.Parameters);
            if (request.OptionsFile != null)
            {
                if (preset != null) throw new ArgumentException("Choose --preset or --options, not both.");
                parameters = ReadOptions(request.OptionsFile);
            }
            if (descriptor.Id == "tool_resize" && parameters?.Resize == null) throw new ArgumentException("Resize requires a preset or --options with Resize dimensions.");
            if (descriptor.Id == "tool_image_sequence" && parameters?.Sequence == null) throw new ArgumentException("Frame export requires a preset or --options with Sequence settings.");
            var option = descriptor.ToWheelItem();
            if (!request.Batch && option.UnavailableReason != null) throw new ArgumentException(option.UnavailableReason);
            if (descriptor.Id == "tool_image_sequence" && parameters?.Sequence is { } sequence && ConversionEngine.FindFFmpeg() is { } ffmpeg)
            {
                foreach (string file in files.Where(File.Exists))
                    try
                    {
                        var estimate = ImageSequenceService.Estimate(await MediaToolkit.ProbeAsync(ffmpeg, file, token, localOnly: true), sequence);
                        if (estimate.NeedsWarning) await error.WriteLineAsync($"Large frame export: {file}: {estimate.Description}");
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { /* The engine reports a per-input failure. */ }
            }
            BatchResult result;
            if (request.Batch)
            {
                var inputs = files.ToDictionary(file => file, _ => parameters, StringComparer.OrdinalIgnoreCase);
                result = await new BatchService(new ConversionEngine()).RunAsync(files, option, settings, inputs, token);
            }
            else result = new(new[] { await new ConversionEngine().ExecuteAsync(files[0], option, settings, parameters, cancellationToken: token) });
            if (request.Json)
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    version = 1,
                    summary = new { result.Succeeded, result.Failed, result.Skipped, result.Canceled },
                    results = result.Jobs.Select(job => new { job.SourcePath, State = job.State.ToString(), job.IsSuccess, job.OutputPaths,
                        job.ErrorMessage, job.DiagnosticCode, job.ResultSummary, job.Metadata, job.ResultText })
                }, Json));
            }
            else if (!request.Batch)
            {
                var job = result.Jobs[0];
                if (job.IsSuccess) await output.WriteLineAsync($"{job.TargetPath} ({job.DurationText}){(job.ResultText != null ? "  " + job.ResultText : "")}");
                else await error.WriteLineAsync($"Failed after {job.DurationText}: {job.ErrorMessage}");
            }
            else
            {
                foreach (var job in result.Jobs) await output.WriteLineAsync($"{job.State}: {job.SourcePath} → {job.TargetPath} {job.ErrorMessage} {job.ResultSummary}");
                if (request.Batch) await output.WriteLineAsync(result.Summary);
            }
            if (result.Canceled > 0) return 3;
            return result.Failed > 0 || result.Jobs.Any(job => job.State == JobState.Skipped && !OperationRegistry.IsAlreadyTarget(job.SourcePath, option)) ? 1 : 0;
        }
        catch (OperationCanceledException) { await error.WriteLineAsync("Canceled."); return 3; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { await error.WriteLineAsync(ex.Message); return 2; }
    }

    private static Request Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("--convert" or "--batch")) throw new ArgumentException("Use --convert <file> [format/tool] or --batch --input <file> --to <format> [--manifest files.json] [--preset name] [--options options.json] [--out folder] [--json].");
        var request = new Request { Batch = args[0] == "--batch" };
        int index = 1;
        if (!request.Batch)
        {
            if (args.Length <= index || args[index].StartsWith("--")) throw new ArgumentException("--convert requires one input file.");
            request.Inputs.Add(Path.GetFullPath(args[index++]));
            if (index < args.Length && !args[index].StartsWith("--")) request.Choice = args[index++];
        }
        while (index < args.Length)
        {
            string flag = args[index++];
            string Value() => index < args.Length && !args[index].StartsWith("--") ? args[index++] : throw new ArgumentException($"{flag} needs a value.");
            switch (flag)
            {
                case "--input" when request.Batch: request.Inputs.Add(Path.GetFullPath(Value())); break;
                case "--manifest" when request.Batch:
                    string manifest = Path.GetFullPath(Value());
                    if (new FileInfo(manifest).Length > 1024 * 1024) throw new ArgumentException("Manifests are limited to 1 MB.");
                    var entries = JsonSerializer.Deserialize<string[]>(File.ReadAllText(manifest)) ?? throw new ArgumentException("A manifest must be a JSON array of paths.");
                    foreach (string entry in entries)
                    {
                        if (string.IsNullOrWhiteSpace(entry)) throw new ArgumentException("Manifest entries must be nonempty paths.");
                        request.Inputs.Add(Path.GetFullPath(entry, Path.GetDirectoryName(manifest)!));
                    }
                    break;
                case "--to": case "--operation": request.Choice = Value(); break;
                case "--preset": request.Preset = Value(); break;
                case "--options": request.OptionsFile = Path.GetFullPath(Value()); break;
                case "--out": request.Output = Path.GetFullPath(Value()); break;
                case "--json": request.Json = true; break;
                case "--overwrite": request.Overwrite = true; break;
                default: throw new ArgumentException($"Unknown argument: {flag}");
            }
        }
        if (request.Inputs.Count is < 1 or > 4096) throw new ArgumentException("Provide 1–4096 explicit inputs. Folders are not expanded and wildcards are not evaluated.");
        return request;
    }

    private static ToolParameters ReadOptions(string path)
    {
        if (new FileInfo(path).Length > 128 * 1024) throw new ArgumentException("Options files are limited to 128 KB.");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("Options must be a JSON object.");
        var allowed = new HashSet<string>(new[] { "Compression", "Resize", "PdfExport", "Sequence", "Archive" }, StringComparer.OrdinalIgnoreCase);
        foreach (var property in document.RootElement.EnumerateObject())
            if (!allowed.Contains(property.Name)) throw new ArgumentException("Options support Compression, Resize, PdfExport, Sequence and Archive only.");
        bool HasPassword(JsonElement element) => element.ValueKind == JsonValueKind.Object && element.EnumerateObject().Any(property =>
            property.Name.Contains("password", StringComparison.OrdinalIgnoreCase) || HasPassword(property.Value));
        if (HasPassword(document.RootElement)) throw new ArgumentException("CLI options cannot contain passwords. Use the interactive protection workflow.");
        var parameters = JsonSerializer.Deserialize<ToolParameters>(document.RootElement.GetRawText(), Json)!;
        PresetService.ValidateOptions(parameters);
        return PresetService.SafeParameters(parameters);
    }
}
