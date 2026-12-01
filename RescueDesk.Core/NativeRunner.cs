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

public static async Task<NativeResult> RunPowerShellAsync(
    string fixedScript)
{
    if (string.IsNullOrWhiteSpace(fixedScript))
    {
        throw new ArgumentException(
            "Диагностический сценарий пуст.",
            nameof(fixedScript));
    }

    string powershell = GetSystemExecutable(
        @"WindowsPowerShell\v1.0\powershell.exe");

    // Передаём PowerShell законченный сценарий, а не поток команд stdin.
    // -EncodedCommand принимает Base64 от текста в UTF-16LE.
    string wrapper =
        """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'

        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        $OutputEncoding = [Console]::OutputEncoding

        try {
            & {

        """ +
        Environment.NewLine +
        fixedScript +
        Environment.NewLine +
        """
            }

            exit 0
        }
        catch {
            [Console]::Error.WriteLine($_.ToString())
            exit 1
        }
        """;

    string encodedCommand = Convert.ToBase64String(
        Encoding.Unicode.GetBytes(wrapper));

    // У Windows ограничена длина командной строки.
    // Текущие диагностические сценарии помещаются в этот предел.
    // Не допускаем непонятного отказа при дальнейшем разрастании скриптов.
    if (encodedCommand.Length > 30000)
    {
        throw new InvalidOperationException(
            "Диагностический сценарий слишком большой для " +
            "передачи через -EncodedCommand. " +
            "Для такого сценария требуется отдельный способ запуска.");
    }

    NativeResult result = await RunAsync(
        powershell,
        [
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-OutputFormat",
            "Text",
            "-EncodedCommand",
            encodedCommand
        ],
        new UTF8Encoding(false)).ConfigureAwait(false);

    return new NativeResult(
        "Windows PowerShell: фиксированный диагностический сценарий",
        result.ExitCode,
        result.DurationSeconds,
        result.Output);
}

    public static Encoding GetOemEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        return Encoding.GetEncoding(
            CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
    }
}
