using System;
using System.Runtime.InteropServices;
#if ORBIT_STORE
using Windows.ApplicationModel;
#endif

namespace Orbit.Services;

public enum DistributionChannel { GitHub, MicrosoftStore, OtherPackage }

/// <summary>Uses Windows package identity, not file paths or build flags, to select the update authority.</summary>
public static class DistributionService
{
    private const int AppmodelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, System.Text.StringBuilder? fullName);

    public static DistributionChannel Channel { get; } = Detect();

    private static DistributionChannel Detect()
    {
        int length = 0;
        int result = GetCurrentPackageFullName(ref length, null);
        if (result == AppmodelErrorNoPackage) return DistributionChannel.GitHub;
        if (result != 122 && result != 0) throw new InvalidOperationException($"Cannot identify the Windows package (error {result}).");
#if ORBIT_STORE
        return Package.Current.SignatureKind == PackageSignatureKind.Store
            ? DistributionChannel.MicrosoftStore
            : DistributionChannel.OtherPackage;
#else
        return DistributionChannel.OtherPackage;
#endif
    }
}
