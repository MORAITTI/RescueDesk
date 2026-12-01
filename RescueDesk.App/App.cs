using System.Windows;

namespace RescueDesk.App;

public sealed class App : Application
{
    [STAThread]
    public static void Main()
    {
        var application = new App
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose
        };

        application.Run(new MainWindow());
    }
}
