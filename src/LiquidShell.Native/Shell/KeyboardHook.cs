using System.Runtime.InteropServices;
using LiquidShell.Native.Windows;

namespace LiquidShell.Native.Shell;

/// <summary>Действие в переключателе программ, пока удерживается Alt.</summary>
public enum SwitchCommand
{
    Next,
    Previous,
    NextWindow,
    PreviousWindow,

    /// <summary>Закрыть выбранное окно, не переходя к нему.</summary>
    Close,

    /// <summary>Закрыть все окна выбранной программы.</summary>
    CloseApp,

    /// <summary>Свернуть выбранную программу.</summary>
    Minimize,

    /// <summary>Alt отпущен: перейти к выбранному.</summary>
    Commit,
    Cancel,

    /// <summary>Перейти к программе по номеру: к этому значению прибавляется номер от 0 до 8.</summary>
    FirstApp = 100,
}

/// <summary>Клавиша громкости.</summary>
public enum VolumeKey
{
    Mute,
    Down,
    Up,
}

/// <summary>Какие сочетания забирать у Windows.</summary>
public readonly record struct KeyboardOptions(
    bool WindowsKey = false, bool QuickSettings = false, bool Switcher = false, bool Clipboard = false,
    bool Notifications = false, bool Volume = false, bool Overview = false, bool QuickLook = false,
    bool ColorPicker = false, bool DockKeys = false, bool Search = false, bool Notes = false, bool Record = false);

/// <summary>Что делать с перехваченными клавишами. Всё вызывается в потоке перехвата и должно вернуться сразу.</summary>
/// <param name="WindowsTapped">Клавиша Windows нажата и отпущена без других клавиш.</param>
/// <param name="Screenshot">
/// Print Screen или Win+Shift+S. Программа для снимков получит нажатие только после возврата,
/// поэтому панели успевают стать видимыми.
/// </param>
/// <param name="QuickSettings">Win+A. false — оставить нажатие Windows.</param>
/// <param name="Clipboard">Win+V. false — оставить нажатие Windows.</param>
/// <param name="Notifications">Win+N. false — оставить нажатие Windows.</param>
/// <param name="Volume">Клавиши громкости. false — оставить нажатие Windows.</param>
/// <param name="Overview">Win+Tab. false — оставить нажатие Windows.</param>
/// <param name="QuickLook">
/// Пробел в списке файлов Проводника, а пока просмотр открыт — пробел или Esc. false — оставить нажатие Проводнику.
/// </param>
/// <param name="CapsLock">Нажат Caps Lock. Новое состояние видно чуть позже.</param>
/// <param name="LayoutKeys">Отпущена клавиша, которой обычно переключают раскладку.</param>
/// <param name="ColorPicker">Win+Shift+C. false — оставить нажатие Windows.</param>
/// <param name="DockKey">Win+1…9, номер от 1. false — оставить нажатие Windows.</param>
/// <param name="Search">Win+S или Win+Q. false — оставить нажатие Windows.</param>
/// <param name="Notes">Win+Shift+N. false — оставить нажатие Windows.</param>
/// <param name="Record">Win+Shift+R. false — оставить нажатие Windows.</param>
/// <param name="Closing">Нажато Alt+F4: активное окно, скорее всего, сейчас закроется.</param>
/// <param name="Switch">Alt+Tab. false — оставить нажатие Windows: оболочка сейчас не отвечает.</param>
public sealed record KeyboardActions(
    Action WindowsTapped, Action Screenshot, Func<bool> QuickSettings, Func<SwitchCommand, bool> Switch,
    Func<bool> Clipboard, Func<bool> Notifications, Func<VolumeKey, bool> Volume, Func<bool> Overview,
    Func<bool> QuickLook, Action? Closing = null, Action? CapsLock = null, Action? LayoutKeys = null,
    Func<bool>? ColorPicker = null, Func<int, bool>? DockKey = null, Func<bool>? Search = null,
    Func<bool>? Notes = null, Func<bool>? Record = null);

/// <summary>
/// Перехватывает клавишу Windows, Win+A, Win+S, Win+V, Win+N, Win+Tab, Win+1…9, Alt+Tab, громкость и пробел в Проводнике. Остальные сочетания работают как обычно.
/// Живёт в собственном потоке: пока обработчик не ответит, Windows задерживает ввод
/// всем программам, поэтому здесь нет никакой работы. Если процесс завершится,
/// Windows снимет перехват сама и вернёт стандартное поведение.
/// </summary>
public sealed unsafe partial class KeyboardHook : IDisposable
{
    private const int KeyboardLowLevel = 13;
    private const uint AltIsDown = 0x20;
    private const uint Tab = 0x09;
    private const uint LeftWindows = 0x5B;
    private const uint RightWindows = 0x5C;
    private const uint Apply = 0x8001;
    private const byte Unassigned = 0xE8; // код без назначения: отменяет «Пуск» после Windows и меню окна после Alt

    private static KeyboardHook? _current;

    private readonly KeyboardActions _actions;
    private readonly Thread _thread;
    private readonly bool[] _swallowed = new bool[256]; // отпускание должно пропасть вместе с нажатием
    private uint _threadId;
    private bool _alone;
    private bool _altSeen; // Alt нажат при нас, и Windows ещё не открыла свой переключатель
    private uint _typedAt;
    private volatile bool _previewing;
    private volatile bool _switching;
    private volatile KeyboardSelection? _selection = new(default);

    public KeyboardHook(KeyboardActions actions)
    {
        _actions = actions;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Перехват клавиш", Priority = ThreadPriority.Highest };
        _thread.Start();
        ready.Wait();
    }

    /// <summary>Выбирает, что перехватывать. null снимает перехват целиком: так он не мешает играм.</summary>
    public void Enable(KeyboardOptions? options)
    {
        _selection = options is { } known ? new KeyboardSelection(known) : null;
        PostThreadMessage(_threadId, Apply, 0, 0);
    }

    private KeyboardOptions Options => _selection?.Options ?? default;

    /// <summary>Открыт ли быстрый просмотр: тогда Esc и пробел закрывают его, где бы ни был фокус.</summary>
    public void SetPreviewing(bool previewing) => _previewing = previewing;

    /// <summary>Выбор закончен мышью: отпускание Alt больше ничего не значит.</summary>
    public void EndSwitch() => _switching = false;

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        _current = this;
        var hook = SetWindowsHookEx(KeyboardLowLevel, &OnKey, 0, 0);
        Win32.PeekMessage(out _, 0, 0, 0, 0); // создаёт очередь, иначе просьба завершиться потеряется
        ready.Set();
        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            if (message.Id != Apply)
            {
                continue;
            }

            if (_selection is null && hook != 0)
            {
                UnhookWindowsHookEx(hook);
                hook = 0;
                _switching = _alone = _altSeen = false;
                Array.Clear(_swallowed);
            }
            else if (_selection is not null && hook == 0)
            {
                hook = SetWindowsHookEx(KeyboardLowLevel, &OnKey, 0, 0);
            }
        }

        if (hook != 0)
        {
            UnhookWindowsHookEx(hook);
        }

        _current = null;
    }

    [UnmanagedCallersOnly]
    private static nint OnKey(int code, nuint message, KeyInfo* info)
    {
        if (code == 0 && _current is { } hook)
        {
            var isDown = message is 0x100 or 0x104;
            if (isDown && IsScreenshot(info->Key))
            {
                hook._actions.Screenshot();
            }

            const uint f4 = 0x73;
            if (isDown && info->Key == f4 && (info->Flags & AltIsDown) != 0)
            {
                hook._actions.Closing?.Invoke();
            }

            const uint capsLock = 0x14;
            if (!isDown && info->Key == capsLock)
            {
                hook._actions.CapsLock?.Invoke();
            }
            else if (!isDown && info->Key is (>= 0x10 and <= 0x12) or (>= 0xA0 and <= 0xA5) or LeftWindows or RightWindows)
            {
                hook._actions.LayoutKeys?.Invoke();
            }

            if (info->Extra != Keyboard.Signature && hook.Handle(info->Key & 0xFF, isDown, (info->Flags & AltIsDown) != 0))
            {
                return 1;
            }
        }

        return CallNextHookEx(0, code, message, (nint)info);
    }

    /// <returns>true, если нажатие не должно дойти до программ.</returns>
    private bool Handle(uint key, bool isDown, bool alt)
    {
        if (!isDown && _swallowed[key])
        {
            _swallowed[key] = false;
            return true;
        }

        if (isDown && (ChangeVolume(key) || (_switching ? ContinueSwitch(key, alt) : StartSwitch(key, alt) || RunShortcut(key, alt) || Preview(key, alt))))
        {
            _swallowed[key] = true;
            return true;
        }

        if (key is Keyboard.Alt or 0xA4 or 0xA5)
        {
            _altSeen = isDown;
            if (!isDown && _switching)
            {
                _switching = false;
                _actions.Switch(SwitchCommand.Commit); // само отпускание программа получит
            }
        }

        TrackWindowsKey(key, isDown);
        return false;
    }

    private bool StartSwitch(uint key, bool alt)
    {
        if (key != Tab || !alt)
        {
            return false;
        }

        // Нажатия в играх с правами администратора до нас не доходят, и первым открывается переключатель Windows.
        // Он забирает фокус, и следующий Tab мы уже видим, но второй переключатель поверх первого не нужен:
        // до отпускания Alt всё остаётся Windows. Ctrl+Alt+Tab — запасной путь к стандартному
        if (!_altSeen || !Options.Switcher || IsHeld(Keyboard.Control) || WindowInspector.IsTaskSwitcher(Win32.GetForegroundWindow())
            || !_actions.Switch(IsHeld(Keyboard.Shift) ? SwitchCommand.Previous : SwitchCommand.Next))
        {
            _altSeen = false;
            return false;
        }

        _switching = true;
        Cover();
        return true;
    }

    private bool ContinueSwitch(uint key, bool alt)
    {
        if (!alt)
        {
            // Отпускание Alt прошло мимо: его забрал экран блокировки или запрос прав
            if (key is Keyboard.Alt or 0xA4 or 0xA5)
            {
                return false;
            }

            _switching = false;
            _actions.Switch(SwitchCommand.Cancel);
            return false;
        }

        SwitchCommand? command = key switch
        {
            Tab when IsHeld(Keyboard.Shift) => SwitchCommand.Previous,
            Tab or 0x27 => SwitchCommand.Next,
            0x25 => SwitchCommand.Previous,
            0x28 or 0xC0 => SwitchCommand.NextWindow, // вниз или клавиша над Tab
            0x26 => SwitchCommand.PreviousWindow,
            0x0D or 0x20 => SwitchCommand.Commit,
            0x1B => SwitchCommand.Cancel,
            0x2E => SwitchCommand.Close, // Delete
            'Q' => SwitchCommand.CloseApp,
            'H' => SwitchCommand.Minimize,
            >= '1' and <= '9' => SwitchCommand.FirstApp + (int)(key - '1'),
            >= 0x61 and <= 0x69 => SwitchCommand.FirstApp + (int)(key - 0x61), // цифры справа
            _ => null,
        };
        if (command is { } known)
        {
            if (_swallowed[key] && known is SwitchCommand.Close or SwitchCommand.CloseApp or SwitchCommand.Minimize)
            {
                return true; // удержание не должно закрывать окна одно за другим
            }

            _switching = known is not (SwitchCommand.Commit or SwitchCommand.Cancel);
            _actions.Switch(known);
            return true;
        }

        // Буква вместе с Alt открыла бы меню программы, которая ждёт за панелью. Громкость и Shift не трогаем
        return key is 0x08 or (>= 0x21 and <= 0x2B) or (>= 0x2D and <= 0x5A) or (>= 0x60 and <= 0x7B) or (>= 0xBA and <= 0xE2);
    }

    private bool ChangeVolume(uint key)
    {
        const uint mute = 0xAD;
        if (key is < mute or > 0xAF || !Options.Volume)
        {
            return false;
        }

        // Удержание меняет громкость дальше, но звук включает и выключает один раз
        return (key == mute && _swallowed[key]) || _actions.Volume((VolumeKey)(key - mute));
    }

    /// <summary>Win вместе с буквой.</summary>
    private bool RunShortcut(uint key, bool alt)
    {
        var options = Options;
        var shift = IsHeld(Keyboard.Shift);
        var action = shift ? key switch
        {
            'C' when options.ColorPicker => _actions.ColorPicker,
            'N' when options.Notes => _actions.Notes,
            'R' when options.Record => _actions.Record,
            _ => null,
        } : key switch
        {
            'A' when options.QuickSettings => _actions.QuickSettings,
            'S' or 'Q' when options.Search => _actions.Search,
            'V' when options.Clipboard => _actions.Clipboard,
            'N' when options.Notifications => _actions.Notifications,
            Tab when options.Overview => _actions.Overview,
            >= '1' and <= '9' when options.DockKeys && _actions.DockKey is { } press => () => press((int)(key - '0')),
            _ => null,
        };
        if (action is null || alt || !IsWindowsHeld() || IsHeld(Keyboard.Control))
        {
            return false;
        }

        if (!_swallowed[key]) // удержание не должно открывать и закрывать панель по кругу
        {
            if (!action())
            {
                return false;
            }

            _alone = false;
            Cover();
        }

        return true;
    }

    /// <summary>Быстрый просмотр выбранного файла.</summary>
    private bool Preview(uint key, bool alt)
    {
        const uint space = 0x20;
        const uint escape = 0x1B;
        const uint pause = 1000; // мс: пробел внутри имени, которое набирают для поиска файла, не открывает просмотр
        var now = (uint)Environment.TickCount;
        if (key != space && !(key == escape && _previewing))
        {
            if (key is >= 0x30 and <= 0x5A or >= 0xBA and <= 0xE2)
            {
                _typedAt = now;
            }

            return false;
        }

        if (!Options.QuickLook || alt || IsHeld(Keyboard.Control) || IsHeld(Keyboard.Shift) || IsWindowsHeld()
            || (!_previewing && (now - _typedAt < pause || !FileSelection.IsListFocused())))
        {
            return false;
        }

        return _swallowed[key] || _actions.QuickLook(); // удержание не открывает и не закрывает по кругу
    }

    private void TrackWindowsKey(uint key, bool isDown)
    {
        if (key is not (LeftWindows or RightWindows))
        {
            _alone &= !isDown;
        }
        else if (isDown)
        {
            _alone = Options.WindowsKey;
        }
        else if (_alone)
        {
            _alone = false;
            Cover();
            _actions.WindowsTapped();
        }
    }

    /// <summary>Вставляет нажатие без назначения, чтобы Windows не сочла Alt или Windows нажатыми отдельно.</summary>
    private static void Cover()
    {
        Keyboard.SendKey(Unassigned, 0, 0, Keyboard.Signature);
        Keyboard.SendKey(Unassigned, 0, 2, Keyboard.Signature);
    }

    private static bool IsScreenshot(uint key)
    {
        const uint printScreen = 0x2C;
        return key == printScreen || (key == 'S' && IsHeld(Keyboard.Shift) && IsWindowsHeld());
    }

    private static bool IsWindowsHeld() => IsHeld((int)LeftWindows) || IsHeld((int)RightWindows);

    private static bool IsHeld(int key) => Win32.GetAsyncKeyState(key) < 0;

    /// <summary>Обёртка нужна, чтобы потоки менялись настройками целиком.</summary>
    private sealed record KeyboardSelection(KeyboardOptions Options);

    public void Dispose()
    {
        PostThreadMessage(_threadId, Win32.WmQuit, 0, 0);
        _thread.Join();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInfo
    {
        public uint Key;
        public uint Scan;
        public uint Flags;
        public uint Time;
        public nuint Extra;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static partial nint SetWindowsHookEx(int kind, delegate* unmanaged<int, nuint, KeyInfo*, nint> callback, nint module, uint thread);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nuint message, nint info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out NativeMessage message, nint window, uint min, uint max);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}