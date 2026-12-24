using System.IO;
using System.Threading;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Tests;

internal static class FoundationVerification
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("Foundation: " + message);
    }

    internal static async Task RunAsync(string root)
    {
        string dir = Path.Combine(root, "foundation");
        Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "input.txt");
        File.WriteAllText(source, "original");
        string target = Path.Combine(dir, "output.txt");
        File.WriteAllText(target, "previous");

        using (var output = new OutputService(source))
        {
            string staged = output.Stage(target, true);
            File.WriteAllText(staged, "replacement");
            Require(File.ReadAllText(target) == "previous", "writer replaced old output before commit");
            Require(await output.CommitAsync(staged, default) == target, "overwrite changed destination");
        }
        Require(File.ReadAllText(target) == "replacement", "overwrite was not published");

        using (var output = new OutputService(source))
        {
            string staged = output.Stage(target, true);
            File.WriteAllText(staged, "canceled");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try { await output.CommitAsync(staged, canceled.Token); throw new Exception("Cancellation was ignored"); }
            catch (OperationCanceledException) { }
        }
        Require(File.ReadAllText(target) == "replacement", "cancellation damaged prior output");

        string pdf = Path.Combine(dir, "old.pdf");
        File.WriteAllText(pdf, "existing PDF stand-in");
        using (var output = new OutputService(source))
        {
            string staged = output.Stage(pdf, true);
            File.WriteAllText(staged, "invalid converter result");
            try { await output.CommitAsync(staged, default); throw new Exception("Invalid PDF published"); }
            catch (InvalidDataException) { }
        }
        Require(File.ReadAllText(pdf) == "existing PDF stand-in", "invalid output damaged old file");

        using (var output = new OutputService(source))
        {
            try { output.Stage(source, true); throw new Exception("Source overwrite allowed"); }
            catch (IOException) { }
        }
        using (var output = new OutputService(source))
        {
            string staged = output.Stage(source, false);
            File.WriteAllText(staged, "safe sibling");
            Require(await output.CommitAsync(staged, default) != source, "non-overwrite source collision did not choose a sibling");
        }

        var collisions = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            using var output = new OutputService(source);
            string staged = output.Stage(Path.Combine(dir, "same.txt"), false);
            await File.WriteAllTextAsync(staged, i.ToString());
            return await output.CommitAsync(staged, default);
        }));
        Require(collisions.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 8, "concurrent name collision");

        string folder = Path.Combine(dir, "folder");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "old.txt"), "keep");
        using (var output = new OutputService(source))
        {
            string staged = output.Stage(folder, true);
            Directory.CreateDirectory(staged);
            File.WriteAllText(Path.Combine(staged, "new.txt"), "new");
            string published = await output.CommitAsync(staged, default);
            Require(published != folder && File.Exists(Path.Combine(folder, "old.txt")), "folder output merged or replaced old folder");
        }

        using (var output = new OutputService(source))
        {
            string staged = output.Stage(target, true);
            File.WriteAllText(staged, "locked overwrite");
            using var locked = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None);
            try { await output.CommitAsync(staged, default); throw new Exception("Locked output replaced"); }
            catch (IOException) { }
        }
        Require(File.ReadAllText(target) == "replacement", "locked destination damaged");

        // A later publication failure must restore an earlier overwrite in the same job.
        string blocked = Path.Combine(dir, "locked.txt");
        File.WriteAllText(blocked, "keep");
        using (var output = new OutputService(source))
        {
            string first = output.Stage(target, true);
            string second = output.Stage(blocked, true);
            File.WriteAllText(first, "must roll back");
            File.WriteAllText(second, "new");
            using var locked = new FileStream(blocked, FileMode.Open, FileAccess.Read, FileShare.None);
            try { await output.CommitAsync(first, default); throw new Exception("Partial transaction succeeded"); }
            catch (IOException) { }
        }
        Require(File.ReadAllText(target) == "replacement", "multi-output rollback did not restore old output");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = JobQueue.RunAsync(async token => { entered.SetResult(); await release.Task.WaitAsync(token); return new(); }, default, null);
        await entered.Task;
        try
        {
            using var cancellation = new CancellationTokenSource();
            var engine = new ConversionEngine();
            var option = new WheelItem { Id = "act_copy_file", Mode = WheelMode.Actions, Title = "Duplicate" };
            var canceled = engine.ExecuteAsync(source, option, new AppSettings(), cancellationToken: cancellation.Token);
            cancellation.Cancel();
            Require((await canceled).State == JobState.Canceled, "queued cancellation classified as failure");
            var settings = new AppSettings { SaveInSameDirectory = false, CustomOutputDirectory = Path.Combine(dir, "snapshot") };
            var pending = engine.ExecuteAsync(source, option, settings);
            settings.CustomOutputDirectory = Path.Combine(dir, "mutated");
            release.SetResult();
            var result = await pending;
            Require(result.IsSuccess && result.TargetPath.StartsWith(Path.Combine(dir, "snapshot")), "queued settings were not captured");
            Require(result.Parameters == null && result.OutcomeKind == JobOutcomeKind.File, "result contract incorrect");
        }
        finally { release.TrySetResult(); await holding; }

        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
        using (var execution = new JobExecution(cancellation.Token))
        {
            try
            {
                await ArchiveWriter.RunToolAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                    new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30" }, "test worker");
                throw new Exception("Running subprocess cancellation was ignored");
            }
            catch (OperationCanceledException) { }
        }

        VerifySettings(dir);
        Require(!Directory.EnumerateFileSystemEntries(dir, ".orbit-*", SearchOption.AllDirectories).Any(), "temporary outputs leaked");
        Require(JobQueue.ActiveCount == 0 && File.ReadAllText(source) == "original", "jobs leaked or source modified");
        Console.WriteLine("Foundation: output, collision, cancellation, snapshot and settings verification passed.");
    }

    private static void VerifySettings(string dir)
    {
        string path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{broken-json");
        var service = new SettingsService(path);
        Require(service.RecoveryStatus != null, "corrupt settings were silently reset");
        service.Flush();
        Require(Directory.GetFiles(Path.Combine(dir, "settings-backups")).Any(p => File.ReadAllText(p) == "{broken-json"), "corrupt settings were not preserved");
        service.Current.ImageQuality = 200;
        service.SaveSettings(service.Current);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) service.Flush();
        Require(service.HasPendingSave, "failed save discarded dirty state");
        service.Flush();
        Require(!service.HasPendingSave && service.Current.ImageQuality == 100, "save retry or validation failed");
        for (int i = 0; i < 12; i++) { service.Current.ImageQuality = i + 1; service.SaveSettings(service.Current); service.Flush(); }
        Require(Directory.GetFiles(Path.Combine(dir, "settings-backups")).Length <= 10, "settings backups unbounded");
        string future = Path.Combine(dir, "future.json");
        File.WriteAllText(future, "{\"SchemaVersion\":999}");
        var newer = new SettingsService(future);
        newer.SaveSettings(newer.Current);
        newer.Flush();
        Require(File.ReadAllText(future) == "{\"SchemaVersion\":999}", "newer settings schema was overwritten");
    }
}
