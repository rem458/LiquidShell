using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LiquidShell.Native.Shell;

/// <summary>Создаёт и читает ярлыки.</summary>
public static unsafe class Shortcut
{
    /// <summary>Куда ведёт ярлык и с какими параметрами запускает. null, если ярлык не читается.</summary>
    public static (string Target, string Arguments)? Read(string path)
    {
        const int capacity = 2048;
        try
        {
            var link = (IShellLink)new ShellLink();
            ((IPersistFile)link).Load(path, 0);
            var text = stackalloc char[capacity];
            text[0] = default;
            link.GetPath(text, capacity, 0, 0);
            var target = new string(text);
            text[0] = default;
            link.GetArguments(text, capacity);
            return (target, new string(text));
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException)
        {
            return null;
        }
    }

    public static void Create(string path, string target, string description, string arguments = "")
    {
        var link = (IShellLink)new ShellLink();
        link.SetPath(target);
        link.SetDescription(description);
        if (arguments.Length > 0)
        {
            link.SetArguments(arguments);
        }

        link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ((IPersistFile)link).Save(path, true);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath(char* file, int capacity, nint data, uint flags);

        void GetIDList();

        void SetIDList();

        void GetDescription();

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);

        void GetWorkingDirectory();

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);

        void GetArguments(char* arguments, int capacity);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey();

        void SetHotkey();

        void GetShowCmd();

        void SetShowCmd();

        void GetIconLocation();

        void SetIconLocation();

        void SetRelativePath();

        void Resolve();

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}