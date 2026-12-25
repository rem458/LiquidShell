using System.Globalization;
using System.Text.RegularExpressions;

namespace LiquidShell.Core.Search;

/// <summary>Что скопировано.</summary>
public enum ClipKind
{
    Text,
    Link,
    Color,
    Picture,
}

/// <summary>Определяет вид скопированного текста и находит в уведомлениях коды входа.</summary>
public static partial class ClipText
{
    /// <param name="text">Скопированный текст; null — картинка.</param>
    public static ClipKind KindOf(string? text) => text is null ? ClipKind.Picture
        : text.Length > 2000 ? ClipKind.Text // адреса и цвета короткие, а искать в мегабайтах незачем
        : LinkOf(text) is not null ? ClipKind.Link
        : ColorOf(text) is not null ? ClipKind.Color
        : ClipKind.Text;

    /// <summary>Адрес, если весь текст — одна ссылка.</summary>
    public static string? LinkOf(string text)
    {
        text = text.Trim();
        if (text.Any(char.IsWhiteSpace))
        {
            return null;
        }

        var address = text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + text : text;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.') ? address : null;
    }

    /// <summary>Сайт без «www.» — короткое название ссылки.</summary>
    public static string HostOf(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host : link;

    /// <summary>Цвет из записи «#RRGGBB» или «#RGB».</summary>
    public static int? ColorOf(string text)
    {
        text = text.Trim();
        if (text.Length is not (4 or 7) || text[0] != '#'
            || !int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        return text.Length == 7 ? value : (((value >> 8) & 15) * 0x110000) | (((value >> 4) & 15) * 0x1100) | ((value & 15) * 0x11);
    }

    /// <summary>
    /// Код подтверждения из уведомления или null. Число считается кодом, только если рядом сказано, что это код:
    /// суммы, номера карт и телефоны не подходят.
    /// </summary>
    public static string? LoginCode(string text)
    {
        if (text.Length > 600 || !CodeWord().IsMatch(text))
        {
            return null;
        }

        string? best = null;
        var distance = int.MaxValue;
        foreach (Match match in CodeValue().Matches(text))
        {
            var before = text[..match.Index];
            var after = text[(match.Index + match.Length)..];
            if (NotCodeBefore().IsMatch(before) || NotCodeAfter().IsMatch(after))
            {
                continue;
            }

            // Код стоит рядом со словом «код»; дальнее число — это скорее номер заказа
            var near = CodeWord().Matches(text).Min(word => word.Index < match.Index
                ? match.Index - word.Index - word.Length
                : word.Index - match.Index - match.Length);
            if (near < distance)
            {
                (best, distance) = (match.Value, near);
            }
        }

        return best is null || distance > 60 ? null : best.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?<!\w)(код(а|у|ом|е|ы|ов)?|парол\w{0,2}|пин-?код\w{0,2}|подтвержд\w*|code|passcode|otp|pin|verification)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex CodeWord();

    /// <summary>От 4 до 8 цифр подряд или две тройки через пробел либо дефис.</summary>
    [GeneratedRegex(@"(?<![\d.,:/+*•#№\w-])(\d{3}[ -]\d{3}|\d{4,8})(?![\d:/\w-]|[.,]\d)")]
    private static partial Regex CodeValue();

    [GeneratedRegex(@"(карт\w*|счет\w*|счёт\w*|заказ\w*|номер\w*|card|order|тел\.?|\$|€|₽)\s*[#№:*•]*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex NotCodeBefore();

    [GeneratedRegex(@"^\s*(руб\w*|р\.|₽|\$|€|usd|eur|rub|мин\w*|сек\w*|час\w*|дн\w*|год\w*|г\.|%|км|кг|балл\w*)", RegexOptions.IgnoreCase)]
    private static partial Regex NotCodeAfter();
}
