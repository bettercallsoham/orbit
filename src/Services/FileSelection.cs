using System.IO;

namespace Orbit.Services;

public static class FileSelection
{
    /// <summary>Ordered, absolute, unique paths. Missing paths remain so batch results can account for them.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (seen.Add(full)) result.Add(full);
        }
        return result.AsReadOnly();
    }
}
