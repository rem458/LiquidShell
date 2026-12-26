using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Windows;
using Microsoft.Win32;

namespace LiquidShell.Native.Shell;

/// <summary>Чем щёлкнули по значку.</summary>
public enum TrayClick
{
    Left,
    Double,
    Right,
}

/// <summary>По чему значок узнаётся: одни программы дают ему номер в своём окне, другие — постоянный код.</summary>
public readonly record struct TrayKey(nint Window, uint Id, Guid Guid);

/// <summary>Значок программы, работающей в фоне.</summary>
/// <param name="Callback">Сообщение, которым программа узнаёт о щелчке; 0 — она его не назвала.</param>
/// <param name="Version">Какой порядок сообщений программа понимает.</param>
/// <param name="Path">Файл программы, если Windows разрешила его узнать.</param>
public sealed record TrayIcon(
    TrayKey Key, nint Window, uint Id, uint Callback, uint Version, string Tip, bool Hidden, string? Path, IconImage? Image)
{
    /// <summary>Программа ответит на щелчок.</summary>
    public bool CanClick => Callback != 0;
}

/// <summary>
/// Узнаёт о значках фоновых программ из первых рук. Программы присылают их окну панели задач,
/// поэтому перед настоящей панелью стоит невидимое окно того же класса: оно запоминает значок
/// и передаёт сообщение дальше, так что в Windows всё остаётся на своих местах. Если процесс
/// завершится, окно исчезнет вместе с ним и программы снова будут писать прямо Проводнику.
/// </summary>
public sealed unsafe partial class TrayHost : IDisposable
{
    /// <summary>Заголовок невидимого окна: по нему его отличают от настоящей панели задач.</summary>
    internal const string Title = "LiquidShell.Tray";

    private const string ClassName = "Shell_TrayWnd";
    private const uint CopyData = 0x004A;
    private const uint FirstPrivateMessage = 0x0400;
    private const nint Topmost = -1;
    private const nint Everyone = 0xFFFF;

    // Громкость, сеть и батарея уже есть в строке меню
    private static readonly HashSet<Guid> Ignored =
    [
        new("7820AE73-23E3-4229-82C1-E41CB67D5B9C"), new("7820AE74-23E3-4229-82C1-E41CB67D5B9C"),
        new("7820AE75-23E3-4229-82C1-E41CB67D5B9C"),
    ];

    private static TrayHost? _current;
    private static bool _registered;

    private readonly Action _changed;
    private readonly Action<string> _log;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<TrayIcon> _known = []; // только в потоке окна
    private volatile TrayIcon[] _icons = [];
    private volatile IReadOnlyDictionary<TrayKey, NativeRect> _places = new Dictionary<TrayKey, NativeRect>();
    private volatile bool _stopping;
    private nint _window;
    private nint _shell;
    private long _askAt;
    private volatile nint[]? _asked;

    /// <param name="changed">Значки изменились. Вызывается в потоке окна и должно вернуться сразу.</param>
    public TrayHost(Action changed, Action<string> log)
    {
        (_changed, _log) = (changed, log);
        _thread = new Thread(Run) { IsBackground = true, Name = "Значки программ" };
        _thread.Start();
    }

    /// <summary>Значки в порядке появления. Можно читать из любого потока.</summary>
    public IReadOnlyList<TrayIcon> Icons => _icons;

    /// <summary>Сообщения программ приходят к нам.</summary>
    public bool IsFirst => Volatile.Read(ref _window) is not 0 and var window && Win32.FindWindowEx(0, 0, ClassName, null) == window;

    /// <summary>Где значки нарисованы: рядом с ними программы открывают свои окна.</summary>
    public void SetPlaces(IReadOnlyDictionary<TrayKey, NativeRect> places) => _places = places;

    /// <summary>Передаёт программе щелчок так, как это делает панель задач.</summary>
    /// <returns>false, если Windows не пропустила сообщение.</returns>
    public static bool Click(TrayIcon icon, TrayClick click, NativePoint point)
    {
        // Без права на передний план меню программы не закрывалось бы щелчком мимо
        Win32.GetWindowThreadProcessId(icon.Window, out var process);
        Keyboard.Press(0xE8);
        AllowSetForegroundWindow(process);
        const uint select = 0x0400;
        const uint contextMenu = 0x007B;
        var sent = click switch
        {
            TrayClick.Right => Send(0x0204) & Send(0x0205),
            TrayClick.Double => Send(0x0203) & Send(0x0202),
            _ => Send(0x0201) & Send(0x0202),
        };
        if (icon.Version >= 3 && click != TrayClick.Double)
        {
            sent &= Send(click == TrayClick.Right ? contextMenu : select);
        }

        return sent;

        bool Send(uint message) => icon.Version >= 4
            ? SendNotifyMessage(icon.Window, icon.Callback, (nuint)Pack(point.X, point.Y), Pack((int)message, (int)icon.Id))
            : SendNotifyMessage(icon.Window, icon.Callback, icon.Id, (nint)message);
    }

    /// <summary>
    /// Значки, которые есть в Windows, но нам не представились: программы с правами системы
    /// не слышат нашу просьбу. Медленно, вызывать в фоне.
    /// </summary>
    /// <param name="read">Превращает картинку PNG в точки.</param>
    public static IReadOnlyList<TrayIcon> FindMissing(IReadOnlyList<TrayIcon> known, Func<byte[], IconImage?> read)
    {
        var result = new List<TrayIcon>();
        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var entry = root!.OpenSubKey(name);
            if (entry?.GetValue("ExecutablePath") is not string path)
            {
                continue;
            }

            var file = System.IO.Path.GetFileName(path);
            var key = default(TrayKey);
            if (Guid.TryParse(entry.GetValue("IconGuid") as string, out var guid))
            {
                key = Exists(0, 0, guid) ? new TrayKey(0, 0, guid) : default;
            }
            else if (entry.GetValue("UID") is int id)
            {
                key = new TrayKey(FindWindow(file, unchecked((uint)id)), unchecked((uint)id), default);
            }

            if ((key.Window == 0 && key.Guid == default) || Ignored.Contains(key.Guid)
                || known.Any(icon => icon.Key == key) || result.Exists(icon => icon.Key == key))
            {
                continue;
            }

            var image = entry.GetValue("IconSnapshot") is byte[] picture ? read(picture) : null;
            result.Add(new TrayIcon(key, key.Window, key.Id, 0, 0, entry.GetValue("InitialTooltip") as string ?? "", false, file, image));
        }

        return result;
    }

    /// <summary>
    /// Просит ещё раз показать свой значок тех, чей ответ достался настоящей панели: при запуске она на миг
    /// оказывается впереди, и опоздавшие пишут прямо ей. Программы с правами системы не ответят и теперь.
    /// </summary>
    public void Ask(IEnumerable<TrayIcon> missing)
    {
        _asked = [.. missing.Where(icon => icon.Path != "explorer.exe").Select(icon => icon.Window).Where(window => window != 0).Distinct()];
        if (!_stopping)
        {
            _wake.Set();
        }
    }

    private void Run()
    {
        _current = this;
        try
        {
            var handle = _wake.SafeWaitHandle.DangerousGetHandle();
            while (!_stopping)
            {
                Watch();
                while (Win32.PeekMessage(out var message, 0, 0, 0, 1))
                {
                    Win32.DispatchMessage(message);
                }

                const uint allInput = 0x04FF;
                const uint inputAvailable = 0x0004;
                Win32.MsgWaitForMultipleObjectsEx(1, &handle, 250, allInput, inputAvailable);
            }
        }
        catch (Win32Exception error)
        {
            _log($"Значки фоновых программ недоступны: {error.Message}");
        }
        finally
        {
            Close();
            _current = null;
        }
    }

    /// <summary>
    /// Следит за настоящей панелью. Пока её нет, нашего окна тоже быть не должно: Проводник при запуске
    /// ищет окно этого класса и, найдя, решил бы, что рабочий стол уже открыт.
    /// </summary>
    private void Watch()
    {
        _shell = TaskbarController.Find();
        if (_shell == 0)
        {
            Close();
            return;
        }

        if (_window == 0)
        {
            Open();
        }
        else if (Win32.FindWindowEx(0, 0, ClassName, null) != _window)
        {
            Raise();
        }

        // Спрашиваем, только что проверив, что стоим впереди: иначе ответ снова достанется не нам
        if (Interlocked.Exchange(ref _asked, null) is { } asked)
        {
            var created = RegisterWindowMessage("TaskbarCreated");
            foreach (var window in asked)
            {
                SendNotifyMessage(window, created, 0, 0);
            }
        }

        if (_askAt != 0 && _askAt <= Environment.TickCount64)
        {
            _askAt = 0;
            var known = _icons;
            Task.Run(() => Ask(FindMissing(known, _ => null)));
        }

        // Программа могла завершиться, не убрав значок
        if (_known.RemoveAll(icon => !Win32.IsWindow(icon.Window)) > 0)
        {
            Publish();
        }
    }

    private void Open()
    {
        Register();
        var window = Win32.CreateWindowEx(
            Win32.WsExTopmost | Win32.WsExToolWindow, ClassName, Title, Win32.WsPopup, 0, 0, 0, 0, 0, 0, 0, 0);
        if (window == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        const uint allow = 1;
        ChangeWindowMessageFilterEx(window, CopyData, allow, 0); // программы с меньшими правами тоже присылают значки
        Volatile.Write(ref _window, window);
        Raise();
        SendNotifyMessage(Everyone, RegisterWindowMessage("TaskbarCreated"), 0, 0); // просьба прислать значки заново
        const int patience = 2000;
        _askAt = Environment.TickCount64 + patience; // кто не успел, тех спросим по отдельности
    }

    /// <summary>Ставит окно перед настоящей панелью и на то же место: его положение могут спросить.</summary>
    private void Raise()
    {
        Win32.GetWindowRect(_shell, out var place);
        Win32.SetWindowPos(_window, Topmost, place.Left, place.Top, place.Width, place.Height, Win32.SwpNoActivate);
    }

    private void Close()
    {
        if (_window != 0)
        {
            var window = _window;
            Volatile.Write(ref _window, 0);
            Win32.DestroyWindow(window);
            _known.Clear();
            Publish();
        }
    }

    private void Publish()
    {
        _icons = [.. _known.Where(icon => !icon.Hidden)];
        _changed();
    }

    private nint Handle(uint message, nuint wParam, nint lParam)
    {
        if (message != CopyData)
        {
            return Forward(message, wParam, lParam);
        }

        const int notify = 1;
        const int locate = 3;
        var data = (CopiedData*)lParam;
        if (data->Kind == locate && data->Size >= sizeof(LocateData) && Locate((LocateData*)data->Data) is { } place)
        {
            return place;
        }

        var answer = Forward(message, wParam, lParam);
        return data->Kind == notify && data->Size >= sizeof(NotifyData) && Remember(*(NotifyData*)data->Data) ? 1 : answer;
    }

    private nint Forward(uint message, nuint wParam, nint lParam)
    {
        const uint abortIfHung = 2;
        Win32.SendMessageTimeout(_shell, message, (nint)wParam, lParam, abortIfHung, 3000, out var answer);
        return answer;
    }

    /// <returns>true, если значок нам известен: программе нужно ответить, что всё получилось.</returns>
    private bool Remember(in NotifyData data)
    {
        const uint add = 0;
        const uint modify = 1;
        const uint delete = 2;
        const uint setVersion = 4;
        const uint hasCallback = 1;
        const uint hasIcon = 2;
        const uint hasTip = 4;
        const uint hasState = 8;
        const uint hasGuid = 32;
        const uint hidden = 1;

        var window = (nint)data.Window;
        var guid = (data.Flags & hasGuid) != 0 ? data.Guid : default;
        var id = data.Id;
        var index = _known.FindIndex(icon => guid != default ? icon.Key.Guid == guid : icon.Window == window && icon.Id == id);
        if (data.Message == delete)
        {
            if (index < 0)
            {
                return false;
            }

            _known.RemoveAt(index);
            Publish();
            return true;
        }

        if (data.Message is not (add or modify or setVersion) || Ignored.Contains(guid) || !Win32.IsWindow(window))
        {
            return false;
        }

        if (index < 0 && data.Message == setVersion)
        {
            return false;
        }

        var before = index >= 0 && data.Message != add ? _known[index] : null;
        Win32.GetWindowThreadProcessId(window, out var process);
        var icon = before ?? new TrayIcon(
            new TrayKey(guid == default ? window : 0, guid == default ? id : 0, guid), window, id, 0, 0, "", false,
            ProcessPath.Get(process), null);

        icon = icon with { Window = window, Id = id };
        if ((data.Flags & hasCallback) != 0)
        {
            icon = icon with { Callback = data.Callback };
        }

        if (data.Message == setVersion || (icon.Version == 0 && data.Version is 3 or 4))
        {
            icon = icon with { Version = data.Version };
        }

        if ((data.Flags & hasIcon) != 0 && data.Icon != 0 && AppCatalog.ReadIcon((nint)data.Icon) is { } image)
        {
            icon = icon with { Image = icon.Image is { } old && old.Width == image.Width && old.Pixels.AsSpan().SequenceEqual(image.Pixels) ? old : image };
        }

        if ((data.Flags & hasTip) != 0)
        {
            var text = data.Tip;
            icon = icon with { Tip = ReadText(text) };
        }

        if ((data.Flags & hasState) != 0 && (data.StateMask & hidden) != 0)
        {
            icon = icon with { Hidden = (data.State & hidden) != 0 };
        }

        if (index < 0)
        {
            _known.Add(icon);
        }
        else if (_known[index] == icon)
        {
            return true;
        }
        else
        {
            _known[index] = icon;
        }

        Publish();
        return true;
    }

    private static string ReadText(ReadOnlySpan<char> text)
    {
        var end = text.IndexOf('\0');
        return new string(end < 0 ? text : text[..end]).Trim();
    }

    /// <summary>Отвечает программе, где её значок, если он нарисован у нас.</summary>
    private nint? Locate(LocateData* data)
    {
        const uint corner = 1;
        const uint size = 2;
        var guid = data->Guid;
        var icon = _known.Find(known => guid != default ? known.Key.Guid == guid : known.Window == (nint)data->Window && known.Id == data->Id);
        if (icon is null || !(_places.TryGetValue(icon.Key, out var place) || _places.TryGetValue(default, out place)))
        {
            return null;
        }

        return data->Message switch
        {
            corner => Pack(place.Left, place.Top),
            size => Pack(place.Width, place.Height),
            _ => null,
        };
    }

    private static nint Pack(int low, int high) => (int)((uint)(ushort)low | ((uint)(ushort)high << 16));

    /// <summary>Окно программы, в котором живёт значок с таким номером, или 0.</summary>
    private static nint FindWindow(string file, uint id)
    {
        foreach (var process in Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(file)))
        {
            using (process)
            {
                foreach (var window in WindowsOf(process.Id))
                {
                    if (Exists(window, id, default))
                    {
                        return window;
                    }
                }
            }
        }

        return 0;
    }

    private static IEnumerable<nint> WindowsOf(int process)
    {
        foreach (var window in WindowInspector.TopLevelWindows())
        {
            if (Win32.GetWindowThreadProcessId(window, out var owner) != 0 && owner == process)
            {
                yield return window;
            }
        }

        const nint messageOnly = -3;
        nint next = 0;
        while ((next = Win32.FindWindowEx(messageOnly, next, null, null)) != 0)
        {
            if (Win32.GetWindowThreadProcessId(next, out var owner) != 0 && owner == process)
            {
                yield return next;
            }
        }
    }

    private static bool Exists(nint window, uint id, Guid guid) => PlaceOf(window, id, guid) is not null;

    /// <summary>Что Windows отвечает программе на вопрос, где её значок.</summary>
    public static NativeRect? PlaceOf(nint window, uint id, Guid guid)
    {
        var identifier = new Identifier { Size = (uint)sizeof(Identifier), Window = window, Id = id, Guid = guid };
        return Shell_NotifyIconGetRect(identifier, out var place) == 0 ? place : null;
    }

    private static void Register()
    {
        if (_registered)
        {
            return;
        }

        fixed (char* name = ClassName)
        {
            var description = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass), Procedure = &Procedure, ClassName = name,
            };
            if (Win32.RegisterClassEx(description) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        _registered = true;
    }

    [UnmanagedCallersOnly]
    private static nint Procedure(nint window, uint message, nuint wParam, nint lParam) =>
        message is CopyData or Win32.WmCommand or >= FirstPrivateMessage && _current is { } host && host._window == window
            ? host.Handle(message, wParam, lParam)
            : Win32.DefWindowProc(window, message, wParam, lParam);

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _thread.Join(); // событие не закрываем: им ещё может воспользоваться поиск опоздавших значков
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopiedData
    {
        public nint Kind;
        public int Size;
        public nint Data;
    }

    /// <summary>Описание значка. Дескрипторы здесь всегда 32-битные.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct NotifyData
    {
        public uint Signature;
        public uint Message;
        public uint Size;
        public int Window;
        public uint Id;
        public uint Flags;
        public uint Callback;
        public int Icon;
        public Text128 Tip;
        public uint State;
        public uint StateMask;
        public Text256 Info;
        public uint Version;
        public Text64 InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public int BalloonIcon;
    }

    [System.Runtime.CompilerServices.InlineArray(64)]
    private struct Text64
    {
        private char _first;
    }

    [System.Runtime.CompilerServices.InlineArray(128)]
    private struct Text128
    {
        private char _first;
    }

    [System.Runtime.CompilerServices.InlineArray(256)]
    private struct Text256
    {
        private char _first;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct LocateData
    {
        public uint Signature;
        public uint Message;
        public uint Size;
        public uint Reserved;
        public int Window;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Identifier
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public Guid Guid;
    }

    [LibraryImport("shell32.dll")]
    private static partial int Shell_NotifyIconGetRect(in Identifier identifier, out NativeRect place);

    [LibraryImport("user32.dll", EntryPoint = "SendNotifyMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SendNotifyMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint result);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int process);
}