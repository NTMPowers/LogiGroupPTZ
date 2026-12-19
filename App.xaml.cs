using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LogiGroupPTZ.Models;
using LogiGroupPTZ.Services;
using LogiGroupPTZ.Views;
using Microsoft.Win32;

namespace LogiGroupPTZ;

public partial class App : Application
{
    private SingleInstancePipe? _pipe;
    private System.Threading.Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string[] args = e.Args;
        bool hasAction = CliHandler.HasActionArguments(args);
        bool headless = args.Any(a => a.Equals("--headless", StringComparison.OrdinalIgnoreCase));
        bool minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _ownsInstanceMutex = SingleInstancePipe.TryAcquireSingleInstance(out _instanceMutex);
        if (!_ownsInstanceMutex)
        {
            // Another instance is running: hand the launch (with its arguments) to it.
            // With no arguments it shows its window; this process then exits.
            if (SingleInstancePipe.TryForwardToRunningInstance(args, out var forwardedResult))
            {
                if (forwardedResult != null && !string.IsNullOrWhiteSpace(forwardedResult.Message))
                {
                    CliHandler.AttachParentConsoleIfAvailable();
                    Console.WriteLine(forwardedResult.Message);
                }
                Shutdown(forwardedResult?.ExitCode ?? 0);
                return;
            }

            // The running instance may have exited in the meantime; take over if free.
            try { _ownsInstanceMutex = _instanceMutex!.WaitOne(0); }
            catch (System.Threading.AbandonedMutexException) { _ownsInstanceMutex = true; }
            catch { _ownsInstanceMutex = false; }
            if (!_ownsInstanceMutex)
            {
                Shutdown(0);
                return;
            }
        }

        AppConfig config = ConfigService.Load();

        if (hasAction && (headless || !minimized))
        {
            bool onlyMinimized = args.Length == 1 && minimized;
            if (!onlyMinimized)
            {
                CliHandler.AttachParentConsoleIfAvailable();
                CliResult res = await CliHandler.ExecuteStandaloneAsync(args, config);
                if (!string.IsNullOrWhiteSpace(res.Message))
                    Console.WriteLine(res.Message);
                Shutdown(res.ExitCode);
                return;
            }
        }

        ApplyTheme(config.Theme);

        _pipe = new SingleInstancePipe();
        var mainWindow = new MainWindow(config, startMinimized: minimized);
        _pipe.StartServer(async cmdArgs =>
            await (await mainWindow.Dispatcher.InvokeAsync(() => mainWindow.HandleExternalCliAsync(cmdArgs)).Task));

        MainWindow = mainWindow;
        if (!minimized)
        {
            mainWindow.Show();
        }
    }

    public static void ApplyTheme(string theme)
    {
        Current.ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System
        };

        bool isDark = theme == "Dark" || (theme != "Light" && IsSystemDarkTheme());
        Current.Resources["AppTextBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(243, 243, 243) : Color.FromRgb(26, 26, 26));
        Current.Resources["AppMutedBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(155, 155, 155) : Color.FromRgb(110, 110, 110));
        Current.Resources["AppInputBgBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(42, 42, 42) : Color.FromRgb(255, 255, 255));
        Current.Resources["AppBorderBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(75, 75, 75) : Color.FromRgb(205, 205, 205));
        Current.Resources["AppCardBgBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(38, 38, 38) : Color.FromRgb(244, 244, 244));
        Current.Resources["AppAccentBrush"] = new SolidColorBrush(Color.FromRgb(0, 120, 212));
    }

    private static bool IsSystemDarkTheme()
    {
        try
        {
            object? v = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return v is int i && i == 0;
        }
        catch { return false; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipe?.Dispose();
        if (_ownsInstanceMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
