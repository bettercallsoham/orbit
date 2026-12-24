using Orbit.Models;

namespace Orbit.Services;

/// <summary>Compatibility descriptors over existing options; stable IDs and existing capability rules are retained.</summary>
public sealed record OperationDescriptor(string Id, WheelMode Mode, string Title, string Extension, string Description, string IconGlyph,
    bool IsAggregate = false, string? UnavailableReason = null)
{
    public WheelItem ToWheelItem() => new() { Id = Id, Mode = Mode, Title = Title, Extension = Extension,
        Description = UnavailableReason ?? Description, IconGlyph = IconGlyph, UnavailableReason = UnavailableReason };
}

public static class OperationRegistry
{
    public static IReadOnlyList<OperationDescriptor> Query(string source, WheelMode mode) => Query(new[] { source }, mode);

    public static IReadOnlyList<OperationDescriptor> Query(IReadOnlyList<string> sources, WheelMode mode)
    {
        if (sources.Count == 0) return Array.Empty<OperationDescriptor>();
        var menus = sources.Select(source => FormatRegistry.GetWheelItems(source, mode)).ToArray();
        var folders = sources.Select(System.IO.Directory.Exists).ToArray();
        return menus.SelectMany(menu => menu).DistinctBy(item => item.Id)
            .Where(item => sources.Select((source, index) => menus[index].Any(other => other.Id == item.Id)
                || sources.Count > 1 && IsAlreadyTarget(source, item, folders[index])).All(supported => supported))
            .Where(item => sources.Count == 1 || item.Id is not ("act_wallpaper" or "act_terminal" or "act_reveal" or "act_copy_image" or "act_copy_text" or "gdoc_open"))
            .Select(item => new OperationDescriptor(item.Id, item.Mode, item.Title, item.Extension, item.Description, item.IconGlyph,
                sources.Count > 1 && item.Id is "act_zip" or "tool_pdf_merge" or "act_copy_path",
                sources.Where((source, index) => !IsAlreadyTarget(source, item, folders[index])).Select(source => CapabilityService.UnavailableReason(source, item)).FirstOrDefault(reason => reason != null)))
            .ToArray();
    }

    internal static bool IsAlreadyTarget(string source, WheelItem item) => IsAlreadyTarget(source, item, System.IO.Directory.Exists(source));
    private static bool IsAlreadyTarget(string source, WheelItem item, bool folder) => item.Mode == WheelMode.Convert
        && !string.IsNullOrEmpty(item.Extension) && !folder
        && FormatRegistry.NormalizeExtension(System.IO.Path.GetExtension(source)) == FormatRegistry.NormalizeExtension(item.Extension);
}
