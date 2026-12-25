using System.Runtime.InteropServices;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Safety;
using Microsoft.Win32;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Заменяет системные курсоры нарисованными программой. Настройки мыши в Windows не меняются:
/// замена действует только до выхода из системы, а вернуть прежние курсоры можно одной командой.
/// </summary>
public static unsafe partial class CursorTheme
{
    private const int Version = 1; // меняется вместе с рисунком, чтобы старые файлы не использовались
    private const uint SetCursors = 0x0057;

    /// <param name="folder">Куда сложить файлы курсоров.</param>
    /// <returns>Сколько курсоров заменено.</returns>
    public static int Apply(string folder, SessionJournal journal)
    {
        var size = Size;
        var shapes = Enum.GetValues<CursorShape>();
        Directory.CreateDirectory(folder);
        Parallel.ForEach(shapes, shape =>
        {
            if (!File.Exists(PathOf(folder, shape)))
            {
                AtomicFile.WriteAllBytes(PathOf(folder, shape), CursorArt.CreateFile(shape));
            }
        });

        journal.RecordCursors();
        return shapes.Count(shape => Load(PathOf(folder, shape), size) is not 0 and var cursor && SetSystemCursor(cursor, (uint)shape));
    }

    /// <summary>Возвращает курсоры, выбранные в параметрах Windows.</summary>
    public static void Restore() => Win32.SystemParametersInfo(SetCursors, 0, null, 0);

    /// <summary>Размер, который пользователь выбрал в специальных возможностях.</summary>
    private static int Size
    {
        get
        {
            const int cursorWidth = 13;
            var chosen = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Cursors", "CursorBaseSize", 32) as int? ?? 32;
            return Math.Clamp(Math.Max(chosen, Win32.GetSystemMetrics(cursorWidth)), 32, 256);
        }
    }

    private static string PathOf(string folder, CursorShape shape) =>
        Path.Combine(folder, $"{shape}-{Version}{(CursorArt.IsAnimated(shape) ? ".ani" : ".cur")}");

    /// <summary>Дескриптор курсора из файла или 0.</summary>
    internal static nint Load(string path, int size)
    {
        const uint cursor = 2;
        const uint fromFile = 0x10;
        return LoadImage(0, path, cursor, size, size, fromFile);
    }

    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImage(nint instance, string name, uint kind, int width, int height, uint flags);

    /// <summary>Дескриптор после вызова принадлежит Windows.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetSystemCursor(nint cursor, uint id);
}