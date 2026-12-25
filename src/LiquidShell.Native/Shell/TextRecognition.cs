using System.Runtime.InteropServices.WindowsRuntime;
using LiquidShell.Core.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace LiquidShell.Native.Shell;

/// <summary>Читает текст с картинки средствами Windows. Картинка компьютер не покидает.</summary>
public static class TextRecognition
{
    /// <param name="pixels">BGRA, 4 байта на точку.</param>
    /// <returns>Пустая строка, если текста нет.</returns>
    public static string Read(byte[] pixels, int width, int height)
    {
        if (Math.Max(width, height) * 2 <= Math.Min(3200, OcrEngine.MaxImageDimension))
        {
            pixels = ShotPainter.Double(pixels, width, height);
            (width, height) = (width * 2, height * 2);
        }

        if (Math.Max(width, height) > OcrEngine.MaxImageDimension)
        {
            throw new InvalidOperationException(Tr("Снимок слишком большой для распознавания"));
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var languages = OcrEngine.AvailableRecognizerLanguages;
        if (languages.Count == 0)
        {
            throw new InvalidOperationException(Tr("В Windows не установлен ни один язык для распознавания текста"));
        }

        var russian = languages.FirstOrDefault(language => language.LanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase));
        var other = languages.FirstOrDefault(language => language.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            ?? languages.FirstOrDefault(language => language != russian);
        return Choose(russian is null ? null : Recognize(russian), other is null ? null : Recognize(other));

        string Recognize(Language language) => string.Join(Environment.NewLine,
            OcrEngine.TryCreateFromLanguage(language).RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult()
                .Lines.Select(line => line.Text));
    }

    /// <summary>
    /// Русский распознаватель читает и латиницу, но хуже, а английский превращает кириллицу в бессмыслицу:
    /// русский ответ верен, если кириллицы в нём заметно.
    /// </summary>
    internal static string Choose(string? russian, string? other)
    {
        if (russian is null || other is null)
        {
            return russian ?? other ?? "";
        }

        var letters = russian.Count(char.IsLetter);
        var cyrillic = russian.Count(symbol => symbol is >= 'А' and <= 'я' or 'ё' or 'Ё');
        return cyrillic * 4 > letters || other.Length == 0 ? russian : other;
    }
}