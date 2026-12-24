using System.Diagnostics;
using System.Threading;

namespace Orbit.Services;

/// <summary>Flows cancellation to existing nested services without sharing mutable engine fields between jobs.</summary>
internal sealed class JobExecution : IDisposable
{
    private static readonly AsyncLocal<CancellationToken> Current = new();
    private readonly CancellationToken _previous = Current.Value;
    internal static CancellationToken Token => Current.Value;
    internal JobExecution(CancellationToken token) => Current.Value = token;
    public void Dispose() => Current.Value = _previous;

    internal static CancellationTokenRegistration Watch(Process process, CancellationToken token = default)
    {
        return (token.CanBeCanceled ? token : Token).Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
    }
}
