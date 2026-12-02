using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using RescueDesk.Core;

namespace RescueDesk.App;

public partial class MainWindow : Window
{
    private readonly DiagnosticService _diagnostics = new();
    private readonly ObservableCollection<DiagnosticResult> _results = [];
    private readonly HashSet<string> _checkedScenarios = [];

	private CrashAnswer[] _crashAnswers = [];

	private void RefreshSummary()
{
    DiagnosticSummary summary = SummaryService.Build(_results);
    SummaryBox.Text = SummaryService.ToText(summary);

    RefreshCrashDetails();
}


	private void RefreshCrashDetails()
{
    CrashCollection? collection = CrashScenario.GetCollection(_results);

    CrashIncident[] incidents =
        CrashScenario.BuildIncidents(collection);

    CrashDetailsBox.Text = CrashScenario.ToText(
        _crashAnswers,
        collection,
        incidents);
}



    private readonly string _sessionDirectory;
    private readonly string _journalPath;

    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();

        string root = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "RescueDesk",
            "Reports");

        string sessionName =
            $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}";

        _sessionDirectory = Path.Combine(root, sessionName);
        _journalPath = Path.Combine(_sessionDirectory, "journal.jsonl");

        Directory.CreateDirectory(_sessionDirectory);

        ResultsList.ItemsSource = _results;
		
		_results.CollectionChanged += (_, _) => RefreshSummary();
		RefreshSummary();

		
        ScenarioList.ItemsSource = Catalog.Scenarios;

        ReportPath.Text = _sessionDirectory;
        ScenarioList.SelectedIndex = 0;

        Log("SessionStarted", "RescueDesk 0.2 запущен.");
        SaveReport();
    }

    private Scenario? CurrentScenario =>
        ScenarioList.SelectedItem as Scenario;

    private OperationDefinition? CurrentOperation =>
        OperationList.SelectedItem as OperationDefinition;

    private void ScenarioList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (CurrentScenario is not { } scenario)
        {
            return;
        }

        ScenarioTitle.Text = scenario.Title;

        ScenarioDescription.Text = scenario.Id switch
        {
            "network" =>
                "Проверка адаптеров, адресов, DNS, прокси и подключения. " +
                "Выполняется обращение к внешнему узлу Microsoft.",

            "slow" =>
                "Свободное место, память, процессы, автозагрузка и системные события.",

            "update" =>
                "Состояние служб и события Windows Update. " +
                "Поиск и установка обновлений не запускаются.",

            "app" =>
                "Ошибки приложений за последние 7 дней. " +
                "SFC не восстанавливает файлы сторонних программ.",

            "crash" =>
                "События неожиданного завершения работы и поиск файлов дампов. " +
                "Содержимое дампов не копируется.",

            "report" =>
                "Сбор всех обычных диагностических разделов в локальный отчёт. " +
                "Восстановление автоматически не выполняется.",

            _ => ""
        };

        OperationList.ItemsSource = Catalog.Operations
            .Where(operation => operation.ScenarioIds.Contains(scenario.Id))
            .ToArray();

        OperationList.SelectedIndex = 0;

        UpdateButtons();
    }

    private void OperationList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        OperationDefinition? operation = CurrentOperation;

        OperationDescription.Text = operation?.Description ?? "";
        OperationConsequences.Text = operation?.Consequences ?? "";
        OperationRollback.Text = operation?.Rollback ?? "";

        UpdateButtons();
    }

    private void ResultsList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is DiagnosticResult result)
        {
            ResultDetails.Text =
                $"{result.Name}\n" +
                $"{result.Time:dd.MM.yyyy HH:mm:ss}\n" +
                $"{result.Status}\n\n" +
                result.Details;
        }
    }

    private async void CheckButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_busy || CurrentScenario is not { } scenario)
        {
            return;
        }
		
		CrashAnswer[] pendingCrashAnswers = [];

if (scenario.Id == "crash")
{
    var questionsWindow = new CrashQuestionsWindow(_crashAnswers)
    {
        Owner = this
    };

    if (questionsWindow.ShowDialog() != true)
    {
        return;
    }

    pendingCrashAnswers = questionsWindow.Answers;
}

		
        SetBusy(true, "Выполняется диагностика…");
		
		// Перед новой проверкой сохраняем предыдущие результаты на диск.
// Затем в интерфейсе и основном отчёте оставляем только текущую проверку.
try
{
    SaveReport();

    if (_results.Count > 0)
    {
        string archiveName =
            $"report_previous_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}";

        string jsonPath = Path.Combine(
            _sessionDirectory,
            "report.json");

        string htmlPath = Path.Combine(
            _sessionDirectory,
            "report.html");

        if (File.Exists(jsonPath))
        {
            File.Copy(
                jsonPath,
                Path.Combine(_sessionDirectory, archiveName + ".json"));
        }

        if (File.Exists(htmlPath))
        {
            File.Copy(
                htmlPath,
                Path.Combine(_sessionDirectory, archiveName + ".html"));
        }
    }
	
    _results.Clear();
    ResultDetails.Clear();

    _checkedScenarios.Clear();
}
catch (Exception exception)
{
    ShowError(
        "Не удалось сохранить предыдущую проверку",
        exception);

    SetBusy(false);
    return;
}


        try
        {
			
			_crashAnswers = pendingCrashAnswers;
			RefreshCrashDetails();

			
            Log("DiagnosticStarted", scenario.Title);

            var progress = new Progress<DiagnosticResult>(result =>
            {
                AddResult(result);
                StatusText.Text = $"Проверено: {result.Name}";
            });

            await _diagnostics.RunAsync(scenario.Id, progress);

            _checkedScenarios.Add(scenario.Id);

            Log(
                "DiagnosticFinished",
                "Данные собраны. Это не означает отсутствие неисправностей.");

            SaveReport();

            StatusText.Text = "Проверка завершена. Отчёт сохранён.";
        }
        catch (Exception exception)
        {
            ShowError("Ошибка диагностики", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ExecuteButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_busy ||
            CurrentOperation is not { } operation ||
            CurrentScenario is not { } scenario)
        {
            return;
        }

        if (!_checkedScenarios.Contains(scenario.Id))
        {
            MessageBox.Show(
                this,
                "Сначала нажмите «Проверить» для выбранного сценария.",
                "Сначала диагностика",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        string confirmation =
            operation.Title + "\n\n" +
            operation.Description + "\n\n" +
            "Последствия:\n" + operation.Consequences + "\n\n" +
            "Откат:\n" + operation.Rollback + "\n\n" +
            "Автоматической перезагрузки не будет.\n" +
            "После подтверждения появится запрос UAC.\n\n" +
            "Выполнить операцию?";

        MessageBoxResult answer = MessageBox.Show(
            this,
            confirmation,
            operation.ChangesSystem
                ? "Подтверждение изменения системы"
                : "Подтверждение привилегированной проверки",
            MessageBoxButton.YesNo,
            operation.ChangesSystem
                ? MessageBoxImage.Warning
                : MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        SetBusy(true, "Ожидание UAC и выполнения операции…");

        try
        {
            Log(
                "OperationRequested",
                operation.Title,
                new
                {
                    operation.Id,
                    operation.Consequences,
                    operation.Rollback
                });

            WorkerResponse response = await RunWorkerAsync(operation.Id);

            string details = response.Message;

            if (response.Result is { } result)
            {
                details +=
                    $"\n\nКоманда: {result.Command}" +
                    $"\nКод завершения: {result.ExitCode}" +
                    $"\nДлительность: {result.DurationSeconds} с" +
                    "\n\n" + result.Output;

                if (result.ExitCode == 3010)
                {
                    details +=
                        "\n\nИнструмент сообщил о необходимости перезагрузки.";
                }

                if (operation.Id == "winsock-reset" && result.ExitCode == 0)
                {
                    details +=
                        "\n\nПосле сброса Winsock выполните перезагрузку вручную.";
                }
            }

            details +=
                "\n\nЗавершение команды не подтверждает устранение исходной проблемы. " +
                "Изучите вывод и повторите диагностику.";

            AddResult(new DiagnosticResult(
                DateTimeOffset.Now,
                operation.Title,
                response.Completed ? "Команда завершена" : "Ошибка операции",
                details));

            Log("OperationFinished", operation.Title, response);

            SaveReport();

            StatusText.Text =
                "Операция завершена. Результат и журнал сохранены.";
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            Log("OperationCancelled", "Запрос UAC отменён.");
            StatusText.Text = "Запрос UAC отменён. Операция не запущена.";
        }
        catch (Exception exception)
        {
            Log(
                "OperationConnectionError",
                "Не удалось получить подтверждённый результат операции.",
                exception.Message);

            AddResult(new DiagnosticResult(
                DateTimeOffset.Now,
                operation.Title,
                "Результат не подтверждён",
                exception.Message +
                "\n\nЕсли Worker уже начал работу, изменения могли примениться. " +
                "Не запускайте ту же операцию повторно, пока не убедитесь, " +
                "что предыдущий процесс завершился."));

            ShowError("Ошибка выполнения", exception);

            try
            {
                SaveReport();
            }
            catch
            {
                StatusText.Text = "Ошибка выполнения и сохранения отчёта.";
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static async Task<WorkerResponse> RunWorkerAsync(string operationId)
    {
        string workerPath = Path.Combine(
            AppContext.BaseDirectory,
            "Worker",
            "RescueDesk.Worker.exe");

        if (!File.Exists(workerPath))
        {
            throw new FileNotFoundException(
                "Не найден привилегированный компонент. " +
                "Пересоберите проект и сохраните подпапку Worker рядом с приложением.",
                workerPath);
        }

        string pipeName = $"RescueDesk-{Guid.NewGuid():N}";
        string token = Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));

        using var pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var startInfo = new ProcessStartInfo
        {
            FileName = workerPath,
            WorkingDirectory = Path.GetDirectoryName(workerPath)!,
            UseShellExecute = true,
            Verb = "runas"
        };

        startInfo.ArgumentList.Add(operationId);
        startInfo.ArgumentList.Add(pipeName);
        startInfo.ArgumentList.Add(token);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Не удалось запустить привилегированный компонент.");

        using (var connectTimeout =
               new CancellationTokenSource(TimeSpan.FromSeconds(90)))
        {
            await pipe.WaitForConnectionAsync(connectTimeout.Token);
        }

        // После соединения принудительный таймаут не применяется:
        // SFC и DISM могут работать долго.
        using var reader = new StreamReader(
            pipe,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: true);

        string json = await reader.ReadToEndAsync();

        WorkerResponse response =
            JsonSerializer.Deserialize<WorkerResponse>(
                json,
                JsonDefaults.Options)
            ?? throw new InvalidDataException(
                "Получен пустой ответ компонента.");

        if (!string.Equals(response.Token, token, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Ответ компонента не прошёл проверку сеанса.");
        }

        await process.WaitForExitAsync();

        return response;
    }

    private void AddResult(DiagnosticResult result)
    {
        _results.Add(result);
        ResultsList.SelectedItem = result;
        ResultsList.ScrollIntoView(result);

        Log("DiagnosticResult", result.Name, result);
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;

        BusyProgress.Visibility = busy
            ? Visibility.Visible
            : Visibility.Collapsed;

        ScenarioList.IsEnabled = !busy;
        OperationList.IsEnabled = !busy;

        if (message is not null)
        {
            StatusText.Text = message;
        }

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        CheckButton.IsEnabled = !_busy && CurrentScenario is not null;
        ExportButton.IsEnabled = !_busy;

        ExecuteButton.IsEnabled =
            !_busy &&
            CurrentOperation is not null &&
            CurrentScenario is { } scenario &&
            _checkedScenarios.Contains(scenario.Id);
    }

    private void Log(string kind, string message, object? data = null)
    {
        var entry = new
        {
            Time = DateTimeOffset.Now,
            Kind = kind,
            Message = message,
            Data = data
        };

        string line = JsonSerializer.Serialize(entry);

        File.AppendAllText(
            _journalPath,
            line + Environment.NewLine,
            new UTF8Encoding(false));

        LogBox.AppendText(
            $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");

        LogBox.ScrollToEnd();
    }

private void SaveReport()
{
    string jsonPath = Path.Combine(
        _sessionDirectory,
        "report.json");

    string htmlPath = Path.Combine(
        _sessionDirectory,
        "report.html");

    // Общая аналитическая сводка.
    DiagnosticSummary summary = SummaryService.Build(_results);
    string summaryText = SummaryService.ToText(summary);

    // Ответы пользователя, профильные сведения и карточки перезагрузок.
    CrashCollection? crashCollection =
        CrashScenario.GetCollection(_results);

    CrashIncident[] crashIncidents =
        CrashScenario.BuildIncidents(crashCollection);

    string crashDetailsText = CrashScenario.ToText(
        _crashAnswers,
        crashCollection,
        crashIncidents);

    bool includeCrashDetails =
        _crashAnswers.Length > 0 ||
        crashCollection is not null;

    // Структура JSON-отчёта.
    var report = new
    {
        Application = "RescueDesk",
        Version = "0.2.0",
        GeneratedAt = DateTimeOffset.Now,
        Computer = Environment.MachineName,
        ReportDirectory = _sessionDirectory,

        Notes = new[]
        {
            "Данные собраны — не означает отсутствие неисправностей.",
            "Команда завершена — не означает устранение исходной проблемы.",
            "Дампы памяти не включены.",
            "Некоторые диагностические данные могут быть недоступны без повышения прав.",
            "Универсальный автоматический откат не предусмотрен.",
            "Связь событий в карточках происшествий может быть предположительной."
        },

        Summary = summary,

        CrashAnalysis = includeCrashDetails
            ? new
            {
                Answers = _crashAnswers,
                Collection = crashCollection,
                Incidents = crashIncidents
            }
            : null,

        Results = _results.ToArray()
    };

    File.WriteAllText(
        jsonPath,
        JsonSerializer.Serialize(
            report,
            JsonDefaults.Options),
        new UTF8Encoding(true));

    // Технические разделы HTML-отчёта.
    var sections = new StringBuilder();

    foreach (DiagnosticResult result in _results)
    {
        sections.AppendLine(
            "<section>" +
            $"<h2>{Html(result.Name)}</h2>" +
            $"<p>{Html(result.Time.ToString("dd.MM.yyyy HH:mm:ss"))} " +
            $"— {Html(result.Status)}</p>" +
            $"<pre>{Html(result.Details)}</pre>" +
            "</section>");
    }

    // Раздел перезагрузок показывается только при наличии
    // ответов пользователя или профильных данных.
    string crashSectionHtml = includeCrashDetails
        ? "<section>" +
          "<h2>Перезагрузки: обстоятельства и происшествия</h2>" +
          "<p>Ответы пользователя являются наблюдениями. " +
          "Связь событий может быть предположительной. " +
          "Настройки Windows при этой диагностике не изменяются.</p>" +
          "<pre>" + Html(crashDetailsText) + "</pre>" +
          "</section>"
        : string.Empty;

    string html = $$"""
<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>RescueDesk — локальный отчёт</title>
<style>
    body {
        font-family: "Segoe UI", Arial, sans-serif;
        background: #f3f5f9;
        color: #172033;
        max-width: 1150px;
        margin: 30px auto;
        padding: 0 20px;
    }

    header, section {
        background: white;
        padding: 22px;
        border-radius: 12px;
        margin-bottom: 16px;
        border: 1px solid #dbe2ec;
    }

    h1 {
        margin-top: 0;
    }

    h2 {
        font-size: 20px;
    }

    p {
        line-height: 1.6;
    }

    pre {
        white-space: pre-wrap;
        overflow-wrap: anywhere;
        background: #f5f7fb;
        padding: 16px;
        border-radius: 8px;
        line-height: 1.55;
    }

    .notice {
        background: #fff4d9;
        padding: 14px;
        border-radius: 8px;
    }

    .summary {
        border-left: 4px solid #2563eb;
    }
</style>
</head>
<body>
<header>
    <h1>RescueDesk — локальный отчёт</h1>

    <p>
        Компьютер: {{Html(Environment.MachineName)}}<br>
        Создан: {{Html(DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"))}}
    </p>

    <p>
        Отчёт хранится здесь:<br>
        {{Html(_sessionDirectory)}}
    </p>

    <p class="notice">
        Отчёт может содержать имена пользователей, локальные пути,
        IP/MAC-адреса, ответы на вопросы и тексты событий.
    </p>

    <p>
        Сбор данных не подтверждает исправность системы.
        Завершение команды не подтверждает устранение проблемы.
        Дампы памяти не включены.
        Универсальный автоматический откат не предусмотрен.
    </p>
</header>

<section class="summary">
    <h2>Краткая сводка</h2>

    <p>
        Выводы основаны только на собранных данных.
        Они не устанавливают причину неисправности автоматически.
    </p>

    <pre>{{Html(summaryText)}}</pre>
</section>

{{crashSectionHtml}}

{{sections}}
</body>
</html>
""";

    File.WriteAllText(
        htmlPath,
        html,
        new UTF8Encoding(true));

    ReportPath.Text = _sessionDirectory;
}


    private static string Html(string text)
    {
        return WebUtility.HtmlEncode(text);
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveReport();
            Log("ReportSaved", $"Отчёт хранится здесь: {_sessionDirectory}");
            StatusText.Text = "HTML и JSON сохранены в папке текущего сеанса.";
        }
        catch (Exception exception)
        {
            ShowError("Ошибка сохранения отчёта", exception);
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _sessionDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            ShowError("Не удалось открыть папку", exception);
        }
    }

    private void ShowError(string title, Exception exception)
    {
        StatusText.Text = exception.Message;

        MessageBox.Show(
            this,
            exception.Message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;

            MessageBox.Show(
                this,
                "Дождитесь завершения текущей операции. " +
                "Принудительное прерывание SFC или DISM не выполняется.",
                "Операция выполняется",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        try
        {
            SaveReport();
            Log("SessionFinished", "Приложение закрыто.");
        }
        catch
        {
            // Уже сохранённые файлы остаются в папке сеанса.
            // Ошибка финального сохранения не блокирует закрытие.
        }
    }
}
