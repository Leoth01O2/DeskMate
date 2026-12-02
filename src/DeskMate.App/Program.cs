using System.IO;
using DeskMate.App.Host;
using DeskMate.App.Infrastructure;
using DeskMate.App.UI;
using DeskMate.App.Views;
using DeskMate.Platform.Windows.Lifecycle;

namespace DeskMate.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        DwmThemeHelper.EnablePerMonitorDpiV2();
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);

        using SingleInstanceGuard singleInstance = new();
        if (!singleInstance.IsPrimaryInstance)
        {
            string cmd = args.Contains("--summon", StringComparer.OrdinalIgnoreCase) ? "summon" : "open-settings";
            singleInstance.TryNotifyPrimary(cmd);
            return;
        }

        string logsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskMate",
            "logs");

        using AppLogger logger = new(logsDir);
        logger.Info("DeskMate starting...");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.Error("Unhandled AppDomain exception", e.ExceptionObject as Exception);

        App app = new();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            logger.Error("Unhandled Dispatcher exception", e.Exception);
            e.Handled = true;
        };

        SettingsWindow? openSettingsWindow = null;

        using PetRuntimeHost host = new(logger);

        void OpenOrFocusSettings()
        {
            if (openSettingsWindow is not null)
            {
                if (openSettingsWindow.WindowState == System.Windows.WindowState.Minimized)
                {
                    openSettingsWindow.WindowState = System.Windows.WindowState.Normal;
                }

                openSettingsWindow.Activate();
                return;
            }

            openSettingsWindow = new SettingsWindow(host);
            openSettingsWindow.Closed += (_, _) => openSettingsWindow = null;
            openSettingsWindow.Show();
            openSettingsWindow.Activate();
        }

        using TrayIconController tray = new(
            host,
            openSettingsAction: OpenOrFocusSettings,
            exitAction: () => app.Shutdown());

        host.PetRightClicked += (x, y) => tray.ShowAtScreenPoint(x, y);

        singleInstance.CommandReceived += cmd =>
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                if (string.Equals(cmd, "summon", StringComparison.OrdinalIgnoreCase))
                {
                    host.SummonToCenter();
                }
                else
                {
                    OpenOrFocusSettings();
                }
            });
        };
        singleInstance.StartListening();

        host.Start();

        if (args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
        {
            OpenOrFocusSettings();
        }

        app.Run();
        logger.Info("DeskMate exited cleanly.");
    }
}
