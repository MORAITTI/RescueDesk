using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RescueDesk.Core;

public static class NativeRunner
{
    public static string GetSystemExecutable(string name)
    {
        string windows = Environment.GetFolderPath(
            Environment.SpecialFolder.Windows);

        string directory =
            Environment.Is64BitOperatingSystem &&
            !Environment.Is64BitProcess
                ? "Sysnative"
                : "System32";

        string path = Path.Combine(windows, directory, name);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "Системный инструмент не найден.",
                path);
        }

        return path;
    }

    public static async Task<NativeResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        Encoding? outputEncoding = null)
    {
        string[] argumentArray = arguments.ToArray();

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = outputEncoding ?? Encoding.UTF8,
            StandardErrorEncoding = outputEncoding ?? Encoding.UTF8
        };

        foreach (string argument in argumentArray)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process
        {
            StartInfo = startInfo
        };

        var stopwatch = Stopwatch.StartNew();

        if (!process.Start())
        {
            throw new InvalidOperationException(
                "Не удалось запустить системный инструмент.");
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync().ConfigureAwait(false);

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);

        stopwatch.Stop();

        string output = stdout;

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            output += Environment.NewLine + stderr;
        }

        return new NativeResult(
            $"{Path.GetFileName(executable)} {string.Join(" ", argumentArray)}",
            process.ExitCode,
            Math.Round(stopwatch.Elapsed.TotalSeconds, 1),
            output.Trim());
    }

    public static Task<NativeResult> RunPowerShellAsync(string fixedScript)
    {
        string script = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
            $OutputEncoding = [Console]::OutputEncoding
            try {
            """ + Environment.NewLine +
            fixedScript +
            Environment.NewLine +
            """
            }
            catch {
                [Console]::Error.WriteLine($_.Exception.Message)
                exit 1
            }
            """;

        string encoded = Convert.ToBase64String(
            Encoding.Unicode.GetBytes(script));

        string powershell = GetSystemExecutable(
            @"WindowsPowerShell\v1.0\powershell.exe");

        return RunAsync(
            powershell,
            [
                "-NoLogo",
                "-NoProfile",
                "-NonInteractive",
                "-EncodedCommand",
                encoded
            ],
            Encoding.UTF8);
    }

    public static Encoding GetOemEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        return Encoding.GetEncoding(
            CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
    }
}
