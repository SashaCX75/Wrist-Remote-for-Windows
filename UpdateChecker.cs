using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Wrist_Remote_for_Windows;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    Version? LatestVersion = null,
    Uri? ReleaseUrl = null);

/// <summary>
/// Проверяет, есть ли на GitHub релиз новее этой сборки.
/// О пользователе ничего не отправляет: это обычный запрос к открытому API.
/// </summary>
public static class UpdateChecker
{
    // Последний опубликованный релиз: черновики и pre-release сюда не попадают.
    private const string LatestReleaseApiUrl =
        "https://api.github.com/repos/SashaCX75/Wrist-Remote-for-Windows/releases/latest";

    public const string ReleasesPageUrl =
        "https://github.com/SashaCX75/Wrist-Remote-for-Windows/releases";

    // Объявлено до Http: статические поля инициализируются по порядку.
    public static Version CurrentVersion { get; } =
        Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    private static readonly HttpClient Http = CreateHttpClient();

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        try
        {
            using var response = await Http.GetAsync(LatestReleaseApiUrl);

            if (!response.IsSuccessStatusCode)
            {
                Debug.WriteLine($"Update check failed: HTTP {(int)response.StatusCode}");
                return new UpdateCheckResult(UpdateCheckStatus.Failed);
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var json = await JsonDocument.ParseAsync(stream);

            var release = json.RootElement;
            var tag = release.GetProperty("tag_name").GetString();

            if (!TryParseVersion(tag, out var latest))
            {
                Debug.WriteLine($"Update check failed: unknown tag '{tag}'");
                return new UpdateCheckResult(UpdateCheckStatus.Failed);
            }

            Debug.WriteLine($"Update check: current {CurrentVersion}, latest {latest}");

            if (latest <= CurrentVersion)
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, latest);

            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                latest,
                GetReleaseUrl(release));
        }
        catch (Exception ex) when (
            ex is HttpRequestException or
                  TaskCanceledException or
                  JsonException or
                  KeyNotFoundException or
                  InvalidOperationException)
        {
            // Нет интернета, GitHub не ответил или прислал не то.
            Debug.WriteLine($"Update check failed: {ex.Message}");
            return new UpdateCheckResult(UpdateCheckStatus.Failed);
        }
    }

    /// <summary>
    /// Открывает страницу релиза в браузере по умолчанию.
    /// </summary>
    public static void OpenReleasePage(Uri url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Unable to open {url}: {ex.Message}");
        }
    }

    /// <summary>
    /// Разбирает тег релиза вида "v1.2.0" (а также "1.2", "v1.2.0-beta").
    /// </summary>
    public static bool TryParseVersion(
        string? tag,
        [NotNullWhen(true)] out Version? version)
    {
        version = null;

        if (string.IsNullOrWhiteSpace(tag))
            return false;

        var text = tag.Trim().TrimStart('v', 'V');

        // Суффиксы вроде "-beta" или "+build" для сравнения не нужны.
        int suffix = text.IndexOfAny(new[] { '-', '+' });

        if (suffix >= 0)
            text = text[..suffix];

        if (!Version.TryParse(text, out var parsed))
            return false;

        version = Normalize(parsed);
        return true;
    }

    // 1.0, 1.0.0 и 1.0.0.0 — одна и та же версия.
    private static Version Normalize(Version version)
    {
        return new Version(
            version.Major,
            version.Minor,
            Math.Max(version.Build, 0));
    }

    private static Uri GetReleaseUrl(JsonElement release)
    {
        // Открываем в браузере только https-ссылку, иначе — общий список релизов.
        if (release.TryGetProperty("html_url", out var value) &&
            Uri.TryCreate(value.GetString(), UriKind.Absolute, out var url) &&
            url.Scheme == Uri.UriSchemeHttps)
        {
            return url;
        }

        return new Uri(ReleasesPageUrl);
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        // GitHub API отклоняет запросы без User-Agent.
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("AmazfitMouse", CurrentVersion.ToString(3)));

        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");

        return client;
    }
}
