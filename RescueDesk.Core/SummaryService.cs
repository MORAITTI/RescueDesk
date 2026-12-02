using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RescueDesk.Core;

public sealed record SummaryFinding(
    string Id,
    string Title,
    string[] Evidence,
    string Limitations,
    string NextStep);

public sealed record DiagnosticSummary(
    DateTimeOffset GeneratedAt,
    int ChecksCount,
    SummaryFinding[] Findings,
    string[] NextChecks,
    string[] NotEstablished);

public static class SummaryService
{
    private sealed record ObservedEvent(
        int Id,
        string Provider,
        string? Time,
        string? RecordId);

    public static DiagnosticSummary Build(
        IEnumerable<DiagnosticResult> results)
    {
        DiagnosticResult[] diagnosticResults = results
            .Where(IsDiagnosticResult)
            .ToArray();

        var findings = new List<SummaryFinding>();
        var nextChecks = new List<string>();
        var notEstablished = new List<string>();

        var events = new List<ObservedEvent>();

        foreach (DiagnosticResult result in diagnosticResults)
        {
            JsonElement? data = ReadData(result);

            if (data is { } element)
            {
                CollectEvents(element, events);
            }
        }

        ObservedEvent[] uniqueEvents = events
            .DistinctBy(item => (
                item.Provider,
                item.Id,
                item.RecordId ?? item.Time ?? string.Empty))
            .ToArray();

        ObservedEvent[] fastStartupEvents = uniqueEvents
            .Where(item =>
                item.Id == 29 &&
                ProviderMatches(
                    item.Provider,
                    "Microsoft-Windows-Kernel-Boot"))
            .ToArray();

        if (fastStartupEvents.Length > 0)
        {
            findings.Add(new SummaryFinding(
                "crash.fast-startup",
                fastStartupEvents.Length > 1
                    ? "Повторяются ошибки быстрого запуска Windows."
                    : "Зарегистрирована ошибка быстрого запуска Windows.",
                EventEvidence(fastStartupEvents),
                "Событие Kernel-Boot 29 сообщает об ошибке быстрого запуска. " +
                "Само по себе оно не доказывает причину предыдущего выключения " +
                "или перезагрузки. Ошибка может быть следствием другого сбоя.",
                "Проверьте, возникает ли проблема после «Завершения работы» " +
                "или выхода из сна и отличается ли поведение после обычной " +
                "команды «Перезагрузка»."));

            nextChecks.Add(
                "Совпадают ли сбои с выключением компьютера или выходом из сна?");

            nextChecks.Add(
                "Возникает ли проблема после обычной команды «Перезагрузка»?");
        }

        ObservedEvent[] unexpectedShutdownEvents = uniqueEvents
            .Where(item =>
                item.Id == 41 &&
                ProviderMatches(
                    item.Provider,
                    "Microsoft-Windows-Kernel-Power") ||
                item.Id == 6008 &&
                ProviderMatches(item.Provider, "EventLog"))
            .ToArray();

        if (unexpectedShutdownEvents.Length > 0)
        {
            findings.Add(new SummaryFinding(
                "crash.unexpected-shutdown",
                "Зарегистрированы некорректные завершения работы.",
                EventEvidence(unexpectedShutdownEvents),
                "Kernel-Power 41 и EventLog 6008 фиксируют последствия " +
                "некорректного завершения, а не его причину. Несколько записей " +
                "могут описывать один случай. Время регистрации при загрузке " +
                "может отличаться от времени самого сбоя.",
                "Уточните, что происходило перед сбоем: исчезло питание, " +
                "появился синий экран, компьютер завис или пришлось " +
                "удерживать кнопку питания."));

            nextChecks.Add(
                "Уточните обстоятельства последнего сбоя и его примерное время.");
        }

        ObservedEvent[] bugCheckEvents = uniqueEvents
            .Where(item =>
                item.Id == 1001 &&
                ProviderMatches(
                    item.Provider,
                    "Microsoft-Windows-WER-SystemErrorReporting"))
            .ToArray();

        if (bugCheckEvents.Length > 0)
        {
            findings.Add(new SummaryFinding(
                "crash.bugcheck",
                "Есть события системного сбоя BugCheck.",
                EventEvidence(bugCheckEvents),
                "Наличие события не определяет виновный драйвер или устройство. " +
                "Для уточнения нужны код сбоя, параметры события и, " +
                "если он создан, дамп памяти.",
                "Откройте технические подробности соответствующего события " +
                "и проверьте наличие дампа с близким временем создания."));

            nextChecks.Add(
                "Сопоставьте события BugCheck с файлами дампов по времени.");
        }

        ObservedEvent[] wheaEvents = uniqueEvents
            .Where(item =>
                ProviderMatches(
                    item.Provider,
                    "Microsoft-Windows-WHEA-Logger"))
            .ToArray();

        if (wheaEvents.Length > 0)
        {
            findings.Add(new SummaryFinding(
                "crash.whea",
                "Windows зарегистрировала события WHEA.",
                EventEvidence(wheaEvents),
                "WHEA может содержать исправленные и неисправленные аппаратные " +
                "ошибки. Без анализа конкретного события нельзя назвать " +
                "неисправный компонент или связать запись с перезагрузкой.",
                "Изучите тип, уровень и данные WHEA-события, затем сопоставьте " +
                "его время с моментом сбоя."));

            nextChecks.Add(
                "Изучите подробности WHEA-событий, если они совпадают со сбоями.");
        }

        AddCompletenessFindings(diagnosticResults, findings, nextChecks);

        bool hasCrashCheck = diagnosticResults.Any(result =>
            result.Response?.CheckId.StartsWith(
                "crash.",
                StringComparison.OrdinalIgnoreCase) == true ||
            result.Name.Contains(
                "перезагруз",
                StringComparison.OrdinalIgnoreCase) ||
            result.Name.Contains(
                "дамп",
                StringComparison.OrdinalIgnoreCase));

        if (hasCrashCheck)
        {
            notEstablished.Add(
                "Первопричина некорректного завершения работы: " +
                "питание, зависание, драйвер, переход состояния питания " +
                "или другая причина.");

            notEstablished.Add(
                "Наличие или отсутствие аппаратной неисправности.");

            if (bugCheckEvents.Length == 0)
            {
                notEstablished.Add(
                    "Был ли синий экран: отсутствие найденного события " +
                    "BugCheck не исключает системный сбой.");
            }
        }

        bool hasProblems = diagnosticResults.Any(result =>
            result.Response is { } response &&
            response.Status is not DiagnosticStatus.Success
                and not DiagnosticStatus.NoMatches);

        if (hasProblems)
        {
            notEstablished.Add(
                "Полная картина неисправности: часть проверок не завершена " +
                "или выполнена с ограничениями.");
        }

        if (diagnosticResults.Length > 0 && findings.Count == 0)
        {
            notEstablished.Add(
                "Причина исходной проблемы. Доступные правила не сформировали " +
                "выводов по собранным данным; это не подтверждает исправность системы.");
        }

        return new DiagnosticSummary(
            DateTimeOffset.Now,
            diagnosticResults.Length,
            findings.ToArray(),
            nextChecks.Distinct(StringComparer.Ordinal).ToArray(),
            notEstablished.Distinct(StringComparer.Ordinal).ToArray());
    }

    public static string ToText(DiagnosticSummary summary)
    {
        if (summary.ChecksCount == 0)
        {
            return "Сводка появится после выполнения диагностики." +
                   Environment.NewLine +
                   Environment.NewLine +
                   "Автоматические выводы основаны только на собранных данных. " +
                   "Они не заменяют установление причины неисправности.";
        }

        var text = new StringBuilder();

        text.AppendLine("ОБНАРУЖЕНО");
        text.AppendLine();

        if (summary.Findings.Length == 0)
        {
            text.AppendLine(
                "По доступным правилам выводы не сформированы. " +
                "Это не означает отсутствие неисправностей.");
        }

        for (int index = 0; index < summary.Findings.Length; index++)
        {
            SummaryFinding finding = summary.Findings[index];

            text.AppendLine($"{index + 1}. {finding.Title}");
            text.AppendLine();

            text.AppendLine("Основание:");

            foreach (string evidence in finding.Evidence)
            {
                text.AppendLine("• " + evidence);
            }

            text.AppendLine();
            text.AppendLine("Ограничения:");
            text.AppendLine(finding.Limitations);
            text.AppendLine();
            text.AppendLine("Следующий шаг:");
            text.AppendLine(finding.NextStep);
            text.AppendLine();
        }

        text.AppendLine("ЧТО ПРОВЕРИТЬ СЛЕДУЮЩИМ");
        text.AppendLine();

        if (summary.NextChecks.Length == 0)
        {
            text.AppendLine(
                "Изучите технические результаты и сопоставьте их " +
                "с обстоятельствами возникновения проблемы.");
        }
        else
        {
            foreach (string nextCheck in summary.NextChecks)
            {
                text.AppendLine("• " + nextCheck);
            }
        }

        text.AppendLine();
        text.AppendLine("ЧТО ПОКА НЕ УСТАНОВЛЕНО");
        text.AppendLine();

        if (summary.NotEstablished.Length == 0)
        {
            text.AppendLine(
                "Собранные данные сами по себе не подтверждают " +
                "исправность всех компонентов Windows и оборудования.");
        }
        else
        {
            foreach (string item in summary.NotEstablished)
            {
                text.AppendLine("• " + item);
            }
        }

        return text.ToString().TrimEnd();
    }

    private static bool IsDiagnosticResult(DiagnosticResult result)
    {
        if (result.Response is not null)
        {
            return true;
        }

        // Старые результаты диагностики не имели Response.
        // Результаты Worker не должны участвовать в анализе событий:
        // его вывод может содержать прошлые записи и служебный текст.
        return !result.Name.StartsWith(
                   "Исправить:",
                   StringComparison.OrdinalIgnoreCase) &&
               !result.Name.StartsWith(
                   "Исправление:",
                   StringComparison.OrdinalIgnoreCase) &&
               !result.Name.StartsWith(
                   "Проверить:",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static void AddCompletenessFindings(
        DiagnosticResult[] results,
        List<SummaryFinding> findings,
        List<string> nextChecks)
    {
        DiagnosticResult[] limitedChecks = results
            .Where(result =>
                result.Response is { } response &&
                response.Status is not DiagnosticStatus.Success
                    and not DiagnosticStatus.NoMatches)
            .ToArray();

        if (limitedChecks.Length > 0)
        {
            findings.Add(new SummaryFinding(
                "diagnostics.incomplete",
                "Диагностика выполнена не полностью.",
                limitedChecks.Select(result =>
                    $"{result.Name}: {result.Status}.").ToArray(),
                "Недоступные или незавершённые проверки не позволяют " +
                "делать вывод об отсутствии событий, файлов или неисправностей.",
                "Откройте подробности проверок с ограничениями. " +
                "Повторите только нужные проверки после устранения " +
                "причины ошибки или ограничения доступа."));

            nextChecks.Add(
                "Проверьте результаты со статусами ошибки, " +
                "нехватки прав или частичного выполнения.");
        }

        foreach (DiagnosticResult result in results)
        {
            bool isDumpCheck =
                result.Response?.CheckId.Contains(
                    "dump",
                    StringComparison.OrdinalIgnoreCase) == true ||
                result.Name.Contains(
                    "дамп",
                    StringComparison.OrdinalIgnoreCase);

            if (!isDumpCheck)
            {
                continue;
            }

            JsonElement? data = ReadData(result);

            if (data is null)
            {
                continue;
            }

            // Совместимость со старым DumpScript:
            // он сохранял ошибки обхода каталогов в Notes,
            // но мог ошибочно сообщить об общем успехе.
            JsonElement? notes = GetProperty(data.Value, "Notes");

            if (notes is not { ValueKind: JsonValueKind.Array } notesArray)
            {
                continue;
            }

            string[] messages = notesArray.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!)
                .ToArray();

            if (messages.Length == 0)
            {
                continue;
            }

            findings.Add(new SummaryFinding(
                "dumps.scan-notes",
                "Поиск дампов содержит замечания.",
                messages,
                "Замечания при обходе каталогов могут означать неполный поиск. " +
                "Пустой список найденных файлов не доказывает отсутствие дампов.",
                "Изучите замечания по конкретным путям. " +
                "При отказе в доступе повторите поиск с необходимыми правами."));

            nextChecks.Add(
                "Проверьте замечания поиска дампов и доступность каталогов.");
        }
    }

    private static string[] EventEvidence(ObservedEvent[] events)
    {
        var evidence = new List<string>
        {
            $"Найдено записей: {events.Length}. " +
            "Это число записей, а не количество отдельных происшествий."
        };

        foreach (ObservedEvent item in events
                     .OrderByDescending(item => item.Time, StringComparer.Ordinal)
                     .Take(5))
        {
            string time = item.Time ?? "время не указано";
            string record = item.RecordId is null
                ? string.Empty
                : $", запись {item.RecordId}";

            evidence.Add(
                $"{item.Provider}, событие {item.Id}{record}, время: {time}.");
        }

        if (events.Length > 5)
        {
            evidence.Add(
                "Остальные записи доступны в технических результатах.");
        }

        return evidence.ToArray();
    }

    private static bool ProviderMatches(
        string actual,
        string expected)
    {
        return string.Equals(
            actual,
            expected,
            StringComparison.OrdinalIgnoreCase);
    }

    private static JsonElement? ReadData(DiagnosticResult result)
    {
        JsonElement? data = result.Response?.Data;

        if (data is { } element)
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                return element;
            }

            return ParseJson(element.GetString());
        }

        return ParseJson(result.Details);
    }

    private static JsonElement? ParseJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void CollectEvents(
        JsonElement element,
        List<ObservedEvent> events)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray())
            {
                CollectEvents(child, events);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        JsonElement? idElement = GetProperty(element, "Id");
        JsonElement? providerElement =
            GetProperty(element, "ProviderName") ??
            GetProperty(element, "Provider");

        if (idElement is { } id &&
            providerElement is { ValueKind: JsonValueKind.String } provider &&
            TryGetInt32(id, out int eventId))
        {
            string? providerName = provider.GetString();

            if (!string.IsNullOrWhiteSpace(providerName))
            {
                events.Add(new ObservedEvent(
                    eventId,
                    providerName,
                    ReadScalar(GetProperty(element, "TimeCreated")),
                    ReadScalar(GetProperty(element, "RecordId"))));
            }

            // Поля EventData не являются самостоятельными событиями.
            return;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            CollectEvents(property.Value, events);
        }
    }

    private static JsonElement? GetProperty(
        JsonElement element,
        string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(
                    property.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static bool TryGetInt32(
        JsonElement element,
        out int value)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetInt32(out value);
        }

        return int.TryParse(
            element.ToString(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out value);
    }

    private static string? ReadScalar(JsonElement? element)
    {
        if (element is null ||
            element.Value.ValueKind is JsonValueKind.Null
                or JsonValueKind.Undefined)
        {
            return null;
        }

        return element.Value.ToString();
    }
}
