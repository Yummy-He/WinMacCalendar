using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ical.Net;

namespace WinMacCalendar;

public sealed record CalendarSubscription(
    string Id,
    string Name,
    string Url,
    string Color = "#F29323",
    bool IsHoliday = false,
    int RefreshMinutes = 360,
    string Etag = "",
    string LastModified = "",
    DateTime? LastSyncedUtc = null,
    int EventCount = 0,
    string LastError = "")
{
    public string Scope => "sub:" + Id;
}

public sealed record SubscriptionPreset(
    string Name,
    string Url,
    string Color,
    bool IsHoliday,
    string Description);

public sealed record SubscriptionFetchResult(
    bool NotModified,
    string Ics,
    string Etag,
    string LastModified,
    string DetectedName,
    string? DetectedColor,
    int EventCount);

public static class SubscriptionPresets
{
    public static readonly IReadOnlyList<SubscriptionPreset> BuiltIn =
    [
        new("中国大陆节假日", "https://calendars.icloud.com/holidays/cn_zh.ics", "#F29323", true, "Apple 官方：法定节假日、调休班休与二十四节气"),
        new("香港节日", "https://calendars.icloud.com/holidays/hk_zh.ics", "#F29323", true, "Apple 官方：香港公众假期与传统节日"),
        new("台湾节日", "https://calendars.icloud.com/holidays/tw_zh.ics", "#F29323", true, "Apple 官方：台湾节假日与节气"),
        new("美国节假日", "https://calendars.icloud.com/holidays/us_en.ics", "#F29323", true, "Apple 官方：US Holidays"),
        new("日本节假日", "https://calendars.icloud.com/holidays/jp_ja.ics", "#F29323", true, "Apple 官方：日本の祝日")
    ];

    public static readonly string[] SwatchColors =
    [
        "#F29323", // Apple Holiday Orange
        "#FF3B30", // Apple Red
        "#34C759", // Apple Green
        "#278AD1", // Apple Blue
        "#AF52DE", // Apple Purple
        "#FF2D55", // Apple Pink
        "#00C7BE", // Apple Teal
        "#8E8E93"  // Apple Gray
    ];
}

public static class SubscriptionClient
{
    public const int MaxPayloadBytes = 10 * 1024 * 1024; // 10 MB safety limit

    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
        MaxConnectionsPerServer = 4
    };

    public static string NormalizeUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("请输入有效的日历订阅链接。");

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            trimmed = "https://" + trimmed["webcal://".Length..];
        else if (trimmed.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
            trimmed = "https://" + trimmed["webcals://".Length..];

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || string.IsNullOrWhiteSpace(uri.Host))
            throw new ArgumentException("订阅链接必须以 https://、http:// 或 webcal:// 开头。");

        return uri.AbsoluteUri;
    }

    public static string MakeId(string normalizedUrl)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedUrl.ToLowerInvariant()));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public static string NormalizeColor(string? color, string seed)
    {
        string? hex = color?.Trim();
        if (hex is { Length: 7 or 9 } && hex[0] == '#' && hex.Skip(1).All(Uri.IsHexDigit))
            return hex[..7].ToUpperInvariant();
        byte index = SHA256.HashData(Encoding.UTF8.GetBytes(seed))[0];
        return SubscriptionPresets.SwatchColors[index % SubscriptionPresets.SwatchColors.Length];
    }

    public static async Task<SubscriptionFetchResult> FetchAsync(
        string rawUrl,
        string? etag = null,
        string? lastModified = null,
        CancellationToken ct = default,
        HttpMessageHandler? handler = null)
    {
        string url = NormalizeUrl(rawUrl);
        using var http = new HttpClient(handler ?? SharedHandler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WinMacCalendar/1.0 (+https://github.com/Yummy-He/WinMacCalendar)");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/calendar"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(etag))
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        if (!string.IsNullOrWhiteSpace(lastModified))
            request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            return new SubscriptionFetchResult(
                NotModified: true,
                Ics: "",
                Etag: response.Headers.ETag?.ToString() ?? etag ?? "",
                LastModified: response.Content.Headers.LastModified?.ToString("R") ?? lastModified ?? "",
                DetectedName: "",
                DetectedColor: null,
                EventCount: 0);
        }

        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxPayloadBytes)
            throw new InvalidDataException("订阅日历文件超过 10 MB 上限。");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > MaxPayloadBytes)
                throw new InvalidDataException("订阅日历文件超过 10 MB 上限。");
            ms.Write(buffer, 0, read);
        }

        string ics = Encoding.UTF8.GetString(ms.ToArray()).TrimStart('\uFEFF');
        if (ics.IndexOf("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) < 0)
            throw new FormatException("链接返回的不是有效的 iCalendar (.ics) 日历数据。");

        var cal = Calendar.Load(ics) ?? throw new FormatException("无法解析该 .ics 日历内容。");
        string detectedName = cal.Properties.Get<string>("X-WR-CALNAME")?.Trim()
            ?? cal.Properties.Get<string>("NAME")?.Trim()
            ?? "";
        string? detectedColor = cal.Properties.Get<string>("X-APPLE-CALENDAR-COLOR")?.Trim()
            ?? cal.Properties.Get<string>("COLOR")?.Trim();

        string newEtag = response.Headers.ETag?.ToString() ?? "";
        string newLastMod = response.Content.Headers.LastModified?.ToString("R") ?? "";
        return new SubscriptionFetchResult(
            NotModified: false,
            Ics: ics,
            Etag: newEtag,
            LastModified: newLastMod,
            DetectedName: detectedName,
            DetectedColor: detectedColor,
            EventCount: cal.Events.Count);
    }
}
