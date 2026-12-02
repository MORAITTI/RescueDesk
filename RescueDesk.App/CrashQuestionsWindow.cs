using System.Windows;
using System.Windows.Controls;
using RescueDesk.Core;

namespace RescueDesk.App;

public sealed class CrashQuestionsWindow : Window
{
    private readonly List<(CrashAnswer Question, ComboBox Input)> _inputs = [];

    public CrashAnswer[] Answers { get; private set; } = [];

    public CrashQuestionsWindow(IEnumerable<CrashAnswer> previousAnswers)
    {
        Title = "Обстоятельства перезагрузок";
        Width = 650;
        Height = 670;
        MinWidth = 550;
        MinHeight = 500;

        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

        var root = new DockPanel
        {
            Margin = new Thickness(22)
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };

        var cancelButton = new Button
        {
            Content = "Отмена",
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 0, 10, 0),
            IsCancel = true
        };

        var continueButton = new Button
        {
            Content = "Начать проверку",
            Padding = new Thickness(16, 8, 16, 8),
            IsDefault = true
        };

        continueButton.Click += (_, _) =>
        {
            Answers = _inputs
                .Select(item => item.Question with
                {
                    Answer = item.Input.SelectedItem as string ?? "Не знаю"
                })
                .ToArray();

            DialogResult = true;
        };

        buttons.Children.Add(cancelButton);
        buttons.Children.Add(continueButton);

        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var content = new StackPanel();

        content.Children.Add(new TextBlock
        {
            Text = "Что происходит перед сбоем?",
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        content.Children.Add(new TextBlock
        {
            Text =
                "Ответы сохраняются в локальном отчёте. " +
                "Они описывают ваши наблюдения, а не установленную причину. " +
                "Если не уверены, оставьте «Не знаю».",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 20)
        });

        Dictionary<string, string> previous = previousAnswers
            .GroupBy(item => item.QuestionId)
            .ToDictionary(
                group => group.Key,
                group => group.Last().Answer);

        foreach (CrashAnswer question in CrashScenario.CreateQuestions())
        {
            content.Children.Add(new TextBlock
            {
                Text = question.Question,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var input = new ComboBox
            {
                ItemsSource = new[] { "Не знаю", "Да", "Нет" },
                SelectedItem = previous.GetValueOrDefault(
                    question.QuestionId,
                    "Не знаю"),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 18)
            };

            _inputs.Add((question, input));
            content.Children.Add(input);
        }

        root.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        Content = root;
    }
}
