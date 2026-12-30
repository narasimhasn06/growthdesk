using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GrowthDesk.Crm.Api.Research;

/// One answer from a website. Status 0: there was none, and Problem says why. Url is where the redirects ended.
public sealed record PageAnswer(Uri Url, int Status, string Body, string? RobotsHeader = null, int Milliseconds = 0, string? Problem = null)
{
    public bool Ok => Status is >= 200 and < 300 && Problem is null;
}

public interface IPageReader
{
    Task<PageAnswer> GetAsync(Uri url, CancellationToken ct);
}

/// Which addresses GrowthDesk may read. A manager types them, and a page can redirect anywhere, so each one is looked at: only the public
/// web, never this server's own network.
public static class PublicAddress
{
    public const int MaxLength = 300;

    /// "narasimhasn.com" → https://narasimhasn.com/. Null with a reason when it can't be read.
    public static (Uri? Url, string? Problem) Read(string? typed)
    {
        var text = (typed ?? "").Trim();
        if (text.Length is 0 or > MaxLength) return (null, $"Give a web address of at most {MaxLength} characters.");
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url)) return (null, "This is not a web address.");
        if (Problem(url) is { } problem) return (null, problem);
        url = new UriBuilder(url) { Fragment = "" }.Uri;
        return url.ToString().Length > 400 ? (null, "This address is too long.") : (url, null);
    }

    public static string? Problem(Uri url)
    {
        if (url.Scheme is not ("http" or "https")) return "Only addresses that start with http or https can be read.";
        if (url.UserInfo.Length > 0) return "Leave the user name and password out of the address.";
        if (!url.IsDefaultPort) return "Only the normal web ports can be read.";
        var host = url.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (url.HostNameType != UriHostNameType.Dns || !host.Contains('.') || host.Split('.')[^1] is "localhost" or "local" or "internal" or "test" or "invalid" or "onion" or "lan" or "home")
            return "Only public websites can be read.";
        return host.EndsWith(".example") && !DemoSites.Has(host) ? "Addresses that end in .example don't exist, apart from the ones in this demo." : null;
    }

    /// False for private, local, shared, documentation and multicast addresses, and for IPv6 forms that can hide an IPv4 one.
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return !(b[0] is 0 or 10 or 127 or >= 224
                || b[0] == 100 && b[1] is >= 64 and < 128
                || b[0] == 169 && b[1] == 254
                || b[0] == 172 && b[1] is >= 16 and < 32
                || b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99)
                || b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)
                || b[0] == 203 && b[1] == 0 && b[2] == 113);
        return (b[0] & 0xe0) == 0x20                                             // 2000::/3, the public part
            && !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8))   // Teredo and other special uses, documentation
            && !(b[0] == 0x20 && b[1] == 0x02);                                  // 6to4
    }
}

/// Day 35: reads public pages, politely: it says who it is, sends no cookies, follows at most five redirects and reads at most 2 MB. Every
/// connection goes to an address that was checked right before, so a name that changes its address in between gains nothing.
public sealed class PageReader(IHttpClientFactory http, TimeProvider clock, ILogger<PageReader> log) : IPageReader
{
    public const string HttpClientName = "research", Agent = "GrowthDeskBot";
    public const string UserAgent = "Mozilla/5.0 (compatible; GrowthDeskBot/1.0; +https://growthdesk.narasimhasn.com)";
    public const int MaxBytes = 2_000_000, MaxRedirects = 5;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    static PageReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, MaxResponseHeadersLength = 64,
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(1), ConnectCallback = ConnectAsync,
    };

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var all = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var open = all.Where(PublicAddress.IsPublic).ToArray();
        if (open.Length == 0) throw new PrivateAddressException();
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(open, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal sealed class PrivateAddressException() : IOException("The name leads to a private address.");

    public async Task<PageAnswer> GetAsync(Uri url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Patience);
        var watch = Stopwatch.StartNew();
        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                if (PublicAddress.Problem(url) is { } problem) return new(url, 0, "", Problem: problem);
                if (DemoSites.Has(url.Host)) return DemoSites.Get(url, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,text/plain;q=0.8");
                using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } to)
                {
                    url = new Uri(url, to);
                    continue;
                }
                var type = response.Content.Headers.ContentType;
                var robots = response.Headers.TryGetValues("X-Robots-Tag", out var tags) ? string.Join(", ", tags) : null;
                if (type?.MediaType is { } media && !media.StartsWith("text/") && !media.Contains("html") && !media.Contains("xml"))
                    return new(url, status, "", robots, (int)watch.ElapsedMilliseconds, "It is not a web page.");
                var bytes = await ReadAsync(await response.Content.ReadAsStreamAsync(timeout.Token), timeout.Token);
                return new(url, status, Decode(bytes, type?.CharSet), robots, (int)watch.ElapsedMilliseconds);
            }
            return new(url, 0, "", Problem: $"It redirects more than {MaxRedirects} times.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UriFormatException or SocketException or InvalidDataException)
        {
            if (ct.IsCancellationRequested) throw;
            log.LogInformation("Research: {Host} could not be read: {Reason}", url.Host, ex.Message);
            return new(url, 0, "", Problem: Reason(ex));
        }
    }

    internal static string Reason(Exception ex) =>
        ex is OperationCanceledException ? $"It didn't answer within {Patience.TotalSeconds:0} seconds."
        : ex is PrivateAddressException || ex.InnerException is PrivateAddressException ? "Only public websites can be read."
        : ex is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } || ex is SocketException || ex.InnerException is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData }
            ? "There is no website at this address, or it doesn't answer."
        : ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } ? "Its certificate isn't valid."
        : "The connection failed.";

    private static async Task<byte[]> ReadAsync(Stream stream, CancellationToken ct)
    {
        using var kept = new MemoryStream();
        var buffer = new byte[16_384];
        int n;
        while (kept.Length < MaxBytes && (n = await stream.ReadAsync(buffer, ct)) > 0) kept.Write(buffer, 0, (int)Math.Min(n, MaxBytes - kept.Length));
        return kept.ToArray();
    }

    /// The header's alphabet, else the one the page names in its first lines, else UTF-8.
    internal static string Decode(byte[] bytes, string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            var start = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
            var at = start.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
            if (at >= 0) charset = new string([.. start[(at + 8)..].TrimStart('"', '\'').TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')]);
        }
        var encoding = Encoding.UTF8;
        try { if (!string.IsNullOrWhiteSpace(charset)) encoding = Encoding.GetEncoding(charset.Trim('"', '\'', ' ')); }
        catch (ArgumentException) { /* a name nobody knows */ }
        return encoding.GetString(bytes).TrimStart('\uFEFF');
    }
}
