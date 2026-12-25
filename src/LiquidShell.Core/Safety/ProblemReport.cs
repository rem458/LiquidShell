using System.Text.RegularExpressions;

namespace LiquidShell.Core.Safety;

/// <summary>Сообщение о проблеме для страницы проекта: сведения о компьютере и конец журнала без личных данных.</summary>
public static partial class ProblemReport
{
    /// <summary>Длиннее адреса GitHub не принимает.</summary>
    private const int MaxAddress = 7000;

    /// <summary>Убирает из текста имя пользователя, имя компьютера, адреса почты и сетевые адреса.</summary>
    /// <param name="profile">Папка пользователя.</param>
    public static string Clean(string text, string profile, string user, string machine)
    {
        text = Regex.Replace(text, Regex.Escape(profile), "%USERPROFILE%", RegexOptions.IgnoreCase);
        text = OtherProfile().Replace(text, "$1***");
        text = Mail().Replace(text, "***@***");
        text = Address().Replace(text, "***");
        foreach (var (name, mask) in new[] { (user, "***"), (machine, "***") })
        {
            if (name.Length > 1)
            {
                text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", mask, RegexOptions.IgnoreCase);
            }
        }

        return text;
    }

    /// <summary>Последние строки журнала, сначала старые.</summary>
    public static string Tail(IEnumerable<string> lines, int count) => string.Join('\n', lines.TakeLast(count));

    /// <summary>Страница нового сообщения с уже заполненным текстом. Слишком длинный рассказ укорачивается с конца.</summary>
    /// <param name="ending">Приписка после рассказа: она остаётся всегда.</param>
    /// <param name="isCut">Рассказ поместился не весь.</param>
    public static string AddressOf(string repository, string title, string story, string ending, out bool isCut)
    {
        var start = $"https://github.com/{repository}/issues/new?title={Uri.EscapeDataString(title)}&body=";
        var end = Uri.EscapeDataString("\n\n" + ending);
        story = story.Trim().ReplaceLineEndings("\n");
        var room = MaxAddress - start.Length - end.Length;
        isCut = Uri.EscapeDataString(story).Length > room;
        if (isCut)
        {
            // Русская буква занимает в адресе шесть знаков, поэтому место считается по буквам
            var text = new System.Text.StringBuilder();
            room -= Uri.EscapeDataString("…").Length;
            foreach (var letter in story.EnumerateRunes())
            {
                room -= Uri.EscapeDataString(letter.ToString()).Length;
                if (room < 0)
                {
                    break;
                }

                text.Append(letter.ToString());
            }

            story = text.Append('…').ToString();
        }

        return start + Uri.EscapeDataString(story) + end;
    }

    [GeneratedRegex(@"([A-Z]:\\+Users\\+)(?!Public\b|Default\b)[^\\/\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex OtherProfile();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+\.[\w.-]+")]
    private static partial Regex Mail();

    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b(?!\.\d)")]
    private static partial Regex Address();
}
