using Orbit.Models;

namespace Orbit.Services;

/// <summary>Compatibility descriptors over existing options; stable IDs and existing capability rules are retained.</summary>
public sealed record OperationDescriptor(string Id, WheelMode Mode, string Title, string Extension, string Description, string IconGlyph)
{
    public WheelItem ToWheelItem() => new() { Id = Id, Mode = Mode, Title = Title, Extension = Extension, Description = Description, IconGlyph = IconGlyph };
}

public static class OperationRegistry
{
    public static IReadOnlyList<OperationDescriptor> Query(string source, WheelMode mode) =>
        FormatRegistry.GetWheelItems(source, mode).Select(item =>
            new OperationDescriptor(item.Id, item.Mode, item.Title, item.Extension, item.Description, item.IconGlyph)).ToArray();
}
