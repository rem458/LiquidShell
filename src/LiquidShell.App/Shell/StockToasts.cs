using System.Runtime.InteropServices;
using System.Windows.Automation;
using LiquidShell.Core.Safety;
using LiquidShell.Native;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Shell;

/// <summary>Содержимое стандартного всплывающего уведомления.</summary>
/// <param name="Key">Меняется, когда на экране появляется другое уведомление.</param>
/// <param name="HasInput">В уведомлении есть поле ввода: заменить его нельзя.</param>
internal sealed record StockToast(string Key, string Sender, string Title, string Text, IReadOnlyList<string> Buttons, bool HasInput);

/// <summary>
/// Окно всплывающих уведомлений Windows. Пока показываем своё, оно ждёт за краем экрана:
/// его кнопки продолжают работать, поэтому щелчок открывает именно тот чат или письмо.
/// Каждое следующее уведомление Windows ставит на место сама и успела бы показать его на мгновение,
/// поэтому окно ещё и невидимо: об этом есть запись в журнале, и при выходе или сбое оно возвращается.
/// Создавать и использовать в потоке оболочки, кроме статических методов.
/// </summary>
internal sealed unsafe class StockToasts : IDisposable
{
    private const uint Cloaked = 0x8017;
    private const uint Uncloaked = 0x8018;
    private const string WindowClass = "Windows.UI.Core.CoreWindow";

    private static StockToasts? _current;

    private readonly Action<nint, bool> _changed;
    private readonly SessionJournal _journal;
    private readonly nint _hook;
    private NativeRect? _place;

    /// <param name="changed">Окно и показано ли оно.</param>
    public StockToasts(Action<nint, bool> changed, SessionJournal journal)
    {
        (_changed, _journal) = (changed, journal);
        _current = this;
        _hook = Win32.SetWinEventHook(Cloaked, Uncloaked, 0, &OnEvent, 0, 0, 0);

        // Окно остаётся от прежних уведомлений: прячем его заранее
        nint window = 0;
        while ((window = Win32.FindWindowEx(0, window, WindowClass, null)) != 0)
        {
            if (IsToast(window))
            {
                Conceal(window);
            }
        }
    }

    /// <summary>Возвращает видимость окнам уведомлений. Нужен и сторожу, поэтому ничего не ждёт.</summary>
    public static void RevealAll() => WindowFade.ShowAll(WindowClass, removeStyle: false);

    /// <summary>Делает окно невидимым до следующего уведомления: тогда оно не мелькнёт раньше нашего.</summary>
    public void Conceal(nint window)
    {
        _journal.RecordToasts();
        WindowFade.Hide(window);
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint kind, nint window, int item, int child, uint thread, uint time)
    {
        const int capacity = 64;
        var name = stackalloc char[capacity];
        if (item == 0 && window != 0 && new string(name, 0, Win32.GetClassName(window, name, capacity)) == WindowClass
            && string.Equals(WindowInspector.ProcessName(window), "ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            _current?._changed(window, kind == Uncloaked);
        }
    }

    /// <summary>Окно называет себя уведомлением: у других частей Windows в том же процессе названия иные.</summary>
    public static bool IsToast(nint window) =>
        WindowActions.Title(window) is "Новое уведомление" or "New notification";

    /// <summary>Уводит окно за край рабочего стола.</summary>
    public void Hide(nint window)
    {
        Conceal(window);
        if (Win32.GetWindowRect(window, out var place) && place.Left > OutsideX(place.Width))
        {
            _place = place;
            Move(window, OutsideX(place.Width), place.Top);
        }
    }

    /// <summary>Возвращает окно туда, куда его поставила Windows.</summary>
    public void Restore(nint window)
    {
        WindowFade.Show(window, removeStyle: false);
        if (_place is { } place)
        {
            _place = null;
            Move(window, place.Left, place.Top);
        }
    }

    /// <summary>
    /// Читает уведомление. Медленно, вызывать в фоне. Только что показанное окно ещё пустое,
    /// поэтому чтение можно повторить.
    /// </summary>
    /// <returns>null, если это не окно всплывающих уведомлений.</returns>
    public static StockToast? Read(nint window, int attempts)
    {
        for (var i = 1; ; i++)
        {
            if (Read(window) is { Title.Length: > 0 } toast)
            {
                return toast;
            }

            if (i >= attempts)
            {
                return null;
            }

            Thread.Sleep(30);
        }
    }

    private static StockToast? Read(nint window)
    {
        try
        {
            if (Find(window) is not { } view)
            {
                return null;
            }

            var (sender, title, text) = ("", "", new List<string>());
            var buttons = new List<string>();
            var hasInput = false;
            foreach (AutomationElement element in view.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                var info = element.Current;
                switch (info.AutomationId)
                {
                    case "SenderName":
                        sender = info.Name;
                        break;
                    case "Title" when title.Length == 0:
                        title = info.Name;
                        break;
                    case "VerbButton":
                        buttons.Add(info.Name);
                        break;
                    default:
                        hasInput |= info.ControlType == ControlType.Edit || info.ControlType == ControlType.ComboBox;
                        if (info.AutomationId == "MessageText" || (info.AutomationId == "Title" && title.Length > 0))
                        {
                            text.Add(info.Name);
                        }

                        break;
                }
            }

            return new StockToast(view.Current.Name, sender, title, string.Join("\n", text), buttons, hasInput);
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return null; // уведомление успело закрыться
        }
    }

    /// <summary>Нажимает кнопку уведомления или его само, если номер не указан. Медленно, вызывать в фоне.</summary>
    /// <returns>false, если уведомление уже закрылось.</returns>
    public static bool Press(nint window, string key, int? button)
    {
        try
        {
            if (Find(window) is not { } view || view.Current.Name != key)
            {
                return false;
            }

            var target = button is { } index
                ? view.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "VerbButton"))[index]
                : view;
            ((InvokePattern)target.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return true;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Убирает уведомление с экрана, оставляя его в центре уведомлений.</summary>
    public static void Dismiss(nint window)
    {
        try
        {
            var button = Find(window)?.FindFirst(
                TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "DismissButton"));
            (button?.GetCurrentPattern(InvokePattern.Pattern) as InvokePattern)?.Invoke();
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            // Уже закрылось само
        }
    }

    private static AutomationElement? Find(nint window)
    {
        // В центре уведомлений такие же карточки, но другая прокрутка
        var center = AutomationElement.FromHandle(window).FindFirst(
            TreeScope.Children, new PropertyCondition(AutomationElement.AutomationIdProperty, "ToastCenterScrollViewer"));
        return center?.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "FlexibleToastView"));
    }

    private static int OutsideX(int width)
    {
        const int virtualScreenLeft = 76;
        return Win32.GetSystemMetrics(virtualScreenLeft) - width - 200;
    }

    private static void Move(nint window, int x, int y)
    {
        const uint keepSizeOrderAndFocus = 0x0001 | 0x0004 | 0x0010;
        Win32.SetWindowPos(window, 0, x, y, 0, 0, keepSizeOrderAndFocus);
    }

    public void Dispose()
    {
        Win32.UnhookWinEvent(_hook);
        _current = null;
        RevealAll();
        _journal.ForgetToasts();
    }
}
