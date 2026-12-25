using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Orbit.Services;

namespace Orbit.Tests;

public static class ReleaseVerification
{
    public static void Run()
    {
        Assembly assembly = typeof(ReleaseVerification).Assembly;
        string[] resources = assembly.GetManifestResourceNames();
        foreach (string required in new[]
        {
            "Orbit.Notices.LICENSE", "Orbit.Notices.COPYRIGHT",
            "Orbit.Notices.THIRD-PARTY-NOTICES.txt", "Orbit.Notices.Anton-OFL.txt",
            "Orbit.Notifications.Feed", "Orbit.g.resources"
        })
        {
            if (!resources.Contains(required, StringComparer.Ordinal))
                throw new InvalidDataException($"Release resource missing: {required}");
        }
        if (resources.Any(name => name.Contains("references/", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("references.", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A research reference was embedded in the application.");
        if (!UpdateService.IsNewer("1.2.0", "1.1.0") ||
            UpdateService.IsNewer("1.1.0", "1.1.0") ||
            UpdateService.IsNewer("1.0.9", "1.1.0") ||
            UpdateService.IsNewer("invalid", "1.1.0"))
            throw new InvalidDataException("Update version comparison is incorrect.");
        Console.WriteLine("[release] notices and WPF resources embedded; no reference resources: OK");
    }
}
