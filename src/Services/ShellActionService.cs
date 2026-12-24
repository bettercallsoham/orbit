using System.Threading;

namespace Orbit.Services;

/// <summary>STA shell/clipboard boundary, separate from conversion orchestration.</summary>
internal static class ShellActionService
{
    internal static void RunOnSta(Action action)
    {
        JobExecution.Token.ThrowIfCancellationRequested();
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) { action(); return; }
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new InvalidOperationException("Couldn't complete the clipboard action: " + error.Message, error);
    }
}
