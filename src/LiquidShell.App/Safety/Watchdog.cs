using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Safety;

/// <summary>Имена событий, которыми обмениваются основной процесс и сторож.</summary>
internal static class WatchdogSignals
{
    /// <summary>Сторож запущен, горячая клавиша работает.</summary>
    public static string Ready(int processId) => $@"Local\LiquidShell.{processId}.Ready";

    /// <summary>Сторож запущен, но сочетание клавиш занято другой программой.</summary>
    public static string HotkeyBusy(int processId) => $@"Local\LiquidShell.{processId}.HotkeyBusy";

    /// <summary>Просьба основному процессу завершиться.</summary>
    public static string Stop(int processId) => $@"Local\LiquidShell.{processId}.Stop";
}

/// <summary>
/// Второй процесс программы. Ждёт завершения основного и нажатия
/// Ctrl+Alt+Shift+R, после чего возвращает Windows в исходное состояние.
/// Работает, даже если основной процесс завис или аварийно закрыт.
/// </summary>
internal static class Watchdog
{
    public const string Argument = "--watchdog";

    /// <summary>Параметр, с которым сторож запускает программу после сбоя.</summary>
    public const string RestartArgument = "--restarted";

    /// <summary>Параметр, с которым программа запускается после смены языка: снова откроются настройки.</summary>
    public const string LanguageArgument = "--language";

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

    public static int Run(string[] args)
    {
        if (args.Length != 3
            || !int.TryParse(args[1], CultureInfo.InvariantCulture, out var processId)
            || !long.TryParse(args[2], CultureInfo.InvariantCulture, out var startTicks))
        {
            return 2;
        }

        string? restart = null;
        using var process = FindProcess(processId, startTicks);
        if (process is not null)
        {
            restart = Watch(process) ? null : RestartWith(process, new DateTime(startTicks));
        }

        // Проводник может перезапускаться: даём панели задач время появиться
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (SafeRevert.Run(AppPaths.Journal))
            {
                if (restart is not null)
                {
                    Restart(restart);
                }
                else
                {
                    SafeRevert.ReturnIcons();
                }

                return 0;
            }

            Thread.Sleep(1000);
        }

        return 1;
    }

    /// <summary>Отвечает, нужно ли запустить программу снова: она попросила об этом сама или закрылась из-за ошибки.</summary>
    /// <returns>Параметр запуска или null, если запускать не нужно.</returns>
    private static string? RestartWith(Process process, DateTime started)
    {
        const int shuttingDown = 0x2000;
        try
        {
            process.WaitForExit();
            var code = process.ExitCode;
            if (Win32.GetSystemMetrics(shuttingDown) != 0)
            {
                return null;
            }

            if (code == RestartPolicy.AgainCode)
            {
                return LanguageArgument;
            }

            if (!RestartPolicy.IsCrash(code))
            {
                return null;
            }

            Log.Write($"Программа закрылась из-за ошибки 0x{code:X8}");
            return new SettingsStore(AppPaths.Settings).Load().Shell.RestartAfterCrash
                && new RestartPolicy(AppPaths.Restarts).Allow(code, DateTime.Now - started, DateTime.Now) ? RestartArgument : null;
        }
        catch (Exception error)
        {
            Log.Write($"Не удалось узнать, почему закрылась программа: {error.Message}");
            return null; // откат важнее перезапуска
        }
    }

    private static void Restart(string argument)
    {
        Log.Write("Запускаю программу снова");
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argument) { UseShellExecute = false })?.Dispose();
        }
        catch (Win32Exception error)
        {
            Log.Write($"Не удалось запустить программу снова: {error.Message}");
        }
    }

    /// <returns>true, если программу закрыл пользователь горячей клавишей.</returns>
    private static bool Watch(Process process)
    {
        HotkeyLoop loop;
        try
        {
            loop = new HotkeyLoop();
        }
        catch (Win32Exception error)
        {
            Log.Write($"Сочетание Ctrl+Alt+Shift+R занято: {error.Message}");
            Signal(WatchdogSignals.HotkeyBusy(process.Id));
            process.WaitForExit();
            return false;
        }

        using (loop)
        {
            Signal(WatchdogSignals.Ready(process.Id));
            if (loop.Wait(process.SafeHandle) == HotkeyLoopResult.HotkeyPressed)
            {
                Log.Write("Нажато Ctrl+Alt+Shift+R");
                StopProcess(process);
                SafeRevert.Run(AppPaths.Journal, forceTaskbar: true);
                return true;
            }
        }

        return false;
    }

    /// <summary>Просит основной процесс завершиться, а если он завис — завершает принудительно.</summary>
    private static void StopProcess(Process process)
    {
        Signal(WatchdogSignals.Stop(process.Id));
        if (process.WaitForExit(StopTimeout))
        {
            return;
        }

        Log.Write("Основной процесс не отвечает, завершаю принудительно");
        try
        {
            process.Kill();
            process.WaitForExit(StopTimeout);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            Log.Write($"Не удалось завершить основной процесс: {error.Message}");
        }
    }

    private static Process? FindProcess(int processId, long startTicks)
    {
        try
        {
            var process = Process.GetProcessById(processId);
            if (process.StartTime.Ticks == startTicks)
            {
                return process;
            }

            process.Dispose(); // номер уже достался другому процессу
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            // Основной процесс успел завершиться
        }

        return null;
    }

    private static void Signal(string name)
    {
        if (EventWaitHandle.TryOpenExisting(name, out var handle))
        {
            using (handle)
            {
                handle.Set();
            }
        }
    }
}
