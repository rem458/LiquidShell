using System.Collections;
using System.IO;
using System.Resources;
using System.Windows.Media;
using LiquidShell.Core.Settings;

namespace LiquidShell.App;

/// <summary>
/// Шрифт Inter: он похож на шрифт macOS, а его лицензия разрешает раздавать файл вместе с программой.
/// Файл лежит внутри программы, в систему ничего не ставится.
/// </summary>
internal static class AppFont
{
    public const string Name = "Inter";

    private const string WindowsFonts = "Segoe UI Variable Text, Segoe UI";

    /// <summary>Шрифт для окна настроек и окна установки.</summary>
    public static FontFamily Family(PanelFont font) => font == PanelFont.Inter
        ? new FontFamily(new Uri("pack://application:,,,/LiquidShell;component/"), $"./Assets/#{Name}, {WindowsFonts}")
        : new FontFamily(WindowsFonts);

    /// <summary>Сам файл шрифта. Можно читать из любого потока.</summary>
    public static byte[] Read()
    {
        var assembly = typeof(AppFont).Assembly;
        using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + ".g.resources")
            ?? throw new InvalidOperationException("В программе нет ресурсов.");
        using var reader = new ResourceReader(stream);
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is "assets/inter.ttf" && entry.Value is Stream file)
            {
                using var copy = new MemoryStream();
                file.CopyTo(copy);
                return copy.ToArray();
            }
        }

        throw new InvalidOperationException("В программе нет файла шрифта.");
    }
}
