using System.Text.Json;

namespace LiquidShell.Core.Updates;

/// <summary>Выпуск программы на GitHub.</summary>
/// <param name="Download">Адрес файла программы.</param>
/// <param name="Sha256">Контрольная сумма файла, строчными буквами.</param>
/// <param name="Page">Страница выпуска.</param>
public sealed record Release(Version Version, string Notes, string Download, long Size, string Sha256, string Page)
{
    public const string FileName = "LiquidShell.exe";

    /// <summary>Разбирает ответ GitHub о последнем выпуске.</summary>
    /// <returns>null, если в выпуске нет программы или её контрольной суммы: такой ставить нельзя.</returns>
    public static Release? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Flag(root, "draft") || Flag(root, "prerelease") || VersionOf(Text(root, "tag_name")) is not { } version
                || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var asset in assets.EnumerateArray().Where(asset => Text(asset, "name") == FileName))
            {
                const string prefix = "sha256:";
                var digest = Text(asset, "digest");
                var address = Text(asset, "browser_download_url");
                if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || digest.Length != prefix.Length + 64 || !IsGitHub(address)
                    || !asset.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) || bytes <= 0)
                {
                    return null;
                }

                return new Release(version, Text(root, "body").Trim(), address, bytes, digest[prefix.Length..].ToLowerInvariant(), Text(root, "html_url"));
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>«v2.1» и «2.1.0» — одна и та же версия.</summary>
    public static Version? VersionOf(string tag)
    {
        var text = tag.Trim().TrimStart('v', 'V');
        return Version.TryParse(text.Contains('.') ? text : text + ".0", out var version)
            ? new Version(version.Major, version.Minor, Math.Max(0, version.Build))
            : null;
    }

    private static bool IsGitHub(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com";

    private static bool Flag(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
