namespace RescueDesk.Core;

public sealed class DiagnosticService
{
public async Task RunAsync(
    string scenarioId,
    IProgress<DiagnosticResult> progress)
{
    // Перезагрузки — отдельный профильный сценарий.
    // Не запускаем диагностику свободного места, ожидаемой
    // перезагрузки и общий сбор всех предупреждений System.
    if (scenarioId == "crash")
    {
        await CheckAsync(
            "Система и память",
            SystemScript,
            progress);

        await CheckAsync(
            "События перезагрузок и аппаратных ошибок",
            CrashEventsScript,
            progress);

        await CheckAsync(
            "Файлы дампов",
            DumpScript,
            progress);

        return;
    }

    await CheckAsync(
        "Система и память",
        SystemScript,
        progress);

    await CheckAsync(
        "Свободное место",
        DiskScript,
        progress);

    await CheckAsync(
        "Признаки ожидаемой перезагрузки",
        RebootScript,
        progress);

    if (scenarioId is "network" or "report")
    {
        await CheckAsync(
            "Сетевые адаптеры и IP",
            NetworkScript,
            progress);

        await CheckAsync(
            "Прокси",
            ProxyScript,
            progress);

        await CheckAsync(
            "DNS",
            DnsScript,
            progress);

        await CheckAsync(
            "TCP-подключение",
            TcpScript,
            progress);
    }

    if (scenarioId is "slow" or "report")
    {
        await CheckAsync(
            "Процессы и загрузка CPU",
            PerformanceScript,
            progress);

        await CheckAsync(
            "Автозагрузка",
            StartupScript,
            progress);
    }

    if (scenarioId is "update" or "report")
    {
        await CheckAsync(
            "Службы Windows Update",
            UpdateServicesScript,
            progress);

        await CheckAsync(
            "События Windows Update",
            EventScript(
                "Microsoft-Windows-WindowsUpdateClient/Operational",
                50,
                "1,2,3,4"),
            progress);
    }

    if (scenarioId is "app" or "report")
    {
        await CheckAsync(
            "Ошибки приложений",
            EventScript("Application", 60, "1,2,3"),
            progress);
    }

    if (scenarioId is "slow" or "update" or "report")
    {
        await CheckAsync(
            "Ошибки служб и системные события",
            EventScript("System", 60, "1,2,3"),
            progress);
    }

    if (scenarioId == "report")
    {
        await CheckAsync(
            "События перезагрузок и аппаратных ошибок",
            CrashEventsScript,
            progress);

        await CheckAsync(
            "Файлы дампов",
            DumpScript,
            progress);
    }
}

private static async Task CheckAsync(
    string name,
    string script,
    IProgress<DiagnosticResult> progress)
{
    try
    {
        NativeResult result =
            await NativeRunner.RunPowerShellAsync(script);

        bool hasOutput =
            !string.IsNullOrWhiteSpace(result.Output);

        string status;
        string details;

        if (result.ExitCode != 0)
        {
            status = "Ошибка проверки";

            details =
                $"Код завершения PowerShell: {result.ExitCode}" +
                Environment.NewLine +
                $"Длительность: {result.DurationSeconds} с" +
                Environment.NewLine +
                Environment.NewLine +
                (hasOutput
                    ? result.Output
                    : "PowerShell завершился с ошибкой, но не вернул текст ошибки.");
        }
        else if (!hasOutput)
        {
            status = "Проверка не вернула данные";

            details =
                "PowerShell завершился с кодом 0, но не вернул вывод." +
                Environment.NewLine +
                Environment.NewLine +
                "Для этой проверки пустой вывод не является ожидаемым результатом. " +
                "Это может указывать на ошибку запуска или выполнения сценария." +
                Environment.NewLine +
                Environment.NewLine +
                "Отсутствие вывода нельзя считать подтверждением " +
                "отсутствия событий, дампов или неисправностей.";
        }
        else
        {
            status = "Данные собраны";
            details = result.Output;
        }

        progress.Report(new DiagnosticResult(
            DateTimeOffset.Now,
            name,
            status,
            details));
    }
    catch (Exception exception)
    {
        progress.Report(new DiagnosticResult(
            DateTimeOffset.Now,
            name,
            "Ошибка проверки",
            exception.ToString()));
    }
}


    private static string EventScript(
        string logName,
        int count,
        string levels)
    {
        // Аргументы поступают только из фиксированных вызовов внутри класса.
        return $$"""
            try {
                $items = @(Get-WinEvent -FilterHashtable @{
                    LogName = '{{logName}}'
                    StartTime = (Get-Date).AddDays(-7)
                    Level = @({{levels}})
                } -MaxEvents {{count}} -ErrorAction Stop)
            }
            catch {
                if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') {
                    'За последние 7 дней подходящие события не найдены.'
                    return
                }
                throw
            }

            $items |
                Select-Object TimeCreated, Id, ProviderName,
                    LevelDisplayName, Message |
                ConvertTo-Json -Depth 5
            """;
    }

    private const string SystemScript = """
        $os = Get-CimInstance Win32_OperatingSystem

        [pscustomobject]@{
            Computer = $env:COMPUTERNAME
            Windows = $os.Caption
            Version = $os.Version
            Build = $os.BuildNumber
            Architecture = $os.OSArchitecture
            LastBoot = $os.LastBootUpTime
            TotalRAM_GB = [math]::Round($os.TotalVisibleMemorySize / 1MB, 2)
            FreeRAM_GB = [math]::Round($os.FreePhysicalMemory / 1MB, 2)
        } | ConvertTo-Json -Depth 4
        """;

    private const string DiskScript = """
        @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' |
            ForEach-Object {
                $percent = 0
                if ($_.Size -gt 0) {
                    $percent = [math]::Round(100 * $_.FreeSpace / $_.Size, 1)
                }

                [pscustomobject]@{
                    Drive = $_.DeviceID
                    FileSystem = $_.FileSystem
                    SizeGB = [math]::Round($_.Size / 1GB, 2)
                    FreeGB = [math]::Round($_.FreeSpace / 1GB, 2)
                    FreePercent = $percent
                    LowSpaceWarning = (
                        $_.FreeSpace -lt 10GB -or $percent -lt 10
                    )
                }
            }) | ConvertTo-Json -Depth 4
        """;

    private const string RebootScript = """
        $manager = Get-ItemProperty `
            'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager'

        $pending = $manager.PSObject.Properties['PendingFileRenameOperations']

        [pscustomobject]@{
            ComponentServicing = Test-Path (
                'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\' +
                'Component Based Servicing\RebootPending'
            )
            WindowsUpdate = Test-Path (
                'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\' +
                'WindowsUpdate\Auto Update\RebootRequired'
            )
            PendingFileRename = (
                $null -ne $pending -and $null -ne $pending.Value
            )
            Note = 'Косвенные признаки, не полный перечень причин перезагрузки.'
        } | ConvertTo-Json -Depth 4
        """;

    private const string NetworkScript = """
        '=== Адаптеры ==='
        @(Get-NetAdapter |
            Select-Object Name, InterfaceDescription, Status,
                LinkSpeed, MacAddress, ifIndex) |
            ConvertTo-Json -Depth 4

        '=== IP-конфигурация ==='
        @(Get-NetIPConfiguration | ForEach-Object {
            [pscustomobject]@{
                Interface = $_.InterfaceAlias
                IPv4 = @($_.IPv4Address | ForEach-Object { $_.IPAddress })
                IPv6 = @($_.IPv6Address | ForEach-Object { $_.IPAddress })
                Gateway = @(
                    $_.IPv4DefaultGateway |
                        ForEach-Object { $_.NextHop }
                )
                DNS = @(
                    $_.DNSServer |
                        ForEach-Object { $_.ServerAddresses }
                )
            }
        }) | ConvertTo-Json -Depth 5
        """;

    private const string ProxyScript = """
        '=== Пользовательский прокси ==='
        Get-ItemProperty (
            'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
        ) |
            Select-Object ProxyEnable, ProxyServer,
                ProxyOverride, AutoConfigURL, AutoDetect |
            ConvertTo-Json -Depth 4

        '=== WinHTTP ==='
        & "$env:WINDIR\System32\netsh.exe" winhttp show proxy
        if ($LASTEXITCODE -ne 0) {
            throw "netsh завершился с кодом $LASTEXITCODE"
        }
        """;

    private const string DnsScript = """
        @(Resolve-DnsName 'www.microsoft.com' -DnsOnly |
            Select-Object Name, Type, IPAddress, NameHost) |
            ConvertTo-Json -Depth 4
        """;

    private const string TcpScript = """
        $test = Test-NetConnection 'www.microsoft.com' `
            -Port 443 -WarningAction SilentlyContinue

        [pscustomobject]@{
            HostName = $test.ComputerName
            RemoteAddress = [string]$test.RemoteAddress
            Port = $test.RemotePort
            Interface = $test.InterfaceAlias
            Connected = $test.TcpTestSucceeded
            Note = (
                'Проверяется один внешний узел без HTTP-прокси. ' +
                'Неудача не доказывает отсутствие интернета.'
            )
        } | ConvertTo-Json -Depth 4
        """;

    private const string PerformanceScript = """
        '=== Процессы по использованию памяти ==='
        @(Get-Process |
            Sort-Object WorkingSet64 -Descending |
            Select-Object -First 15 ProcessName, Id, @{
                Name = 'WorkingSetMB'
                Expression = { [math]::Round($_.WorkingSet64 / 1MB, 1) }
            }) | ConvertTo-Json -Depth 4

        '=== CPU: короткий снимок ==='
        @(Get-CimInstance Win32_Processor |
            Select-Object Name, LoadPercentage) |
            ConvertTo-Json -Depth 4

        'Короткий снимок CPU не показывает длительную нагрузку.'
        """;

    private const string StartupScript = """
        @(Get-CimInstance Win32_StartupCommand |
            Select-Object Name, Command, Location, User) |
            ConvertTo-Json -Depth 4
        """;

    private const string UpdateServicesScript = """
        @(Get-CimInstance Win32_Service -Filter (
            "Name='wuauserv' OR Name='BITS' OR " +
            "Name='CryptSvc' OR Name='TrustedInstaller'"
        ) |
            Select-Object Name, DisplayName, State,
                StartMode, ExitCode) |
            ConvertTo-Json -Depth 4

        'Остановленная служба не всегда означает ошибку.'
        'Поиск доступных обновлений не запускается.'
        """;

private const string CrashEventsScript = """
    $startTime = (Get-Date).AddDays(-30)

    $query = @"
    <QueryList>
      <Query Id="0" Path="System">
        <Select Path="System">
          *[System[
            TimeCreated[timediff(@SystemTime) &lt;= 2592000000]
            and (
              (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)
              or (Provider[@Name='EventLog'] and EventID=6008)
              or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)
              or (Provider[@Name='User32'] and EventID=1074)
              or (Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=29)
              or Provider[@Name='Microsoft-Windows-WHEA-Logger']
            )
          ]]
        </Select>
      </Query>
    </QueryList>
    "@

    try {
        $events = @(
            Get-WinEvent -FilterXml $query `
                -MaxEvents 150 -ErrorAction Stop
        )
    }
    catch {
        if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') {
            [pscustomobject]@{
                PeriodStart = $startTime.ToString('o')
                Events = @()
                Note = (
                    'Профильные события за последние 30 дней не найдены. ' +
                    'Это не исключает наличие неисправности.'
                )
            } | ConvertTo-Json -Depth 8

            return
        }

        throw
    }

    $items = @(
        foreach ($event in $events) {
            $eventData = [ordered]@{}
            $xml = [xml]$event.ToXml()

            $nodes = $xml.SelectNodes(
                "/*[local-name()='Event']" +
                "/*[local-name()='EventData']" +
                "/*[local-name()='Data']"
            )

            $index = 0

            foreach ($node in $nodes) {
                $name = $node.GetAttribute('Name')

                if ([string]::IsNullOrWhiteSpace($name)) {
                    $name = "Value$index"
                }

                if ($eventData.Contains($name)) {
                    $name = "${name}_$index"
                }

                $eventData[$name] = $node.InnerText
                $index++
            }

            [pscustomobject]@{
                TimeCreated = $event.TimeCreated.ToString('o')
                RecordId = $event.RecordId
                Id = $event.Id
                ProviderName = $event.ProviderName
                Level = $event.LevelDisplayName
                Message = $event.Message
                EventData = [pscustomobject]$eventData
            }
        }
    )

    [pscustomobject]@{
        PeriodStart = $startTime.ToString('o')
        Count = $items.Count
        Events = $items
        Notes = @(
            'Kernel-Power 41 фиксирует некорректное завершение, но не его причину.'
            'События 41 и 6008 могут описывать один и тот же случай.'
            'Время регистрации события при загрузке не обязательно совпадает со временем сбоя.'
            'Отсутствие BugCheck или WHEA не исключает аппаратную или драйверную проблему.'
        )
    } | ConvertTo-Json -Depth 10
    """;


    private const string DumpScript = """
        $files = @()
        $notes = @()

        foreach ($directory in @(
            "$env:WINDIR\Minidump",
            "$env:WINDIR\LiveKernelReports"
        )) {
            try {
                if (Test-Path -LiteralPath $directory) {
                    $files += Get-ChildItem -LiteralPath $directory `
                        -Filter '*.dmp' -File -Recurse -ErrorAction Stop
                }
            }
            catch {
                $notes += "$directory : $($_.Exception.Message)"
            }
        }

        try {
            $memory = "$env:WINDIR\MEMORY.DMP"
            if (Test-Path -LiteralPath $memory) {
                $files += Get-Item -LiteralPath $memory
            }
        }
        catch {
            $notes += $_.Exception.Message
        }

        [pscustomobject]@{
            Files = @(
                $files |
                    Sort-Object LastWriteTime -Descending |
                    Select-Object -First 100 FullName, Length, LastWriteTime
            )
            Notes = @($notes)
            Explanation = (
                'Содержимое дампов не читается и не копируется. ' +
                'Некоторые каталоги могут быть недоступны без повышения прав. ' +
                'LiveKernelReports может содержать дампы без синего экрана.'
            )
        } | ConvertTo-Json -Depth 6
        """;
}
