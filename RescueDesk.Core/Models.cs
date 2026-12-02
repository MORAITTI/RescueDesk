using System.Text.Json;

namespace RescueDesk.Core;

public sealed record Scenario(string Id, string Title)
{
    public override string ToString() => Title;
}

public sealed record DiagnosticResult(
    DateTimeOffset Time,
    string Name,
    string Status,
    string Details,
    DiagnosticResponse? Response = null);

public sealed record NativeResult(
    string Command,
    int ExitCode,
    double DurationSeconds,
    string Output);

public sealed record OperationDefinition(
    string Id,
    string Title,
    string Description,
    string Consequences,
    string Rollback,
    bool ChangesSystem,
    string[] ScenarioIds)
{
    public override string ToString() => Title;
}

public sealed record WorkerResponse(
    string Token,
    bool Completed,
    string Message,
    NativeResult? Result);

public static class JsonDefaults
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
}

public static class Catalog
{
    public static IReadOnlyList<Scenario> Scenarios { get; } =
    [
        new("network", "Не работает интернет"),
        new("slow", "Windows работает медленно"),
        new("update", "Ошибки обновления Windows"),
        new("app", "Программа вылетает"),
        new("crash", "Компьютер неожиданно перезагружается"),
        new("report", "Собрать локальный отчёт")
    ];

    public static IReadOnlyList<OperationDefinition> Operations { get; } =
    [
        new(
            "dism-check",
            "Проверить: DISM CheckHealth",
            "Быстрая проверка уже отмеченных повреждений хранилища компонентов.",
            "Создаёт системные журналы. Восстановление не запрашивается.",
            "Откат не требуется: операция не предназначена для восстановления файлов.",
            false,
            ["slow", "update", "app", "crash", "report"]),

        new(
            "dism-scan",
            "Проверить: DISM ScanHealth",
            "Углублённая проверка хранилища компонентов Windows.",
            "Может длительно нагружать диск и процессор. Создаёт системные журналы.",
            "Откат не требуется: восстановление не запрашивается.",
            false,
            ["slow", "update", "app", "crash", "report"]),

        new(
            "sfc-verify",
            "Проверить: SFC VerifyOnly",
            "Проверка защищённых системных файлов без запрошенного исправления.",
            "Может выполняться долго. Результаты также записываются в CBS.log.",
            "Откат не требуется: восстановление не запрашивается.",
            false,
            ["slow", "update", "app", "crash", "report"]),

        new(
            "dns-flush",
            "Исправить: очистить DNS-кэш",
            "Удаление локально сохранённых DNS-ответов.",
            "Следующие обращения потребуют повторных DNS-запросов. " +
            "Настройки DNS-серверов, VPN и прокси не меняются.",
            "Отдельного отката нет. Кэш заполнится заново.",
            true,
            ["network"]),

        new(
            "winsock-reset",
            "Исправить: сбросить Winsock",
            "Сброс системного каталога Winsock.",
            "Может затронуть VPN и сетевые фильтры стороннего ПО. " +
            "Потребуется ручная перезагрузка. " +
            "Некоторым программам может потребоваться восстановление.",
            "Надёжный автоматический откат не предусмотрен.",
            true,
            ["network"]),

        new(
            "update-restart",
            "Исправить: перезапустить службы обновления",
            "Перезапуск BITS и Windows Update.",
            "Фоновые загрузки могут быть прерваны. " +
            "Не запускайте во время установки обновлений. " +
            "Каталог обновлений не удаляется, тип запуска служб не меняется.",
            "Исходные состояния записываются в вывод. " +
            "При ошибке операция может выполниться частично.",
            true,
            ["update"]),

        new(
            "dism-restore",
            "Исправить: DISM RestoreHealth",
            "Восстановление хранилища компонентов Windows.",
            "Изменяет компоненты Windows. Может использовать Windows Update " +
            "и расходовать трафик. Требуются свободное место и стабильное питание. " +
            "Может потребоваться перезагрузка.",
            "Универсального отката нет. При отсутствии источника восстановления " +
            "может потребоваться подходящий образ Windows.",
            true,
            ["slow", "update", "app", "crash"]),

        new(
            "sfc-repair",
            "Исправить: SFC ScanNow",
            "Проверка и восстановление защищённых системных файлов.",
            "Повреждённые системные файлы могут быть заменены. " +
            "Выполнение может занять длительное время. " +
            "Может потребоваться перезагрузка.",
            "Универсального отката заменённых файлов нет.",
            true,
            ["slow", "update", "app", "crash"])
    ];

    public static OperationDefinition? FindOperation(string id)
    {
        return Operations.FirstOrDefault(operation => operation.Id == id);
    }
}
