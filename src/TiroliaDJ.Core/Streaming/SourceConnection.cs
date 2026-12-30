using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace TiroliaDJ.Core.Streaming;

public sealed class StreamAuthException : Exception
{
    public StreamAuthException(string m) : base(m) { }
}

/// <summary>
/// The server refused the source because another source is still connected to the mountpoint (Icecast: 403 "Mountpoint
/// in use"). Usually the previous connection of this PC that the server has not noticed is gone yet, so this is not a
/// wrong password: wait a moment and try again (audit 26 dec).
/// </summary>
public sealed class StreamMountInUseException : Exception
{
    public StreamMountInUseException(string m) : base(m) { }
}

/// <summary>
/// The encrypted connection could not be made (TLS switched on): the server's certificate is not valid for its name, has
/// expired or is not trusted, or the server does not speak TLS on that port. The certificate is never accepted anyway.
/// </summary>
public sealed class StreamTlsException : Exception
{
    public StreamTlsException(string m, Exception inner, bool noAnswer = false) : base(m, inner) { NoAnswer = noAnswer; }

    /// <summary>
    /// The server did not answer the encrypted start at all: typically a port that speaks plain text and keeps quiet when
    /// it is greeted in TLS (USER 30 dec). Not a bad certificate, so the DJ is told to look at the TLS setting.
    /// </summary>
    public bool NoAnswer { get; }
}

/// <summary>Source-client handshakes for Icecast (HTTP PUT) and Shoutcast v1/v2.</summary>
public static class SourceConnection
{
    /// <summary>How long the server may take to accept the connection, and to answer each line of the handshake.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long the whole handshake may take, from the first connection attempt to the last header line (audit 26 dec).
    /// Each line had its own limit, but a wrong port whose server kept talking (a line every few seconds, or one header
    /// after another) left the stream on "Connecting" for ever, without a retry. Past this it is a time-out, retried.
    /// </summary>
    public static readonly TimeSpan DefaultHandshakeDeadline = TimeSpan.FromSeconds(15);

    /// <summary>Header lines a server may send in its answer to the handshake; a real one sends fewer than ten.</summary>
    internal const int MaxHeaderLines = 50;

    /// <summary>
    /// How long one write of audio may wait for the server to take it (review 25 nov, 2.1). Without a limit a line that
    /// went dead without closing (Wi-Fi gone, a router restarting) left the write waiting until the operating system
    /// gave up: tens of seconds on Windows, up to a quarter of an hour on Linux, and all that time the app said ON AIR.
    /// </summary>
    public static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Connects and logs in as the stream source. A server that does not answer in time, or does not finish the handshake
    /// within <paramref name="deadline"/>, raises a <see cref="TimeoutException"/>; only cancelling <paramref name="ct"/>
    /// raises an <see cref="OperationCanceledException"/>, so callers can tell "the DJ stopped the stream" apart from
    /// "the server is slow" (which must be retried). With <see cref="StreamSettings.Encrypted"/> the connection is TLS,
    /// with the server's certificate checked as usual (a <see cref="StreamTlsException"/> when it is not valid).
    /// </summary>
    public static async Task<(TcpClient Client, Stream Stream)> ConnectAsync(StreamSettings s, CancellationToken ct = default, TimeSpan? timeout = null,
                                                                             TimeSpan? sendTimeout = null, TimeSpan? deadline = null)
    {
        var limit = timeout ?? DefaultTimeout;
        var whole = deadline ?? DefaultHandshakeDeadline;
        var port = SourcePort(s);
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(whole);
        TcpClient? client = null;
        try
        {
            client = await ConnectTcpAsync(s.Host, port, limit, overall.Token);
            // for the audio that follows the handshake (written synchronously): a write that waits longer fails
            client.SendTimeout = (int)Math.Clamp((sendTimeout ?? DefaultSendTimeout).TotalMilliseconds, 1, int.MaxValue);
            Stream stream = client.GetStream();
            if (s.Encrypted) stream = await StartTlsAsync(stream, s.Host, limit, overall.Token);
            if (s.Kind == ServerKind.Icecast) await HandshakeIcecast(stream, s, overall.Token, limit);
            else await HandshakeShoutcast(stream, s, overall.Token, limit);
            return (client, stream);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client?.Dispose();
            throw new TimeoutException($"The server did not finish the handshake within {whole.TotalSeconds:0} s.");
        }
        catch { client?.Dispose(); throw; }
    }

    /// <summary>The port the source connects to: Icecast uses the server port, Shoutcast the listener port + 1.</summary>
    public static int SourcePort(StreamSettings s) => s.Kind == ServerKind.Icecast ? s.Port : s.Port + 1;

    /// <summary>
    /// Wraps the connection in TLS. The certificate is checked the normal way (the operating system's trusted roots, the
    /// server's name, the dates); there is no way to skip that: a stream password must never go to a server that only
    /// claims to be the right one.
    /// </summary>
    private static async Task<Stream> StartTlsAsync(Stream inner, string host, TimeSpan limit, CancellationToken ct)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        using var step = CancellationTokenSource.CreateLinkedTokenSource(ct);
        step.CancelAfter(limit);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = BareHost(host) }, step.Token);
            return ssl;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await ssl.DisposeAsync();
            throw new StreamTlsException($"The server did not start the encrypted connection within {limit.TotalSeconds:0} s.",
                                         new TimeoutException(), noAnswer: true);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException && !ct.IsCancellationRequested)
        {
            await ssl.DisposeAsync();
            throw new StreamTlsException("The encrypted connection could not be made: " + ex.Message, ex);
        }
        catch { await ssl.DisposeAsync(); throw; }
    }

    /// <summary>
    /// Looks the server up and tries its addresses one by one, each with its own time limit, IPv4 first. Many radio
    /// servers only open their port on IPv4; a silently dropped IPv6 attempt must not use up the time for all of them.
    /// </summary>
    private static async Task<TcpClient> ConnectTcpAsync(string host, int port, TimeSpan limit, CancellationToken ct)
    {
        IPAddress[] addresses;
        host = BareHost(host);
        if (IPAddress.TryParse(host, out var literal)) addresses = new[] { literal };
        else
        {
            using var lookupLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lookupLimit.CancelAfter(limit);
            try { addresses = await Dns.GetHostAddressesAsync(host, lookupLimit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The address of {host} could not be looked up within {limit.TotalSeconds:0} s.");
            }
        }
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);

        Exception? last = null;
        foreach (var address in ConnectOrder(addresses))
        {
            var client = new TcpClient(address.AddressFamily) { NoDelay = true };
            using var attemptLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptLimit.CancelAfter(limit);
            try
            {
                await client.ConnectAsync(address, port, attemptLimit.Token);
                return client;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                client.Dispose();
                last ??= new TimeoutException($"No connection to {host}:{port} within {limit.TotalSeconds:0} s.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                client.Dispose();
                last = ex;                                      // refused or unreachable: try the next address
            }
            catch { client.Dispose(); throw; }                  // stopped by the DJ, or the whole handshake took too long
        }
        throw last!;
    }

    /// <summary>IPv4 addresses first, then the others, each group in the order the name lookup gave them.</summary>
    internal static IEnumerable<IPAddress> ConnectOrder(IEnumerable<IPAddress> addresses)
    {
        var list = addresses.ToList();
        return list.Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                   .Concat(list.Where(a => a.AddressFamily != AddressFamily.InterNetwork));
    }

    internal static string SafeHeader(string? v) => (v ?? "").Replace("\r", " ").Replace("\n", " ");

    /// <summary>The host without the brackets an IPv6 address may have been typed with.</summary>
    internal static string BareHost(string? host)
    {
        var h = host?.Trim() ?? "";
        return h.Length > 1 && h[0] == '[' && h[^1] == ']' ? h[1..^1] : h;
    }

    /// <summary>The host as it goes into an address or a Host header: an IPv6 address in brackets ("[2001:db8::1]").</summary>
    internal static string HostForUrl(string? host)
    {
        var h = BareHost(host);
        return System.Net.IPAddress.TryParse(h, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{h}]" : h;
    }

    /// <summary>
    /// The mountpoint as the path of the request: each part percent-encoded, so "/mijn show" goes as "/mijn%20show"
    /// (Icecast decodes it again). A space in the request line made the request invalid.
    /// </summary>
    internal static string MountPath(string? mount)
    {
        var m = (mount ?? "").Trim();
        if (!m.StartsWith('/')) m = "/" + m;
        return string.Join('/', m.Split('/').Select(Uri.EscapeDataString));
    }

    /// <summary>
    /// The characters of the handshake (review 25 nov, 2.7h). It went out as ASCII, so an é or ü in the station name, the
    /// description or the genre reached the server as a question mark, and a password with such a letter could never
    /// log in. A handshake cannot say which characters it uses, so it follows the DJ's choice "Tekens in de titel", like
    /// the title itself: all characters = UTF-8, simple characters = Latin-1.
    /// </summary>
    internal static Encoding HandshakeEncoding(StreamSettings s) =>
        s.TitleCharacters == TitleCharacters.SimpleCharacters ? Encoding.Latin1 : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>A text for a handshake header (name, genre, description, address): one line, in the characters of <see cref="HandshakeEncoding"/>.</summary>
    internal static string HeaderText(StreamSettings s, string? v) => SafeHeader(TitleText(s, v ?? ""));

    private static async Task HandshakeIcecast(Stream ns, StreamSettings s, CancellationToken ct, TimeSpan limit)
    {
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.User}:{s.Password}"));
        var req = new StringBuilder()
            .Append($"PUT {SafeHeader(MountPath(s.Mount))} HTTP/1.1\r\n")
            .Append($"Host: {SafeHeader(HostForUrl(s.Host))}:{s.Port}\r\n")
            .Append($"Authorization: Basic {auth}\r\n")
            .Append("User-Agent: TiroliaDJ/0.1\r\n")
            .Append("Content-Type: audio/mpeg\r\n")
            .Append($"Ice-Name: {HeaderText(s, s.Name)}\r\n")
            .Append($"Ice-Genre: {HeaderText(s, s.Genre)}\r\n")
            .Append($"Ice-Description: {HeaderText(s, s.Description)}\r\n")
            .Append($"Ice-Url: {HeaderText(s, s.Url)}\r\n")
            .Append($"Ice-Public: {(s.Public ? 1 : 0)}\r\n")
            .Append($"Ice-Audio-Info: bitrate={s.Bitrate};samplerate=44100;channels=2\r\n")
            .Append("Expect: 100-continue\r\n\r\n").ToString();
        await ns.WriteAsync(HandshakeEncoding(s).GetBytes(req), ct);

        var line = await ReadLineAsync(ns, ct, limit);
        var (code, reason) = StatusOf(line);
        if (code is 401 or 403)
        {
            // Icecast says why in the status text or in the body: "Mountpoint in use" is not a wrong password. A server
            // that closes or goes quiet after the status line is a refusal all the same.
            var body = "";
            try
            {
                var headers = await ReadHeadersAsync(ns, ct, RefusalReadLimit);
                body = await ReadShortBodyAsync(ns, headers, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
            if (InUse(reason) || InUse(body)) throw new StreamMountInUseException($"The server says the mountpoint is in use ({OneLine(reason)}).");
            throw new StreamAuthException("Server rejected the source password.");
        }
        if (code is not (100 or 200)) throw new IOException($"Icecast refused the stream: {OneLine(line)}");
        await ReadHeadersAsync(ns, ct, limit);                  // the rest of the answer, up to the empty line
    }

    private static async Task HandshakeShoutcast(Stream ns, StreamSettings s, CancellationToken ct, TimeSpan limit)
    {
        var pw = s.Kind == ServerKind.Shoutcast2 ? $"{s.Password}:#{s.StreamId}" : s.Password;
        // the password itself, never made simpler; a line break in it would end the line and start another
        await ns.WriteAsync(HandshakeEncoding(s).GetBytes(SafeHeader(pw) + "\r\n"), ct);
        var line = await ReadLineAsync(ns, ct, limit);
        if (!line.StartsWith("OK"))
        {
            if (InUse(line)) throw new StreamMountInUseException($"The server says the stream is in use ({OneLine(line)}).");
            throw new StreamAuthException($"Shoutcast refused the password ({OneLine(line)}).");
        }
        await ReadHeadersAsync(ns, ct, limit);                  // "icy-caps:11" etc.

        var hdr = new StringBuilder()
            .Append("content-type:audio/mpeg\r\n")
            .Append($"icy-name:{HeaderText(s, s.Name)}\r\n")
            .Append($"icy-genre:{HeaderText(s, s.Genre)}\r\n")
            .Append($"icy-url:{HeaderText(s, s.Url)}\r\n")
            .Append($"icy-pub:{(s.Public ? 1 : 0)}\r\n")
            .Append($"icy-br:{s.Bitrate}\r\n\r\n").ToString();
        await ns.WriteAsync(HandshakeEncoding(s).GetBytes(hdr), ct);
    }

    /// <summary>"HTTP/1.0 403 Mountpoint in use" → (403, "Mountpoint in use"). A line that is no status line gives code 0.</summary>
    internal static (int Code, string Reason) StatusOf(string line)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var code)) return (0, line);
        return (code, parts.Length > 2 ? parts[2] : "");
    }

    /// <summary>Another source holds the mountpoint ("Mountpoint in use", "Stream in use", "already connected").</summary>
    internal static bool InUse(string? text) => text != null &&
        (text.Contains("in use", StringComparison.OrdinalIgnoreCase) || text.Contains("already connected", StringComparison.OrdinalIgnoreCase));

    private static string OneLine(string text) => text.Length > 200 ? text[..200] : text;

    /// <summary>How long the rest of a refusal (its headers and the start of its body) is waited for, per line.</summary>
    private static readonly TimeSpan RefusalReadLimit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Reads header lines up to the empty line and returns them. More than <see cref="MaxHeaderLines"/> is not a stream
    /// server's answer: an <see cref="IOException"/>, so the stream tries again instead of reading for ever.
    /// </summary>
    internal static async Task<List<string>> ReadHeadersAsync(Stream st, CancellationToken ct, TimeSpan limit)
    {
        var lines = new List<string>();
        while (true)
        {
            var line = await ReadLineAsync(st, ct, limit);
            if (line.Length == 0) return lines;
            if (lines.Count >= MaxHeaderLines) throw new IOException("The server sent too many header lines; this is not a stream server's answer.");
            lines.Add(line);
        }
    }

    /// <summary>
    /// The start of the body of a refusal (Icecast 2.4 puts "Mountpoint in use" there), at most 1 KB and 2 s: only used
    /// to tell "in use" from "wrong password". Whatever goes wrong here gives "" (a refusal stays a refusal).
    /// </summary>
    private static async Task<string> ReadShortBodyAsync(Stream st, List<string> headers, CancellationToken ct)
    {
        int want = 1024;
        foreach (var h in headers)
            if (h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(h[15..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var length)) want = Math.Min(want, length);
        if (want <= 0) return "";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        var buffer = new byte[want];
        int got = 0;
        try
        {
            while (got < want)
            {
                int n = await st.ReadAsync(buffer.AsMemory(got), limit.Token);
                if (n == 0) break;
                got += n;
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        return Encoding.UTF8.GetString(buffer, 0, got);
    }

    /// <summary>Reads one handshake line. Silence for longer than <paramref name="limit"/> is a <see cref="TimeoutException"/>.</summary>
    internal static async Task<string> ReadLineAsync(Stream st, CancellationToken ct, TimeSpan? limit = null)
    {
        var wait = limit ?? DefaultTimeout;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait);
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            int n;
            try { n = await st.ReadAsync(one, timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The server did not answer within {wait.TotalSeconds:0} s.");
            }
            if (n == 0) throw new IOException("Server closed the connection during the handshake.");
            if (one[0] == '\n') break;
            if (one[0] != '\r') sb.Append((char)one[0]);
            if (sb.Length > 4096) throw new IOException("Handshake line too long.");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ the "now playing" title

    /// <summary>How long one title update may take.</summary>
    internal static readonly TimeSpan TitleTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// One client for every title update of the app (audit 26 dec): a new one per song left sockets behind on old PCs.
    /// Redirections are not followed (a title update is never sent on, with its password, to another address).
    /// </summary>
    private static readonly Lazy<HttpClient> TitleClient = new(() =>
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),      // a server that moves to another address is found again
        }, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };   // each request has its own limit
        // Shoutcast v1 only answers admin.cgi to a browser
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (TiroliaDJ)");
        return http;
    });

    /// <summary>
    /// Update the "now playing" text on the server. Throws when the server did not take it: a <see cref="TimeoutException"/>,
    /// an <see cref="HttpRequestException"/> (with the status for an answer that is not 2xx, also a redirection) or a
    /// network error. The messages never hold the password.
    /// </summary>
    public static Task UpdateMetadataAsync(StreamSettings s, string song, CancellationToken ct = default) =>
        UpdateMetadataAsync(TitleClient.Value, s, song, ct);

    internal static async Task UpdateMetadataAsync(HttpClient http, StreamSettings s, string song, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TitleTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, MetadataUrl(s, song));
        if (s.Kind == ServerKind.Icecast)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.User}:{s.Password}")));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No answer within {TitleTimeout.TotalSeconds:0} s.");
        }
    }

    /// <summary>
    /// The text the stream server gets as "now playing", and so also the text the website gets: both must show the
    /// same. With <see cref="TitleCharacters.AllCharacters"/> it is the caption as it is ("Dvořák" stays), only an
    /// "e" plus a separate accent sign becomes the one letter "é". With <see cref="TitleCharacters.SimpleCharacters"/>
    /// it is kept within Latin-1 (<see cref="ToLatin1"/>: "Dvořák" becomes "Dvorák").
    /// </summary>
    public static string TitleText(StreamSettings s, string caption)
    {
        if (s.TitleCharacters == TitleCharacters.SimpleCharacters) return ToLatin1(caption);
        try { return caption.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return caption; }   // broken text: as it is
    }

    /// <summary>
    /// The address that sets the "now playing" text (<see cref="TitleText"/>). Titles with accents need care
    /// (REVIEW.md H13), and the DJ chooses how far to go (<see cref="StreamSettings.TitleCharacters"/>):
    /// <list type="bullet">
    /// <item><b>Icecast</b>: the text is sent as UTF-8 and says so (<c>charset=UTF-8</c>), so Icecast converts it to
    /// whatever its mount uses. A mount set to UTF-8 (the Tirolia server, seen on /gemist: š and ž came through
    /// for months) shows every character. A mount still on Latin-1 cannot: that is what "simple characters" is for.
    /// The user name and password go in the Authorization header, never in the address.</item>
    /// <item><b>Shoutcast v1</b> (and Icecast's Shoutcast-compatible <c>admin.cgi</c>) passes the bytes on as they are.
    /// All characters: UTF-8 bytes, which a UTF-8 server needs (Latin-1 bytes became "?" there: DJ Ben's
    /// "Sch?rzenj?ger", May 2026). Simple characters: Latin-1 bytes, for a real old Shoutcast v1 and its players.</item>
    /// <item><b>Shoutcast v2</b> works in UTF-8.</item>
    /// </list>
    /// <para><b>The Shoutcast password is in the address</b> (<c>pass=</c>): <c>admin.cgi</c> takes the source password in
    /// no other way (a Basic login there is the admin account, which a DJ does not have, and Icecast's Shoutcast-compatible
    /// <c>admin.cgi</c>, which Tirolia uses, reads only <c>pass=</c>). So: the address is never written to the log,
    /// redirections are not followed, and with TLS on (Shoutcast v2) it goes over https. Shoutcast v1 has no TLS: there
    /// it travels readable, like the log-in itself.</para>
    /// <para>An IPv6 address goes in brackets; with TLS on the address is https.</para>
    /// </summary>
    internal static string MetadataUrl(StreamSettings s, string song)
    {
        var text = TitleText(s, song);
        var root = $"{(s.Encrypted ? "https" : "http")}://{HostForUrl(s.Host)}:{s.Port}";
        if (s.Kind == ServerKind.Icecast)
        {
            var mount = s.Mount.StartsWith('/') ? s.Mount : "/" + s.Mount;
            return $"{root}/admin/metadata?mode=updinfo&mount={Uri.EscapeDataString(mount)}&song={Uri.EscapeDataString(text)}&charset=UTF-8";
        }
        if (s.Kind == ServerKind.Shoutcast1)
        {
            var escaped = s.TitleCharacters == TitleCharacters.SimpleCharacters ? EscapeLatin1(text) : Uri.EscapeDataString(text);
            return $"{root}/admin.cgi?pass={EscapePassword(s)}&mode=updinfo&song={escaped}";
        }
        return $"{root}/admin.cgi?sid={s.StreamId}&pass={EscapePassword(s)}&mode=updinfo&song={Uri.EscapeDataString(text)}";
    }

    /// <summary>
    /// The Shoutcast password inside the address of a title update, in the same bytes as it went out when the stream
    /// logged in (<see cref="HandshakeEncoding"/>): the server compares bytes. Since 25 nov the log-in follows "Tekens
    /// in de titel", but this address still sent UTF-8. With "Alleen eenvoudige tekens" and a password with an accent
    /// the stream was on the air and the server refused every title, without a word (second look by the reviewer).
    /// </summary>
    internal static string EscapePassword(StreamSettings s) => s.TitleCharacters == TitleCharacters.SimpleCharacters
        ? EscapeBytes(Encoding.Latin1.GetBytes(SafeHeader(s.Password)))
        : Uri.EscapeDataString(SafeHeader(s.Password));

    /// <summary>Percent-encodes text as Latin-1 bytes, the way <see cref="Uri.EscapeDataString"/> does for UTF-8.</summary>
    internal static string EscapeLatin1(string text) => EscapeBytes(Encoding.Latin1.GetBytes(ToLatin1(text)));

    /// <summary>Percent-encodes bytes: letters, digits and - _ . ~ stay, everything else becomes %XX.</summary>
    private static string EscapeBytes(byte[] bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            char c = (char)b;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.' or '~') sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Makes text fit Latin-1 without losing more than needed. Tag editors love typographic quotes and dashes ("Don’t",
    /// "Live – 1998"), and names from Eastern Europe use letters Latin-1 lacks ("Dvořák"). Plain Latin-1 would turn
    /// each into a question mark; this keeps the quote, the dash and the base letter.
    /// </summary>
    internal static string ToLatin1(string text)
    {
        // "e" + a separate accent sign (as some Mac and Linux tag editors store it) becomes the one letter "é" first
        try { text = text.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { }   // broken text: as it is
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch <= 'ÿ') { sb.Append(ch); continue; }
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;   // an accent with no letter to join
            if (char.IsSurrogate(ch)) { if (char.IsHighSurrogate(ch)) sb.Append('?'); continue; }   // emoji: one '?' per symbol
            switch (ch)
            {
                case '‘' or '’' or '‚' or '‛' or '′': sb.Append('\''); continue;
                case '“' or '”' or '„' or '‟' or '″': sb.Append('"'); continue;
                case '‐' or '‑' or '‒' or '–' or '—' or '―' or '−': sb.Append('-'); continue;
                case '…': sb.Append("..."); continue;
                case '€': sb.Append("EUR"); continue;
            }
            var basis = ch.ToString().Normalize(NormalizationForm.FormD)[0];   // 'ř' -> 'r' + combining caron
            sb.Append(basis <= 'ÿ' ? basis : '?');
        }
        return sb.ToString();
    }
}
