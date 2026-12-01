using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using RescueDesk.Core;

namespace RescueDesk.Worker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 3)
        {
            return 2;
        }

        string operationId = args[0];
        string pipeName = args[1];
        string token = args[2];

        if (Catalog.FindOperation(operationId) is null)
        {
            return 3;
        }

        if (!pipeName.StartsWith("RescueDesk-", StringComparison.Ordinal) ||
            pipeName.Length > 100 ||
            pipeName.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character != '-'))
        {
            return 4;
        }

        if (token.Length != 64 || token.Any(character => !Uri.IsHexDigit(character)))
        {
            return 5;
        }

        try
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            using var connectTimeout =
                new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await pipe.ConnectAsync(connectTimeout.Token);

            WorkerResponse response;

            if (!IsAdministrator())
            {
                response = new WorkerResponse(
                    token,
                    false,
                    "Компонент не получил повышенные права.",
                    null);
            }
            else
            {
                try
                {
                    NativeResult result = await ExecuteAsync(operationId);

                    response = new WorkerResponse(
                        token,
                        true,
                        "Команда завершилась. Проверьте код завершения и вывод.",
                        result);
                }
                catch (Exception exception)
                {
                    response = new WorkerResponse(
                        token,
                        false,
                        "Ошибка выполнения. Изменения могли примениться частично. " +
                        exception.Message,
                        null);
                }
            }

            string json = JsonSerializer.Serialize(
                response,
                JsonDefaults.Options);

            using var writer = new StreamWriter(
                pipe,
                new UTF8Encoding(false),
                4096,
                leaveOpen: true);

            await writer.WriteAsync(json);
            await writer.FlushAsync();

            return response.Completed ? 0 : 1;
        }
        catch
        {
            return 6;
        }
    }

    private static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);

        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static Task<NativeResult> ExecuteAsync(string operationId)
    {
        return operationId switch
        {
            "dism-check" => RunSystemAsync(
                "dism.exe",
                "/Online", "/Cleanup-Image", "/CheckHealth", "/English"),

            "dism-scan" => RunSystemAsync(
                "dism.exe",
                "/Online", "/Cleanup-Image", "/ScanHealth", "/English"),

            "dism-restore" => RunSystemAsync(
                "dism.exe",
                "/Online", "/Cleanup-Image", "/RestoreHealth", "/English"),

            "sfc-verify" => RunSystemAsync("sfc.exe", "/verifyonly"),

            "sfc-repair" => RunSystemAsync("sfc.exe", "/scannow"),

            "dns-flush" => RunSystemAsync("ipconfig.exe", "/flushdns"),

            "winsock-reset" => RunSystemAsync(
                "netsh.exe", "winsock", "reset"),

            "update-restart" => NativeRunner.RunPowerShellAsync(
                RestartUpdateServicesScript),

            _ => throw new InvalidOperationException(
                "Операция отсутствует в разрешённом списке.")
        };
    }

    private static Task<NativeResult> RunSystemAsync(
        string executable,
        params string[] arguments)
    {
        return NativeRunner.RunAsync(
            NativeRunner.GetSystemExecutable(executable),
            arguments,
            NativeRunner.GetOemEncoding());
    }

    private const string RestartUpdateServicesScript = """
        function Write-ServiceSnapshot {
            param([string]$Title)

            $Title
            @(Get-CimInstance Win32_Service -Filter (
                "Name='BITS' OR Name='wuauserv'"
            ) |
                Select-Object Name, State, StartMode, ExitCode) |
                ConvertTo-Json -Depth 4
        }

        Write-ServiceSnapshot '=== До операции ==='

        try {
            foreach ($name in @('BITS', 'wuauserv')) {
                $service = Get-Service -Name $name

                if ($service.Status -ne 'Stopped') {
                    Stop-Service -Name $name -ErrorAction Stop

                    $service = Get-Service -Name $name
                    $service.WaitForStatus(
                        [System.ServiceProcess.ServiceControllerStatus]::Stopped,
                        [TimeSpan]::FromSeconds(30)
                    )
                }

                Start-Service -Name $name -ErrorAction Stop

                $service = Get-Service -Name $name
                $service.WaitForStatus(
                    [System.ServiceProcess.ServiceControllerStatus]::Running,
                    [TimeSpan]::FromSeconds(30)
                )
            }
        }
        finally {
            Write-ServiceSnapshot '=== После операции ==='
        }
        """;
}
