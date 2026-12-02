using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RescueDesk.Core;

public sealed class DiagnosticExecutor
{
    private const int SchemaVersion = 1;

    public async Task<DiagnosticResponse> ExecuteAsync(
        string checkId,
        string fixedScript,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fixedScript);

        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        DateTimeOffset startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();

        if (cancellationToken.IsCancellationRequested)
        {
            return Failure(
                checkId,
                startedAt,
                stopwatch.ElapsedMilliseconds,
                DiagnosticStatus.Cancelled,
                "Cancelled",
                "Проверка отменена до запуска.");
        }

        try
        {
            string powershell = NativeRunner.GetSystemExecutable(
                @"WindowsPowerShell\v1.0\powershell.exe");

            string encodedCommand = BuildEncodedCommand(
                checkId,
                fixedScript);

            // Оставляем запас для пути исполняемого файла
            // и остальных аргументов командной строки.
            if (encodedCommand.Length > 28000)
            {
                return Failure(
                    checkId,
                    startedAt,
                    stopwatch.ElapsedMilliseconds,
                    DiagnosticStatus.Error,
                    "ScriptTooLarge",
                    "Диагностический сценарий слишком большой для " +
                    "передачи через -EncodedCommand.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = powershell,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };

            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-OutputFormat");
            startInfo.ArgumentList.Add("Text");
            startInfo.ArgumentList.Add("-EncodedCommand");
            startInfo.ArgumentList.Add(encodedCommand);

            using var process = new Process
            {
                StartInfo = startInfo
            };

            if (!process.Start())
            {
                throw new InvalidOperationException(
                    "Не удалось запустить Windows PowerShell.");
            }

            Task<string> stdoutTask =
                process.StandardOutput.ReadToEndAsync();

            Task<string> stderrTask =
                process.StandardError.ReadToEndAsync();

            using var timeoutSource =
                new CancellationTokenSource(timeout);

            using var linkedSource =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    timeoutSource.Token);

            try
            {
                await process.WaitForExitAsync(linkedSource.Token)
                    .ConfigureAwait(false);
            }
catch (OperationCanceledException)
{
    bool cancelled =
        cancellationToken.IsCancellationRequested;

    string? stopError = await StopProcessAsync(process)
        .ConfigureAwait(false);

    DiagnosticResponse interruptedResponse = Failure(
        checkId,
        startedAt,
        stopwatch.ElapsedMilliseconds,
        cancelled
            ? DiagnosticStatus.Cancelled
            : DiagnosticStatus.TimedOut,
        cancelled ? "Cancelled" : "Timeout",
        cancelled
            ? "Проверка отменена."
            : $"Проверка не завершилась за {timeout.TotalSeconds:0} секунд.");

    if (stopError is not null)
    {
        interruptedResponse = interruptedResponse with
        {
            Warnings =
            [
                "Не удалось подтвердить остановку диагностического " +
                "процесса: " + stopError
            ]
        };
    }

    // Не ожидаем завершения чтения бесконечно,
    // если процесс не удалось остановить.
    Observe(stdoutTask);
    Observe(stderrTask);

    return interruptedResponse;
}


            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(stdout))
            {
                return Failure(
                    checkId,
                    startedAt,
                    stopwatch.ElapsedMilliseconds,
                    DiagnosticStatus.Error,
                    "EmptyResponse",
                    "PowerShell не вернул ответ протокола. " +
                    $"Код завершения: {process.ExitCode}." +
                    FormatStderr(stderr));
            }

            DiagnosticResponse? responseFromPowerShell;

            try
            {
                responseFromPowerShell =
                    JsonSerializer.Deserialize<DiagnosticResponse>(
                        stdout.Trim().TrimStart('\uFEFF'),
                        JsonDefaults.Options);
            }
            catch (JsonException exception)
            {
                return Failure(
                    checkId,
                    startedAt,
                    stopwatch.ElapsedMilliseconds,
                    DiagnosticStatus.Error,
                    "InvalidResponse",
                    "PowerShell вернул некорректный JSON. " +
                    exception.Message +
                    FormatStderr(stderr));
            }

            if (responseFromPowerShell is null)
            {
                return Failure(
                    checkId,
                    startedAt,
                    stopwatch.ElapsedMilliseconds,
                    DiagnosticStatus.Error,
                    "NullResponse",
                    "PowerShell вернул пустой объект ответа.");
            }

DiagnosticResponse validatedResponse = responseFromPowerShell with
{
    StartedAt = startedAt,
    DurationMs = stopwatch.ElapsedMilliseconds,
    Warnings = responseFromPowerShell.Warnings ?? []
};

if (validatedResponse.SchemaVersion != SchemaVersion ||
    !string.Equals(
        validatedResponse.CheckId,
        checkId,
        StringComparison.Ordinal) ||
    !Enum.IsDefined(
        typeof(DiagnosticStatus),
        validatedResponse.Status))
{
    return Failure(
        checkId,
        startedAt,
        stopwatch.ElapsedMilliseconds,
        DiagnosticStatus.Error,
        "ProtocolMismatch",
        "Ответ не соответствует ожидаемой версии протокола, " +
        "идентификатору проверки или статусу.");
}

if (validatedResponse.Status == DiagnosticStatus.Success &&
    IsEmptyData(validatedResponse.Data))
{
    return Failure(
        checkId,
        startedAt,
        stopwatch.ElapsedMilliseconds,
        DiagnosticStatus.Error,
        "MissingData",
        "Проверка сообщила об успехе, но не вернула данные.");
}

if (process.ExitCode != 0 &&
    validatedResponse.Status is not DiagnosticStatus.Error
        and not DiagnosticStatus.InsufficientPrivileges)
{
    return Failure(
        checkId,
        startedAt,
        stopwatch.ElapsedMilliseconds,
        DiagnosticStatus.Error,
        "UnexpectedExitCode",
        $"PowerShell завершился с кодом {process.ExitCode}, " +
        "но ответ не содержит соответствующего статуса ошибки." +
        FormatStderr(stderr));
}

if (!string.IsNullOrWhiteSpace(stderr))
{
    validatedResponse = validatedResponse with
    {
        Status = validatedResponse.Status == DiagnosticStatus.Success
            ? DiagnosticStatus.Partial
            : validatedResponse.Status,

        Warnings =
        [
            .. validatedResponse.Warnings,
            "Дополнительные сообщения PowerShell:" +
            Environment.NewLine +
            stderr.Trim()
        ]
    };
}

return validatedResponse;

        }
        catch (Exception exception)
        {
            return Failure(
                checkId,
                startedAt,
                stopwatch.ElapsedMilliseconds,
                DiagnosticStatus.Error,
                "ExecutorError",
                exception.Message);
        }
    }

    private static bool IsEmptyData(JsonElement? data)
    {
        if (data is null)
        {
            return true;
        }

        return data.Value.ValueKind switch
        {
            JsonValueKind.Null => true,
            JsonValueKind.Undefined => true,
            JsonValueKind.String =>
                string.IsNullOrWhiteSpace(data.Value.GetString()),
            _ => false
        };
    }

    private static DiagnosticResponse Failure(
        string checkId,
        DateTimeOffset startedAt,
        long durationMs,
        DiagnosticStatus status,
        string code,
        string message)
    {
        return new DiagnosticResponse(
            SchemaVersion,
            checkId,
            status,
            startedAt,
            durationMs,
            null,
            [],
            new DiagnosticError(code, message));
    }

    private static string FormatStderr(string stderr)
    {
        return string.IsNullOrWhiteSpace(stderr)
            ? string.Empty
            : Environment.NewLine +
              "Сообщения PowerShell:" +
              Environment.NewLine +
              stderr.Trim();
    }

    private static async Task<string?> StopProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            using var stopTimeout =
                new CancellationTokenSource(TimeSpan.FromSeconds(5));

            await process.WaitForExitAsync(stopTimeout.Token)
                .ConfigureAwait(false);

            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private static void Observe(Task task)
    {
        _ = task.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }

    private static string BuildEncodedCommand(
        string checkId,
        string fixedScript)
    {
        string checkIdBase64 = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(checkId));

        string scriptBase64 = Convert.ToBase64String(
            Encoding.Unicode.GetBytes(fixedScript));

        string wrapper = """
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'

            [Console]::OutputEncoding =
                New-Object System.Text.UTF8Encoding($false)

            $OutputEncoding = [Console]::OutputEncoding

            $checkId = [Text.Encoding]::UTF8.GetString(
                [Convert]::FromBase64String('__CHECK_ID__')
            )

            $scriptText = [Text.Encoding]::Unicode.GetString(
                [Convert]::FromBase64String('__SCRIPT__')
            )

            function New-RescueData {
                param(
                    [Parameter(Mandatory = $true)]
                    [ValidateSet('Success', 'Partial', 'NoMatches')]
                    [string]$Status,

                    [AllowNull()]
                    [object]$Data = $null,

                    [string[]]$Warnings = @()
                )

                [pscustomobject]@{
                    __RescueDeskPayload = $true
                    Status = $Status
                    Data = $Data
                    Warnings = @($Warnings)
                }
            }

            $response = [ordered]@{
                SchemaVersion = 1
                CheckId = $checkId
                Status = 'Error'
                StartedAt = [DateTimeOffset]::Now.ToString('o')
                DurationMs = 0
                Data = $null
                Warnings = @()
                Error = $null
            }

            $exitCode = 0

            try {
                $scriptBlock = [ScriptBlock]::Create($scriptText)

                $items = @(& $scriptBlock)

                $isPayload = $false

                if ($items.Count -eq 1 -and $null -ne $items[0]) {
                    $marker = $items[0].PSObject.Properties[
                        '__RescueDeskPayload'
                    ]

                    $isPayload = (
                        $null -ne $marker -and $marker.Value -eq $true
                    )
                }

                if ($isPayload) {
                    $payload = $items[0]

                    $response.Status = $payload.Status
                    $response.Data = $payload.Data
                    $response.Warnings = @($payload.Warnings)
                }
                elseif ($items.Count -eq 0) {
                    throw 'Диагностический сценарий не вернул данные.'
                }
                else {
                    # Совместимость с существующими проверками:
                    # они возвращают JSON-текст или обычные строки.
                    if ($items.Count -eq 1 -and $items[0] -isnot [string]) {
                        $response.Data = $items[0]
                    }
                    else {
                        $text = (
                            $items | ForEach-Object { [string]$_ }
                        ) -join [Environment]::NewLine

                        if ([string]::IsNullOrWhiteSpace($text)) {
                            throw 'Диагностический сценарий вернул пустой текст.'
                        }

                        try {
                            $response.Data = ConvertFrom-Json `
                                -InputObject $text `
                                -ErrorAction Stop
                        }
                        catch {
                            $response.Data = $text
                        }
                    }

                    $response.Status = 'Success'
                }
            }
            catch {
                $record = $_
                $accessDenied = $false

                $exception = $record.Exception

                while ($null -ne $exception) {
                    if (
                        $exception -is [UnauthorizedAccessException] -or
                        $exception.HResult -eq -2147024891
                    ) {
                        $accessDenied = $true
                        break
                    }

                    $exception = $exception.InnerException
                }

                if (
                    $record.CategoryInfo.Category -eq
                    [System.Management.Automation.ErrorCategory]::PermissionDenied
                ) {
                    $accessDenied = $true
                }

                if ($accessDenied) {
                    $response.Status = 'InsufficientPrivileges'
                }
                else {
                    $response.Status = 'Error'
                }

                $response.Error = [ordered]@{
                    Code = $record.FullyQualifiedErrorId
                    Message = $record.Exception.Message
                }

                $exitCode = 1
            }

            try {
                $json = ConvertTo-Json `
                    -InputObject $response `
                    -Depth 24 `
                    -Compress

                [Console]::Out.Write($json)
            }
            catch {
                [Console]::Error.WriteLine($_.Exception.Message)
                exit 2
            }

            exit $exitCode
            """;

        wrapper = wrapper
            .Replace(
                "__CHECK_ID__",
                checkIdBase64,
                StringComparison.Ordinal)
            .Replace(
                "__SCRIPT__",
                scriptBase64,
                StringComparison.Ordinal);

        return Convert.ToBase64String(
            Encoding.Unicode.GetBytes(wrapper));
    }
}
