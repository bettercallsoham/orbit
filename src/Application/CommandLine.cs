using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Orbit.Models;
using Orbit.Services;

namespace Orbit
{
    /// <summary>
    /// <c>Orbit.exe --convert &lt;file&gt; &lt;format or option&gt; [--out &lt;folder&gt;]</c>: runs one Convert or Tools
    /// wheel option without the UI, for scripts and for reproducing problems. Without a format it lists the choices.
    /// </summary>
    public static class CommandLine
    {
        public static async Task<int> ConvertAsync(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Orbit: --convert <file> [format or tool id] [--out <folder>]");
                return 2;
            }

            string file = Path.GetFullPath(args[1]);
            string? choice = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null;
            int outIndex = Array.IndexOf(args, "--out");
            string? outDir = outIndex > 0 && outIndex + 1 < args.Length ? Path.GetFullPath(args[outIndex + 1]) : null;

            var items = OperationRegistry.Query(file, WheelMode.Convert)
                .Concat(OperationRegistry.Query(file, WheelMode.Tools)).Select(operation => operation.ToWheelItem())
                .ToList();
            if (choice == null)
            {
                foreach (var i in items) Console.WriteLine($"  {(i.Mode == WheelMode.Convert ? i.Extension : i.Id),-22} {i.Title}: {i.Description}");
                return 0;
            }

            string normalizedChoice = FormatRegistry.NormalizeExtension(choice);
            var item = items.FirstOrDefault(i => i.Mode == WheelMode.Convert && string.Equals(i.Extension, normalizedChoice, StringComparison.OrdinalIgnoreCase))
                       ?? items.FirstOrDefault(i => string.Equals(i.Id, choice, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                Console.Error.WriteLine($"'{choice}' isn't offered for {Path.GetFileName(file)}. Run without a format to see the choices.");
                return 2;
            }
            if (item.UnavailableReason != null) { Console.Error.WriteLine(item.UnavailableReason); return 2; }

            var settings = new SettingsService().Current;
            if (outDir != null)
            {
                settings.SaveInSameDirectory = false;
                settings.CustomOutputDirectory = outDir;
            }

            var started = DateTime.Now;
            var job = await new ConversionEngine().ExecuteAsync(file, item, settings);
            if (!job.IsSuccess)
            {
                Console.Error.WriteLine($"Failed after {(DateTime.Now - started).TotalSeconds:0.0}s: {job.ErrorMessage}");
                return 1;
            }
            Console.WriteLine($"{job.TargetPath} ({(DateTime.Now - started).TotalSeconds:0.0}s){(job.ResultText != null ? "  " + job.ResultText : "")}");
            return 0;
        }
    }
}
