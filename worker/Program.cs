using System.Text;
using System.Windows.Forms;

namespace ContextConvert.Worker;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            ApplicationConfiguration.Initialize();
            MessageBox.Show(
                "To convert a file, right-click it in File Explorer, choose ContextConvert, then select an output format.",
                "ContextConvert",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return 0;
        }

        var isHeadlessInvocation = args.Length > 0 && args[0] == "--headless";
        if (isHeadlessInvocation)
        {
            ConfigureHeadlessStreams();
        }

        var headless = args.Length == 3 && isHeadlessInvocation && args[1] == "--job";
        var interactive = args.Length == 2 && args[0] == "--job";
        if (!headless && !interactive)
        {
            if (isHeadlessInvocation)
            {
                Console.Error.WriteLine("Usage: ContextConvert.exe --headless --job <job.json>");
            }
            else
            {
                ApplicationConfiguration.Initialize();
                MessageBox.Show("Usage: ContextConvert.exe [--headless] --job <job.json>", "ContextConvert", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            return 2;
        }

        var jobPath = args[^1];
        try
        {
            var ownsJobFile = interactive && IsOwnedTemporaryJob(jobPath);
            ConversionJob job;
            try
            {
                job = ConversionJob.Load(jobPath);
            }
            finally
            {
                if (ownsJobFile)
                {
                    TryDelete(jobPath);
                }
            }

            if (headless)
            {
                return RunHeadlessAsync(job).GetAwaiter().GetResult();
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new ConversionForm(job));
            return 0;
        }
        catch (Exception exception)
        {
            if (headless)
            {
                Console.Error.WriteLine(exception.Message);
                return 2;
            }

            ApplicationConfiguration.Initialize();
            MessageBox.Show(exception.Message, "ContextConvert", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
    }

    private static async Task<int> RunHeadlessAsync(ConversionJob job)
    {
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress<ConversionUpdate>(update =>
        {
            if (!update.IsComplete && update.Fraction is null)
            {
                Console.WriteLine($"[{update.Index + 1}/{update.Total}] Converting {update.FileName}");
            }
        });

        try
        {
            var result = await new ConversionEngine().RunAsync(job, progress, cancellation.Token);
            foreach (var output in result.Outputs)
            {
                Console.WriteLine($"Created {output}");
            }

            foreach (var failure in result.Failures)
            {
                Console.Error.WriteLine($"Failed {failure.FileName}: {failure.Message}");
            }

            if (result.WasCanceled)
            {
                Console.Error.WriteLine("Conversion cancelled. Completed files were kept.");
                return 130;
            }

            return result.Failures.Count == 0 ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Conversion cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
    }

    private static bool IsOwnedTemporaryJob(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var tempDirectory = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(fullPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), tempDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            const string prefix = "ContextConvert-";
            const string extension = ".json";
            var fileName = Path.GetFileName(fullPath);
            if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var guid = fileName[prefix.Length..^extension.Length];
            return Guid.TryParseExact(guid, "D", out _);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (PathTooLongException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void ConfigureHeadlessStreams()
    {
        try
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            });
        }
        catch (IOException)
        {
            Console.SetOut(TextWriter.Null);
        }
        catch (InvalidOperationException)
        {
            Console.SetOut(TextWriter.Null);
        }

        try
        {
            Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            });
        }
        catch (IOException)
        {
            Console.SetError(TextWriter.Null);
        }
        catch (InvalidOperationException)
        {
            Console.SetError(TextWriter.Null);
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
