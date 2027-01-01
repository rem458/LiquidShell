using LiquidShell.App.Shell;
using LiquidShell.Core.Safety;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Safety;

/// <summary>Возвращает Windows в исходное состояние по журналу изменений.</summary>
internal static class SafeRevert
{
    /// <summary>
    /// Пользователь выходит из Windows, а при следующем входе программа запустится сама:
    /// скрывающийся режим панели задач остаётся, чтобы она не мелькала при входе.
    /// </summary>
    internal static bool LeavesTaskbar(JournalState state, bool sessionEnding) =>
        sessionEnding && state is { StartsWithWindows: true, Taskbar: not null, Damaged: false };

    /// <summary>Возвращает значки рабочего стола на места. При выходе из Windows не вызывается: Проводник уже закрыт.</summary>
    public static void ReturnIcons()
    {
        const int shuttingDown = 0x2000;
        if (Win32.GetSystemMetrics(shuttingDown) == 0)
        {
            IconKeeper.ReturnAfterExit(AppPaths.Icons, Log.Write);
        }
    }

    /// <param name="forceTaskbar">
    /// Показать панель задач, даже если в журнале о ней нет записи.
    /// Используется при нажатии горячей клавиши.
    /// </param>
    /// <param name="keepTaskbar">
    /// Программа запускается и сразу скроет панель задач снова: показывать её на мгновение
    /// незачем. Запись о прежнем состоянии остаётся в журнале.
    /// </param>
    /// <returns>true, если всё возвращено и журнал очищен.</returns>
    public static bool Run(string journalPath, bool forceTaskbar = false, bool keepTaskbar = false)
    {
        // Откат может начаться одновременно из двух процессов
        using var gate = new Mutex(false, @"Local\LiquidShell.Revert");
        try
        {
            gate.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // Предыдущий владелец завершился аварийно: продолжаем откат за него
        }

        try
        {
            var state = SessionJournal.Read(journalPath);
            const int shuttingDown = 0x2000;
            var signingOut = !forceTaskbar && LeavesTaskbar(state, Win32.GetSystemMetrics(shuttingDown) != 0);
            keepTaskbar &= !forceTaskbar && !state.Damaged;
            if (state.IsEmpty && !forceTaskbar)
            {
                return true;
            }

            if (state.Damaged)
            {
                Log.Write("Журнал повреждён, сбрасываю оформление всех окон");
                DwmStyler.ResetAll();
            }

            foreach (var window in state.Windows)
            {
                if (!DwmStyler.Reset(window))
                {
                    Log.Write($"Не удалось сбросить оформление окна 0x{window.Handle:X}");
                }
            }

            if (state.SnapReplaced || state.Damaged)
            {
                WindowSnap.Restore();
            }

            if (state.CursorsReplaced || state.Damaged)
            {
                CursorTheme.Restore();
            }

            if (state.ToastsHidden || state.Damaged)
            {
                StockToasts.RevealAll();
            }

            if (state.QuietStarted && !Notifications.SetDoNotDisturb(false))
            {
                Log.Write("Не удалось выключить «Не беспокоить»");
            }

            if (state.MutedMicrophones is { Count: > 0 } microphones)
            {
                try
                {
                    AudioService.UnmuteMicrophones(microphones);
                }
                catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidCastException)
                {
                    Log.Write($"Не удалось включить микрофон: {error.Message}");
                }
            }

            if (keepTaskbar || signingOut)
            {
                if (signingOut)
                {
                    TaskbarController.Restore(null); // выход из системы могут отменить: панель должна быть доступна
                }

                new SessionJournal(journalPath).Clear(state with { Windows = [], SnapReplaced = false, CursorsReplaced = false, QuietStarted = false, ToastsHidden = false, MutedMicrophones = [] });
                return true;
            }

            // При перезапуске и выходе из Windows обои остаются: программа скоро вернётся и продолжит их менять
            if (state.Wallpaper is { Original: not null } wallpaper && !DesktopWallpaper.Restore(wallpaper))
            {
                Log.Write("Не удалось вернуть обои");
            }

            var taskbarReady = true;
            if (state.Taskbar is not null || state.Damaged || forceTaskbar)
            {
                taskbarReady = TaskbarController.Restore(state.Taskbar);
            }

            if (!taskbarReady)
            {
                Log.Write("Панель задач пока недоступна, журнал сохранён");
                return false;
            }

            new SessionJournal(journalPath).Clear();
            Log.Write($"Откат выполнен, окон: {state.Windows.Count}");
            return true;
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }
}
