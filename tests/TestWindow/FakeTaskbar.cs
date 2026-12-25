using System.Runtime.InteropServices;

namespace LiquidShell.TestWindow;

/// <summary>
/// Окно с классом настоящей панели задач. На скрытом рабочем столе Проводника нет, и оно его заменяет:
/// принимает сообщения о значках и печатает их количество.
/// </summary>
internal static class FakeTaskbar
{
    private static readonly WindowProcedure Keep = Handle;
    private static int _received;
    private static string _last = "";

    private static string Hex(nint data, int size)
    {
        var bytes = new byte[size];
        Marshal.Copy(data, bytes, 0, size);
        return Convert.ToHexString(bytes);
    }

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    public static void Run()
    {
        var description = new WindowClass { Procedure = Marshal.GetFunctionPointerForDelegate(Keep), ClassName = "Shell_TrayWnd" };
        RegisterClass(ref description);
        CreateWindowEx(8, "Shell_TrayWnd", null, 0x80000000, 0, 1000, 800, 48, 0, 0, 0, 0);
        Console.WriteLine("ready");
        new Thread(() =>
        {
            while (Console.ReadLine() is { } line)
            {
                Console.WriteLine(line == "last" ? _last : _received);
            }

            Environment.Exit(0);
        }) { IsBackground = true }.Start();
        Application.Run();
    }

    private static nint Handle(nint window, uint message, nint wParam, nint lParam)
    {
        const uint copyData = 0x4A;
        if (message == copyData)
        {
            _received++;
            _last = $"{Marshal.ReadIntPtr(lParam)} {Marshal.ReadInt32(lParam, 8)} {Hex(Marshal.ReadIntPtr(lParam, 16), Math.Min(48, Marshal.ReadInt32(lParam, 8)))}";
            return 1;
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
    }

    [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClass(ref WindowClass description);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(
        uint extendedStyle, string className, string? title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
}