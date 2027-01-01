using System.Diagnostics;
using System.IO;
using System.Windows;
using LiquidShell.App.Safety;
using LiquidShell.App.Settings;
using LiquidShell.App.Setup;
using LiquidShell.App.Shell;
using LiquidShell.App.WindowStyling;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;

namespace LiquidShell.App;

internal static class Program
{
    private const string Title = "LiquidShell";

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Необработанная ошибка: {e.ExceptionObject}");

        if (args.Length > 0 && args[0] == Watchdog.Argument)
        {
            return Watchdog.Run(args);
        }

        var store = new SettingsStore(AppPaths.Settings);
        var settings = store.Load();
        Lang.Use(settings.Language); // раньше любых надписей
        if (args.Length == 2 && args[0] == Autostart.SwitchArgument)
        {
            return SwitchAutostart(args[1] == "on");
        }

        if (args.Contains(Updater.Argument))
        {
            return RunUpdate();
        }

        if (args.Contains(Installer.RemoveArgument) || args.Contains(Installer.InstallArgument) || NeedsSetup(args))
        {
            return RunSetup(args);
        }

        using var single = new Mutex(true, AppPaths.InstanceName, out var isFirst);
        using var opened = new EventWaitHandle(false, EventResetMode.AutoReset, AppPaths.InstanceName + ".Settings");
        if (!isFirst)
        {
            if (!args.Contains(Autostart.Argument))
            {
                opened.Set(); // ярлык нажали второй раз: работающая программа покажет настройки
            }

            return 0;
        }

        // Прошлый запуск мог закончиться сбоем: сначала возвращаем систему в исходное состояние.
        // Панель задач, которую сейчас снова скроем, при этом не показываем
        SafeRevert.Run(AppPaths.Journal, keepTaskbar: settings.Shell.HideTaskbar);
        var journal = SessionJournal.Resume(AppPaths.Journal);

        // При входе в Windows панель задач нужно спрятать раньше, чем её увидят
        var guard = args.Contains(Autostart.Argument) && settings.Shell.HideTaskbar
            ? new TaskbarGuard(journal, Log.Write)
            : null;

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        void Quit() => application.Dispatcher.BeginInvoke(() => application.Shutdown());
        using var watchdog = new WatchdogClient(Quit);

        switch (watchdog.Start(TimeSpan.FromSeconds(10)))
        {
            case WatchdogStatus.Failed:
                guard?.Dispose();
                SafeRevert.Run(AppPaths.Journal);
                MessageBox.Show(
                    Tr("Не удалось запустить защиту, которая возвращает Windows в исходное состояние. Программа будет закрыта."),
                    Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;

            case WatchdogStatus.HotkeyBusy:
                MessageBox.Show(
                    Tr("Сочетание Ctrl+Alt+Shift+R занято другой программой. Откат при сбое работает, но вызвать его с клавиатуры не получится."),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }

        var (failed, again) = (false, false);
        RegisteredWaitHandle? opening = null;
        try
        {
            using var shell = new ShellController(settings, journal, store.Save, Log.Write, ownsDesktop: true)
            {
                ThemeMemory = AppPaths.ThemeTime, AgendaFile = AppPaths.Agenda, NotesFile = AppPaths.Notes, WindowSetsFile = AppPaths.WindowSets,
                IconsFile = AppPaths.Icons, StartedByUser = !args.Contains(Autostart.Argument),
                Updates = new Updater(Updater.Repository, AppPaths.Update, typeof(Program).Assembly.GetName().Version!),
            };
            using var styling = new WindowStyleService(settings.Windows, journal, Log.Write);
            Connect(shell, styling, settings.Windows);

            SettingsWindow? window = null;
            shell.QuitRequested += Quit;
            shell.Host.Failed += () => failed = true;
            shell.TaskbarNeeded += () => guard?.Dispose();
            shell.SettingsRequested += () => application.Dispatcher.BeginInvoke(() =>
            {
                if (window is null)
                {
                    window = new SettingsWindow(shell, Quit);
                    window.Closed += (_, _) => window = null;
                    window.Show();
                }

                window.WindowState = WindowState.Normal;
                window.Activate();
            });

            shell.Start();
            opening = ThreadPool.RegisterWaitForSingleObject(
                opened, (_, _) => shell.Host.Post(shell.OpenSettings), null, Timeout.Infinite, executeOnlyOnce: false);
            shell.Host.Post(() =>
            {
                Updater.ReportStarted(); // поток оболочки построил панели и отвечает
                if (shell.Updates!.BadVersion() is { } bad && DateTime.UtcNow - File.GetLastWriteTimeUtc(shell.Updates.BadVersionFile) < TimeSpan.FromMinutes(5))
                {
                    shell.Notice.Show(Tr("Обновление"), Trf($"Версия {bad} не запустилась, поэтому вернулась прежняя."));
                }
            });
            styling.Announce();
            if (args.Contains(Watchdog.RestartArgument))
            {
                shell.Host.Post(() => shell.Notice.Show("LiquidShell", Tr("Программа закрылась из-за ошибки и запущена снова. Подробности — в журнале: Настройки, «О программе».")));
            }

            if (args.Contains(Watchdog.LanguageArgument))
            {
                shell.Host.Post(shell.OpenSettings);
            }

            Task.Run(() => CheckAutostart(journal));
            application.Run();
            again = shell.RestartRequested;
        }
        finally
        {
            opening?.Unregister(null);
            guard?.Dispose();
            SafeRevert.Run(AppPaths.Journal);
            if (!failed && !again)
            {
                SafeRevert.ReturnIcons(); // после сбоя это сделает сторож, если не запустит программу снова
            }
        }

        return failed ? RestartPolicy.FailedCode : again ? RestartPolicy.AgainCode : 0;
    }

    /// <summary>Скачанный файл открывает окно установки, установленный — саму программу.</summary>
    private static bool NeedsSetup(string[] args) =>
        args.Length == 0 && AppPaths.IsDefault && Autostart.IsSingleFile
        && !string.Equals(Environment.ProcessPath, Autostart.InstalledPath, StringComparison.OrdinalIgnoreCase);

    private static int RunSetup(string[] args)
    {
        using var single = new Mutex(true, @"Local\LiquidShell.Setup", out var isFirst);
        if (!isFirst)
        {
            return 0; // окно установки уже открыто
        }

        if (Environment.OSVersion.Version.Build < 22000)
        {
            MessageBox.Show(Tr("Для LiquidShell нужна Windows 11."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }

        var installer = new Installer(SetupPlace.User, Environment.ProcessPath!);
        var removes = args.Contains(Installer.RemoveArgument);
        if (args.Contains(Installer.QuietArgument))
        {
            return RunQuietly(installer, removes);
        }

        var window = new SetupWindow(installer, removes ? SetupKind.Remove
            : args.Contains(Installer.InstallArgument) ? SetupKind.Fresh // все шаги с выбором, даже если программа уже стоит
            : SetupWindow.KindOf(installer));
        new Application().Run(window);
        if (window.RunsPortable)
        {
            // Приложение WPF в процессе может быть только одно, поэтому программа запускается заново
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Installer.PortableArgument) { UseShellExecute = false })?.Dispose();
        }

        return 0;
    }

    /// <summary>Скачанная версия ставит саму себя и проверяет, что заработала.</summary>
    private static int RunUpdate()
    {
        using var single = new Mutex(true, @"Local\LiquidShell.Setup", out var isFirst);
        if (!isFirst)
        {
            return 0;
        }

        try
        {
            var installer = new Installer(SetupPlace.User, Environment.ProcessPath!);
            var works = Updater.Apply(
                installer, Path.Combine(AppPaths.Update, "bad-version.txt"),
                () => Process.Start(new ProcessStartInfo(installer.Place.Program) { UseShellExecute = false }), TimeSpan.FromSeconds(60));
            Log.Write(works ? $"Установлена версия {installer.Current}" : "Обновление отменено");
            return works ? 0 : 1;
        }
        catch (Exception error)
        {
            Log.Write($"Обновление: {error}");
            return 1;
        }
    }

    private static int RunQuietly(Installer installer, bool removes)
    {
        try
        {
            if (removes)
            {
                installer.Remove(withData: false);
            }
            else
            {
                installer.Install(null, null, _ => { });
                installer.Launch();
            }

            return 0;
        }
        catch (Exception error)
        {
            Log.Write($"Установка: {error}");
            return 1;
        }
    }

    /// <summary>Узнаёт, включён ли запуск вместе с Windows.</summary>
    private static void CheckAutostart(SessionJournal journal)
    {
        try
        {
            journal.RecordAutostart(Autostart.IsEnabled);
        }
        catch (Exception error)
        {
            Log.Write($"Не удалось проверить запуск вместе с Windows: {error.Message}");
        }
    }

    private static int SwitchAutostart(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Autostart.Enable();
            }
            else
            {
                Autostart.Disable();
            }

            Log.Write($"Запуск вместе с Windows: {(enabled ? "включён" : "выключен")}");
            return 0;
        }
        catch (Exception error)
        {
            Log.Write($"Не удалось изменить запуск вместе с Windows: {error.Message}");
            return 1;
        }
    }

    /// <summary>Передаёт оболочке события окон, а службе окон — новые настройки.</summary>
    private static void Connect(ShellController shell, WindowStyleService styling, WindowStyleSettings windows)
    {
        styling.FullscreenChanged += monitor => shell.Host.Post(() =>
        {
            const uint primary = 1;
            shell.SetFullscreen(monitor != 0 && monitor == Win32.MonitorFromPoint(default, primary));
        });
        styling.ActiveChanged += active => shell.Host.Post(() => shell.SetActiveWindow(active));
        styling.WindowChanged += (change, window) => shell.Host.Post(() =>
        {
            shell.Effects.OnChanged(change, window);
            if (change == LiquidShell.Native.Windows.WindowChange.Shown)
            {
                shell.OnWindowShown(window);
            }
        });
        styling.WindowsChanged += () => shell.Host.Post(shell.Apps.Refresh);
        styling.DragChanged += (window, started) => shell.Host.Post(() =>
        {
            if (started)
            {
                shell.Snap.Begin(window);
            }
            else
            {
                shell.Snap.End(window);
            }
        });
        shell.SettingsApplied += settings =>
        {
            if (settings.Windows != windows)
            {
                windows = settings.Windows;
                styling.Update(windows);
            }
        };
    }
}
