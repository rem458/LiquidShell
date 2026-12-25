using System.Text;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace LiquidShell.Native.Shell;

/// <summary>Чем показывать файл.</summary>
public enum PreviewKind
{
    /// <summary>Значок или эскиз, который даёт сама Windows.</summary>
    Icon,
    Image,
    Text,
    Pdf,
    Media,
    Folder,
}

/// <summary>Содержимое файла для быстрого просмотра. Всё медленное, вызывать в фоне. Файл только читается.</summary>
public static class FilePreview
{
    private const int TextLimit = 64 * 1024;

    private static readonly HashSet<string> Images = Set(".png .jpg .jpeg .jpe .jfif .gif .bmp .dib .tif .tiff .webp .ico .heic .heif .avif .jxr");

    private static readonly HashSet<string> Medias = Set(
        ".mp4 .m4v .mov .mkv .avi .wmv .webm .3gp .mts .m2ts .mp3 .m4a .aac .flac .wav .wma .ogg .opus");

    private static readonly HashSet<string> Texts = Set(
        ".txt .md .log .ini .cfg .conf .json .xml .yaml .yml .toml .csv .tsv .cs .csproj .sln .slnx .js .ts .tsx .jsx .css .scss .html .htm .py .java "
        + ".kt .c .h .cpp .hpp .rs .go .rb .php .sh .ps1 .psm1 .bat .cmd .sql .reg .inf .srt .vtt .hlsl .glsl .lua .gitignore .editorconfig .url .svg");

    private static readonly HashSet<string> Sounds = Set(".mp3 .m4a .aac .flac .wav .wma .ogg .opus");

    public static bool IsSound(string path) => Sounds.Contains(Path.GetExtension(path));

    /// <summary>Выбирает способ показа. Незнакомый файл считается текстом, если похож на него.</summary>
    public static PreviewKind KindOf(string path)
    {
        if (Directory.Exists(path))
        {
            return PreviewKind.Folder;
        }

        var extension = Path.GetExtension(path);
        return Images.Contains(extension) ? PreviewKind.Image
            : Medias.Contains(extension) ? PreviewKind.Media
            : extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? PreviewKind.Pdf
            : Texts.Contains(extension) || (extension.Length == 0 && LooksLikeText(path)) ? PreviewKind.Text
            : PreviewKind.Icon;
    }

    /// <summary>Картинка, уменьшенная до указанного размера и повёрнутая так, как её снимали.</summary>
    public static IconImage ReadImage(string path, int width, int height)
    {
        using var file = Open(path);
        using var stream = file.AsRandomAccessStream();
        return ClipboardHistory.Decode(stream, width, height, respectRotation: true);
    }

    /// <summary>Начало текстового файла.</summary>
    public static string ReadText(string path)
    {
        using var file = Open(path);
        var buffer = new byte[TextLimit];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var text = Decode(buffer.AsSpan(0, length), isWhole: length == file.Length);
        return file.Length > length ? text + "\n\n…" : text;
    }

    /// <summary>Страница документа.</summary>
    /// <param name="page">Номер с нуля.</param>
    public static (IconImage Image, int Pages) ReadPdf(string path, int page, int width, int height)
    {
        using var file = Open(path);
        using var source = file.AsRandomAccessStream();
        var document = PdfDocument.LoadFromStreamAsync(source).AsTask().GetAwaiter().GetResult();
        var count = (int)document.PageCount;
        using var sheet = document.GetPage((uint)Math.Clamp(page, 0, Math.Max(0, count - 1)));
        var scale = Math.Min(width / sheet.Size.Width, height / sheet.Size.Height);
        using var target = new InMemoryRandomAccessStream();
        sheet.RenderToStreamAsync(target, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, sheet.Size.Width * scale), DestinationHeight = (uint)Math.Max(1, sheet.Size.Height * scale),
        }).AsTask().GetAwaiter().GetResult();
        target.Seek(0);
        return (ClipboardHistory.Decode(target, width, height), count);
    }

    /// <summary>Разбирает текст без пометки о кодировке: сначала как UTF-8, иначе как обычный для русской Windows 1251.</summary>
    internal static string Decode(ReadOnlySpan<byte> data, bool isWhole = true)
    {
        if (data.StartsWith((byte[])[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(data[3..]);
        }

        if (data.StartsWith((byte[])[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(data[2..]);
        }

        if (data.StartsWith((byte[])[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(data[2..]);
        }

        // Обрезанный файл может кончаться посреди буквы
        var end = data.Length;
        for (var i = 0; !isWhole && i < 3 && end > 0 && (data[end - 1] & 0xC0) == 0x80; i++)
        {
            end--;
        }

        if (!isWhole && end > 0 && data[end - 1] >= 0xC0)
        {
            end--;
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data[..end]);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251).GetString(data);
        }
    }

    private static bool LooksLikeText(string path)
    {
        try
        {
            using var file = Open(path);
            var buffer = new byte[2048];
            var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return length > 0 && !buffer.AsSpan(0, length).Contains((byte)0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Открывает так, чтобы не мешать программам, которые работают с файлом.</summary>
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static HashSet<string> Set(string names) => new(names.Split(' '), StringComparer.OrdinalIgnoreCase);
}
