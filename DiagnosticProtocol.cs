using System.Text.Json;
using System.Text.Json.Serialization;

namespace RescueDesk.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticStatus
{
    Success,
    Partial,
    NoMatches,
    InsufficientPrivileges,
    Error,
    TimedOut,
    Cancelled
}

public sealed record DiagnosticError(
    string Code,
    string Message);

public sealed record DiagnosticResponse(
    int SchemaVersion,
    string CheckId,
    DiagnosticStatus Status,
    DateTimeOffset StartedAt,
    long DurationMs,
    JsonElement? Data,
    string[] Warnings,
    DiagnosticError? Error);

public static class DiagnosticPresentation
{
    public static string GetStatusText(DiagnosticStatus status)
    {
        return status switch
        {
            DiagnosticStatus.Success => "Данные собраны",
            DiagnosticStatus.Partial => "Данные собраны частично",
            DiagnosticStatus.NoMatches => "Подходящих записей нет",
            DiagnosticStatus.InsufficientPrivileges => "Недостаточно прав",
            DiagnosticStatus.Error => "Ошибка проверки",
            DiagnosticStatus.TimedOut => "Превышено время ожидания",
            DiagnosticStatus.Cancelled => "Проверка отменена",
            _ => "Неизвестный статус"
        };
    }

    public static string GetDetails(DiagnosticResponse response)
    {
        var parts = new List<string>
        {
            $"Проверка: {response.CheckId}",
            $"Начало: {response.StartedAt:O}",
            $"Длительность: {response.DurationMs} мс"
        };

        if (response.Data is { } data)
        {
            string text = data.ValueKind == JsonValueKind.String
                ? data.GetString() ?? string.Empty
                : JsonSerializer.Serialize(data, JsonDefaults.Options);

            if (!string.IsNullOrWhiteSpace(text))
            {
                parts.Add("Результат:" + Environment.NewLine + text);
            }
        }

        if (response.Warnings.Length > 0)
        {
            parts.Add(
                "Предупреждения:" +
                Environment.NewLine +
                string.Join(
                    Environment.NewLine,
                    response.Warnings.Select(warning => "• " + warning)));
        }

        if (response.Error is { } error)
        {
            parts.Add(
                $"Ошибка: {error.Code}" +
                Environment.NewLine +
                error.Message);
        }

        return string.Join(
            Environment.NewLine + Environment.NewLine,
            parts);
    }
}
