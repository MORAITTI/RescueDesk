using System.Text;
using System.Text.Json;

namespace RescueDesk.Core;

public sealed record CrashAnswer(
    string QuestionId,
    string Question,
    string Answer);

public sealed record CrashEvent(
    DateTimeOffset Time,
    long RecordId,
    int Id,
    string Provider,
    string Message,
    Dictionary<string, string> Fields);

public sealed record CrashCollection(
    JsonElement Profile,
    CrashEvent[] Events);

public sealed record CrashIncident(
    string Id,
    DateTimeOffset? NextBoot,
    string PreviousShutdown,
    string Correlation,
    CrashEvent[] RelatedEvents,
    CrashEvent[] NearbyStorageEvents,
    string[] Notes);

public static class CrashScenario
{
    public static CrashAnswer[] CreateQuestions()
    {
        return
        [
            new(
                "during-work",
                "Компьютер перезагружается во время работы?",
                "Не знаю"),
            new(
                "after-sleep",
                "Проблема возникает после сна?",
                "Не знаю"),
            new(
                "after-shutdown",
                "Проблема возникает после команды «Завершение работы»?",
                "Не знаю"),
            new(
                "blue-screen",
                "Видите ли синий экран?",
                "Не знаю"),
            new(
                "power-loss",
                "Пропадает ли питание полностью?",
                "Не знаю"),
            new(
                "power-button",
                "Приходится ли удерживать кнопку питания?",
                "Не знаю")
        ];
    }

    public static CrashCollection? GetCollection(
        IEnumerable<DiagnosticResult> results)
    {
        DiagnosticResult? result = results.LastOrDefault(item =>
            item.Response?.CheckId == "crash.context");

        if (result?.Response?.Data is not { } data ||
            data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return data.Deserialize<CrashCollection>(
                JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static CrashIncident[] BuildIncidents(
        CrashCollection? collection)
    {
        if (collection?.Events is null)
        {
            return [];
        }

        CrashEvent[] events = collection.Events
            .OrderBy(item => item.Time)
            .ThenBy(item => item.RecordId)
            .ToArray();

        CrashEvent[] bootMarkers = events
            .Where(IsBootMarker)
            .ToArray();

        CrashEvent[] symptoms = events
            .Where(IsIncidentEvent)
            .ToArray();

        var groups = new Dictionary<string, List<CrashEvent>>();
        var markers = new Dictionary<string, CrashEvent?>();

        foreach (CrashEvent symptom in symptoms)
        {
            CrashEvent? marker = bootMarkers.LastOrDefault(item =>
                item.Time <= symptom.Time &&
                item.RecordId < symptom.RecordId);

            bool nearBoot =
                marker is not null &&
                symptom.Time - marker.Time <= TimeSpan.FromMinutes(15);

            string groupId = nearBoot
                ? $"boot-{marker!.RecordId}"
                : $"event-{symptom.RecordId}";

            if (!groups.TryGetValue(groupId, out List<CrashEvent>? group))
            {
                group = [];
                groups[groupId] = group;
                markers[groupId] = nearBoot ? marker : null;
            }

            group.Add(symptom);
        }

        var incidents = new List<CrashIncident>();

        foreach ((string id, List<CrashEvent> related) in groups)
        {
            CrashEvent? marker = markers[id];

            DateTimeOffset referenceTime =
                marker?.Time ?? related.Min(item => item.Time);

            CrashEvent[] storageEvents = events
                .Where(IsStorageEvent)
                .Where(item =>
                    Math.Abs(
                        (item.Time - referenceTime).TotalMinutes) <= 10)
                .ToArray();

            var notes = new List<string>
            {
                "Причина не установлена.",
                "Число связанных записей не равно числу сбоев."
            };

            if (marker is null)
            {
                notes.Add(
                    "Подходящий маркер загрузки не найден. " +
                    "Запись не объединена с другими по одной лишь близости времени.");
            }
            else
            {
                notes.Add(
                    "Связь установлена по маркеру начала Windows " +
                    "и времени регистрации. Общее происшествие предполагается, " +
                    "но не доказано.");
            }

            if (storageEvents.Length > 0)
            {
                notes.Add(
                    "Ошибки накопителя находятся рядом со временем " +
                    "регистрации загрузки или события, а не обязательно " +
                    "рядом с фактическим моментом отключения.");
            }

            incidents.Add(new CrashIncident(
                id,
                marker?.Time,
                "Не установлено: локализованный текст EventLog 6008 " +
                "не используется как надёжная машинная дата.",
                marker is null
                    ? "Отдельная запись; загрузочный сеанс не подтверждён."
                    : "Предположительная связь внутри интервала загрузки Windows.",
                related.OrderBy(item => item.Time).ToArray(),
                storageEvents,
                notes.ToArray()));
        }

        return incidents
            .OrderByDescending(item =>
                item.NextBoot ??
                item.RelatedEvents.Max(record => record.Time))
            .ToArray();
    }

    public static string ToText(
        IEnumerable<CrashAnswer> answers,
        CrashCollection? collection,
        CrashIncident[] incidents)
    {
        var text = new StringBuilder();

        text.AppendLine("ОБСТОЯТЕЛЬСТВА СО СЛОВ ПОЛЬЗОВАТЕЛЯ");
        text.AppendLine();

        CrashAnswer[] answerArray = answers.ToArray();

        if (answerArray.Length == 0)
        {
            text.AppendLine("Ответы не заполнены.");
        }

        foreach (CrashAnswer answer in answerArray)
        {
            text.AppendLine($"{answer.Question} — {answer.Answer}");
        }

        text.AppendLine();
        text.AppendLine("ПРОФИЛЬНЫЕ СВЕДЕНИЯ");
        text.AppendLine();

        if (collection is null)
        {
            text.AppendLine(
                "Структурированные результаты ещё не получены. " +
                "Проверьте статус соответствующей диагностики.");

            return text.ToString();
        }

        text.AppendLine(JsonSerializer.Serialize(
            collection.Profile,
            JsonDefaults.Options));

        text.AppendLine();
        text.AppendLine("ПРОИСШЕСТВИЯ И СВЯЗАННЫЕ ЗАПИСИ");
        text.AppendLine();

        if (incidents.Length == 0)
        {
            text.AppendLine(
                "В полученной выборке нет событий 29, 41 и 6008, " +
                "из которых можно построить карточки. " +
                "Это не исключает наличие сбоев.");
        }

        for (int index = 0; index < incidents.Length; index++)
        {
            CrashIncident incident = incidents[index];

            bool unexpected = incident.RelatedEvents.Any(item =>
                item.Id is 41 or 6008);

            text.AppendLine(
                $"{index + 1}. " +
                (unexpected
                    ? "Некорректное завершение работы"
                    : "Ошибка загрузки Windows"));

            text.AppendLine(
                $"Предыдущее выключение: {incident.PreviousShutdown}");

            text.AppendLine(
                "Следующая загрузка Windows: " +
                (incident.NextBoot is { } boot
                    ? FormatTime(boot)
                    : "не подтверждена маркером"));

            text.AppendLine($"Сопоставление: {incident.Correlation}");
            text.AppendLine();
            text.AppendLine("Связанные записи:");

            foreach (CrashEvent record in incident.RelatedEvents)
            {
                text.AppendLine("• " + DescribeEvent(record));
            }

            if (incident.NearbyStorageEvents.Length > 0)
            {
                text.AppendLine();
                text.AppendLine(
                    "Соседние по времени ошибки накопителя/контроллера:");

                foreach (CrashEvent record in incident.NearbyStorageEvents)
                {
                    text.AppendLine("• " + DescribeEvent(record));
                }
            }

            text.AppendLine();

            foreach (string note in incident.Notes)
            {
                text.AppendLine(note);
            }

            text.AppendLine();
        }

        return text.ToString().TrimEnd();
    }

    private static string DescribeEvent(CrashEvent record)
    {
        string description = record.Message;

        if (record.Id == 41 &&
            IsProvider(record, "Microsoft-Windows-Kernel-Power"))
        {
            record.Fields.TryGetValue(
                "BugcheckCode",
                out string? bugcheckCode);

            description = bugcheckCode switch
            {
                "0" => "Код BugCheck в событии не зарегистрирован.",
                null => "Поле BugcheckCode отсутствует.",
                _ => $"BugcheckCode: {bugcheckCode}."
            };
        }

        string fields = record.Fields.Count == 0
            ? string.Empty
            : " Поля: " + string.Join(
                "; ",
                record.Fields.Select(item =>
                    $"{item.Key}={item.Value}"));

        return
            $"{record.Provider}, событие {record.Id}, " +
            $"запись {record.RecordId}, {FormatTime(record.Time)}. " +
            description.Replace("\r", " ").Replace("\n", " ") +
            fields;
    }

    private static string FormatTime(DateTimeOffset time)
    {
        return time.ToLocalTime().ToString(
            "dd.MM.yyyy HH:mm:ss zzz");
    }

    private static bool IsBootMarker(CrashEvent record)
    {
        return record.Id == 12 &&
               IsProvider(
                   record,
                   "Microsoft-Windows-Kernel-General");
    }

    private static bool IsIncidentEvent(CrashEvent record)
    {
        return
            record.Id == 29 &&
            IsProvider(
                record,
                "Microsoft-Windows-Kernel-Boot") ||
            record.Id == 41 &&
            IsProvider(
                record,
                "Microsoft-Windows-Kernel-Power") ||
            record.Id == 6008 &&
            IsProvider(record, "EventLog");
    }

    private static bool IsProvider(
        CrashEvent record,
        string provider)
    {
        return string.Equals(
            record.Provider,
            provider,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStorageEvent(CrashEvent record)
    {
        string provider = record.Provider.ToLowerInvariant();

        bool storageProvider =
            provider == "disk" ||
            provider.Contains("storahci") ||
            provider.Contains("stornvme") ||
            provider.Contains("storport") ||
            provider.Contains("iastor") ||
            provider.Contains("ntfs");

        return storageProvider &&
               record.Id is 7 or 11 or 15 or 51 or 55 or 129 or 153 or 157;
    }

    public const string CollectionScript = """
$warnings = New-Object System.Collections.Generic.List[string]

function Read-OptionalValue {
    param(
        [string]$Path,
        [string]$Name
    )

    try {
        $item = Get-ItemProperty -LiteralPath $Path -ErrorAction Stop
        $property = $item.PSObject.Properties[$Name]

        if ($null -eq $property) {
            $warnings.Add("Параметр отсутствует: $Path\$Name")
            return $null
        }

        return $property.Value
    }
    catch {
        $warnings.Add("$Path\$Name : $($_.Exception.Message)")
        return $null
    }
}

$hiberboot = Read-OptionalValue `
    'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' `
    'HiberbootEnabled'

$crashPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\CrashControl'

$dumpSettings = [ordered]@{
    CrashDumpEnabled = Read-OptionalValue $crashPath 'CrashDumpEnabled'
    AutoReboot = Read-OptionalValue $crashPath 'AutoReboot'
    DumpFile = Read-OptionalValue $crashPath 'DumpFile'
    MinidumpDir = Read-OptionalValue $crashPath 'MinidumpDir'
    LogEvent = Read-OptionalValue $crashPath 'LogEvent'
}

$dumpMode = switch ($dumpSettings.CrashDumpEnabled) {
    0 { 'Не записывать дамп' }
    1 { 'Полный дамп' }
    2 { 'Дамп памяти ядра' }
    3 { 'Малый дамп' }
    7 { 'Автоматический дамп' }
    10 { 'Активный дамп' }
    default { 'Неизвестно или параметр недоступен' }
}

$device = $null
$bios = $null

try {
    $system = Get-CimInstance Win32_ComputerSystem
    $device = [pscustomobject]@{
        Manufacturer = $system.Manufacturer
        Model = $system.Model
    }
}
catch {
    $warnings.Add("Модель устройства: $($_.Exception.Message)")
}

try {
    $item = Get-CimInstance Win32_BIOS
    $releaseDate = $null

    if ($null -ne $item.ReleaseDate) {
        $releaseDate = $item.ReleaseDate.ToString('o')
    }

    $bios = [pscustomobject]@{
        Manufacturer = $item.Manufacturer
        Version = $item.SMBIOSBIOSVersion
        ReleaseDate = $releaseDate
    }
}
catch {
    $warnings.Add("BIOS/UEFI: $($_.Exception.Message)")
}

$powerStates = $null

try {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = "$env:WINDIR\System32\powercfg.exe"
    $info.Arguments = '/a'
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true

    $encoding = [Text.Encoding]::GetEncoding(
        [Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage
    )

    $info.StandardOutputEncoding = $encoding
    $info.StandardErrorEncoding = $encoding

    $process = New-Object Diagnostics.Process
    $process.StartInfo = $info

    try {
        if (-not $process.Start()) {
            throw 'Не удалось запустить powercfg.'
        }

        $outputTask = $process.StandardOutput.ReadToEndAsync()
        $errorTask = $process.StandardError.ReadToEndAsync()

        $process.WaitForExit()

        $output = $outputTask.GetAwaiter().GetResult()
        $errorOutput = $errorTask.GetAwaiter().GetResult()

        $powerStates = $output.Trim()

        if ($process.ExitCode -ne 0) {
            $warnings.Add(
                "powercfg /a: код $($process.ExitCode). $errorOutput"
            )
        }

        if ([string]::IsNullOrWhiteSpace($powerStates)) {
            $warnings.Add('powercfg /a не вернул описание состояний сна.')
        }
    }
    finally {
        $process.Dispose()
    }
}
catch {
    $warnings.Add("Состояния сна: $($_.Exception.Message)")
}

$start = (Get-Date).AddDays(-31)
$rawEvents = @()

try {
    $rawEvents = @(
        Get-WinEvent -FilterHashtable @{
            LogName = 'System'
            StartTime = $start
            Id = @(
                7, 11, 12, 15, 29, 41, 51, 55,
                129, 153, 157, 1001, 1074, 6008
            )
        } -MaxEvents 3001 -ErrorAction Stop
    )

    if ($rawEvents.Count -ge 3001) {
        $warnings.Add(
            'Достигнут лимит 3001 записи. Выборка событий может быть неполной.'
        )
    }
}
catch {
    if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') {
        $warnings.Add("Чтение событий: $($_.Exception.Message)")
    }
}

$events = @(
    foreach ($event in $rawEvents) {
        $provider = $event.ProviderName
        $include = $false

        if (
            $provider -eq 'Microsoft-Windows-Kernel-General' -and
            $event.Id -eq 12
        ) {
            $include = $true
        }

        if (
            $provider -eq 'Microsoft-Windows-Kernel-Boot' -and
            $event.Id -eq 29
        ) {
            $include = $true
        }

        if (
            $provider -eq 'Microsoft-Windows-Kernel-Power' -and
            $event.Id -eq 41
        ) {
            $include = $true
        }

        if (
            $provider -eq 'EventLog' -and
            $event.Id -eq 6008
        ) {
            $include = $true
        }

        if (
            $provider -eq 'Microsoft-Windows-WER-SystemErrorReporting' -and
            $event.Id -eq 1001
        ) {
            $include = $true
        }

        if ($provider -eq 'User32' -and $event.Id -eq 1074) {
            $include = $true
        }

        if (
            $provider -match '(?i)^(disk)$|storahci|stornvme|storport|iastor|ntfs' -and
            $event.Id -in @(7, 11, 15, 51, 55, 129, 153, 157)
        ) {
            $include = $true
        }

        if (-not $include) {
            continue
        }

        $fields = [ordered]@{}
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

            if ($fields.Contains($name)) {
                $name = "${name}_$index"
            }

            $fields[$name] = $node.InnerText
            $index++
        }

        [pscustomobject]@{
            Time = $event.TimeCreated.ToUniversalTime().ToString('o')
            RecordId = $event.RecordId
            Id = $event.Id
            Provider = $provider
            Message = [string]$event.Message
            Fields = [pscustomobject]$fields
        }
    }
)

$fastStartupState = 'Неизвестно'

if ($null -ne $hiberboot) {
    if ($hiberboot -eq 1) {
        $fastStartupState = 'Разрешён параметром HiberbootEnabled'
    }
    else {
        $fastStartupState = 'Отключён параметром HiberbootEnabled'
    }
}

$data = [pscustomobject]@{
    Profile = [pscustomobject]@{
        CollectedAt = [DateTimeOffset]::Now.ToString('o')
        EventsPeriodStart = $start.ToString('o')
        FastStartup = $fastStartupState
        FastStartupNote = (
            'Параметр реестра не доказывает фактическое использование ' +
            'быстрого запуска. Нужна поддержка гибернации и подходящее ' +
            'состояние системы.'
        )
        AvailableSleepStates = $powerStates
        DumpMode = $dumpMode
        CrashControl = [pscustomobject]$dumpSettings
        Device = $device
        Firmware = $bios
    }
    Events = @($events)
}

$status = 'Success'

if ($warnings.Count -gt 0) {
    $status = 'Partial'
}

New-RescueData `
    -Status $status `
    -Data $data `
    -Warnings @($warnings.ToArray())
""";
}
