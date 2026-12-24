using System.IO;
using System.Text.Json;
using Orbit.Models;

namespace Orbit.Services;

/// <summary>Named recipes for existing operations. Only an explicit allowlist of nonsecret options is persisted.</summary>
public static class PresetService
{
    public static bool Supports(WheelItem option, string source) => option.Id is "tool_compress" or "tool_resize" or "tool_image_sequence" or "act_zip"
        || option.Mode == WheelMode.Convert && FormatRegistry.NormalizeExtension(Path.GetExtension(source)) == "pdf" && option.Extension is "png" or "jpg" or "webp" or "tiff" or "pptx";

    public static SavedPreset Create(string name, string source, WheelItem option, ToolParameters input)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80) throw new ArgumentException("Preset names must contain 1–80 characters.");
        if (!Supports(option, source)) throw new ArgumentException("This operation does not support saved presets.");
        if (!string.IsNullOrEmpty(input.Password) || input.Protection != null || !string.IsNullOrEmpty(input.Archive?.Password))
            throw new ArgumentException("Presets cannot save password-protected operations. Configure an unencrypted archive preset instead.");
        var preset = new SavedPreset
        {
            Name = name, OperationId = option.Id, Mode = option.Mode,
            Category = option.Id == "act_zip" ? null : FormatRegistry.DetectCategory(source),
            CompressionKind = option.Id == "tool_compress" ? CompressionService.KindOf(source) : null,
            SourceExtension = option.Mode == WheelMode.Convert ? "pdf" : null,
            Parameters = SafeParameters(input)
        };
        ValidateOptions(preset.Parameters);
        return preset;
    }

    public static ToolParameters SafeParameters(ToolParameters input) => new()
    {
        Compression = Copy(input.Compression), Resize = Copy(input.Resize), PdfExport = Copy(input.PdfExport), Sequence = Copy(input.Sequence),
        Archive = input.Archive == null ? null : CleanArchive(input.Archive)
    };

    private static ArchiveOptions CleanArchive(ArchiveOptions input) { var copy = input.Clone(); copy.Password = ""; return copy; }
    private static T? Copy<T>(T? input) where T : class => input == null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(input));

    public static void Save(AppSettings settings, SavedPreset preset)
    {
        if (preset.Version != 1) throw new ArgumentException("This preset version is not supported.");
        if (string.IsNullOrWhiteSpace(preset.Name) || preset.Name.Length > 80) throw new ArgumentException("Preset names must contain 1–80 characters.");
        if (!string.IsNullOrEmpty(preset.Parameters.Password) || preset.Parameters.Protection != null || !string.IsNullOrEmpty(preset.Parameters.Archive?.Password))
            throw new ArgumentException("Saved presets cannot contain passwords or protection options.");
        ValidateOptions(preset.Parameters);
        preset.Parameters = SafeParameters(preset.Parameters);
        settings.Presets.RemoveAll(old => old.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
        if (settings.Presets.Count >= 50) throw new ArgumentException("Keep at most 50 named presets. Remove one before adding another.");
        settings.Presets.Add(Copy(preset)!);
    }

    public static string? Incompatibility(SavedPreset preset, IReadOnlyList<string> sources)
    {
        if (preset.Version != 1) return "This preset version is not supported.";
        if (sources.Count == 0) return "Select files first.";
        bool supported = preset.Mode == WheelMode.Tools && preset.OperationId is "tool_compress" or "tool_resize" or "tool_image_sequence"
            || preset.Mode == WheelMode.Actions && preset.OperationId == "act_zip"
            || preset.Mode == WheelMode.Convert && preset.SourceExtension == "pdf" && preset.OperationId is "png" or "jpg" or "webp" or "tiff" or "pptx";
        if (!supported) return "This operation cannot be run as a saved preset.";
        try { ValidateOptions(preset.Parameters); }
        catch (ArgumentException ex) { return ex.Message; }
        bool missing = preset.OperationId switch
        {
            "tool_compress" => preset.Parameters.Compression == null,
            "tool_resize" => preset.Parameters.Resize == null,
            "tool_image_sequence" => preset.Parameters.Sequence == null,
            "act_zip" => preset.Parameters.Archive == null,
            _ => preset.Parameters.PdfExport == null
        };
        if (missing) return "The preset does not contain the required options.";
        foreach (string source in sources)
        {
            if (!File.Exists(source) && !Directory.Exists(source)) continue; // Report missing inputs as per-file failures, not preset errors.
            if (preset.Category is { } category && FormatRegistry.DetectCategory(source) != category) return "The preset was saved for another kind of file.";
            if (preset.SourceExtension != null && FormatRegistry.NormalizeExtension(Path.GetExtension(source)) != preset.SourceExtension) return "The preset was saved for PDF exports.";
            if (preset.CompressionKind is { } kind && CompressionService.KindOf(source) != kind) return "The preset uses compression options for another file kind.";
            var item = OperationRegistry.Query(source, preset.Mode).FirstOrDefault(item => item.Id == preset.OperationId);
            if (item == null) return "The preset operation is not offered for every selected input.";
            if (!Supports(item.ToWheelItem(), source)) return "This operation cannot be run as a saved preset.";
            if (item.UnavailableReason != null) return item.UnavailableReason;
            if (preset.Parameters.Archive is { } archive && ArchiveWriter.Find(archive.Format).SingleFile && (sources.Count > 1 || Directory.Exists(source)))
                return "This archive preset compresses a single file; select a container format for a selection or folder.";
        }
        try { ValidateOptions(preset.Parameters); }
        catch (ArgumentException ex) { return ex.Message; }
        return null;
    }

    public static void ValidateOptions(ToolParameters input)
    {
        if (input.Resize is { } resize) MediaEditService.ResizeDimensions(100, 100, resize);
        if (input.PdfExport is { } pdf && pdf.Dpi is < 36 or > 600) throw new ArgumentException("PDF DPI must be 36–600.");
        if (input.Sequence is { } sequence) ImageSequenceService.Validate(sequence);
        if (input.Archive is { } archive && !ArchiveWriter.Formats.Any(format => format.Key == archive.Format)) throw new ArgumentException("Unknown preset archive format.");
    }

    internal static List<SavedPreset> Sanitize(IEnumerable<SavedPreset>? presets) => (presets ?? Array.Empty<SavedPreset>())
        .Where(preset => preset != null && preset.Version == 1 && !string.IsNullOrWhiteSpace(preset.Name) && preset.Name.Length <= 80 && preset.Parameters != null)
        .Take(50).Select(preset => { var copy = Copy(preset)!; copy.Parameters = SafeParameters(copy.Parameters); return copy; })
        .DistinctBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase).ToList();
}
