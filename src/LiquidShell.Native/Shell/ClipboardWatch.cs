using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>Что лежит в буфере обмена.</summary>
public enum ClipboardKind
{
    /// <summary>Буфер пуст: так программы с паролями убирают за собой.</summary>
    Empty,
    Text,
    Picture,
    Files,
    Other,
}

/// <summary>Замечает новое содержимое буфера обмена, не открывая его.</summary>
public static partial class ClipboardWatch
{
    /// <summary>Сообщение, которое получает подписанное окно.</summary>
    public const uint Message = 0x031D;

    public static void Subscribe(nint window) => AddClipboardFormatListener(window);

    public static ClipboardKind Kind =>
        CountClipboardFormats() == 0 ? ClipboardKind.Empty
        : IsClipboardFormatAvailable(15) != 0 ? ClipboardKind.Files
        : IsClipboardFormatAvailable(13) != 0 ? ClipboardKind.Text
        : IsClipboardFormatAvailable(2) != 0 || IsClipboardFormatAvailable(8) != 0 ? ClipboardKind.Picture
        : ClipboardKind.Other;

    [LibraryImport("user32.dll")]
    private static partial int AddClipboardFormatListener(nint window);

    [LibraryImport("user32.dll")]
    private static partial int CountClipboardFormats();

    [LibraryImport("user32.dll")]
    private static partial int IsClipboardFormatAvailable(uint format);
}