using TiroliaDJ.Core.Audio;

namespace TiroliaDJ.Core.Streaming;

public enum EncoderState { Stopped, Connecting, Live, Error }

/// <summary>Encodes the master bus to MP3 and pushes it to Icecast/Shoutcast, reconnecting on failure.</summary>
public sealed class StreamEncoder : IDisposable
{
    /// <summary>Blocks of audio that may wait for the encoder (~ several seconds of audio), as before.</summary>
    internal const int QueueCapacity = 400;

    private readonly AudioEngine _engine;
    private volatile PcmRing? _ring;
    private CancellationTokenSource? _cts;
    private CancellationToken _token;            // of the running stream (also after Stop disposed its source)
    private Task? _worker;
    private volatile StreamSettings _settings = new();
    private volatile string _nowPlaying = "";
    // read on the audio thread for every block: volatile, so it sees "Connecting" at once (audit 26 dec)
    private volatile EncoderState _state = EncoderState.Stopped;

    public EncoderState State { get => _state; private set => _state = value; }
    public string StatusText { get; private set; } = Loc.T("EncOffline");
    public event Action<EncoderState, string>? StatusChanged;

    /// <summary>
    /// The stream server took this title (the song as given to <see cref="UpdateNowPlaying"/>). Raised on a background
    /// thread. The website is told about the song after this, so that it finds the same title on the stream server.
    /// </summary>
    public event Action<string>? TitleDelivered;

    public StreamEncoder(AudioEngine engine) => _engine = engine;

    private void SetStatus(EncoderState s, string text)
    {
        State = s; StatusText = text;
        StatusChanged?.Invoke(s, text);
    }

    public void Start(StreamSettings settings)
    {
        Stop();
        _settings = settings;
        var ring = new PcmRing(QueueCapacity);
        _ring = ring;
        _cts = new CancellationTokenSource();
        _engine.MasterSamples += OnSamples;
        var ct = _token = _cts.Token;
        _worker = Task.Run(() => RunAsync(settings, ring, ct));
    }

    public void Stop()
    {
        _engine.MasterSamples -= OnSamples;
        _cts?.Cancel();
        if (_ring is { } ring) ring.Closed = true;
        try { _worker?.Wait(3000); } catch { }
        _cts?.Dispose(); _cts = null;
        _ring = null;
        _worker = null;
        if (State != EncoderState.Stopped) SetStatus(EncoderState.Stopped, Loc.T("EncOffline"));
    }

    /// <summary>
    /// Called from the audio thread: convert to 16-bit PCM into a slot of the ring and hand off. Never waits, takes no
    /// lock and makes no new memory once the ring is warm (<see cref="PcmRing"/>).
    /// </summary>
    internal void OnSamples(float[] buf, int offset, int count)
    {
        var ring = _ring;
        if (ring == null || _state == EncoderState.Connecting) return;
        ring.TryWrite(buf, offset, count);
    }

    /// <summary>Tests: the ring the audio goes through (null while stopped).</summary>
    internal PcmRing? Ring => _ring;

    /// <summary>
    /// The settings changed without a reason to reconnect (Settings > OK, the same server). What does not belong to the
    /// connection, the characters of the title, counts from the next title on. Since the stations the Settings window
    /// hands over new objects on OK, so without this the encoder went on reading the ones it was started with and
    /// "Tekens in de titel" changed during a show did nothing for the stream (review 25 nov, 1.1).
    /// </summary>
    public void UseSettings(StreamSettings settings) => _settings = settings ?? _settings;

    /// <summary>The title the stream carries (also while not connected: it is sent when the stream goes live).</summary>
    public string NowPlaying => _nowPlaying;

    // ------------------------------------------------------------------ the title (audit 26 dec)

    private string? _pendingTitle;           // the newest title not sent yet
    private int _titleSender;                // 1 while a sender runs
    private bool _titleFailing;              // the last update failed (logged once, until one works again)

    /// <summary>How a title goes to the server (tests replace it).</summary>
    internal Func<StreamSettings, string, CancellationToken, Task> SendTitle { get; set; } = SourceConnection.UpdateMetadataAsync;

    /// <summary>Where problems with the title go (the log file; tests listen in).</summary>
    internal Action<bool, string> TitleLog { get; set; } = (warn, message) => { if (warn) Log.Warn(message); else Log.Info(message); };

    /// <summary>
    /// The new title. Sent by one sender at a time, newest first: two songs in quick succession can never reach the
    /// server in the wrong order (two separate tasks could), and a title that was overtaken is not sent at all.
    /// </summary>
    public void UpdateNowPlaying(string song)
    {
        _nowPlaying = song;
        if (State != EncoderState.Live) return;
        Volatile.Write(ref _pendingTitle, song);
        if (Interlocked.CompareExchange(ref _titleSender, 1, 0) == 0) _ = Task.Run(SendTitlesAsync);
    }

    private async Task SendTitlesAsync()
    {
        while (true)
        {
            var title = Interlocked.Exchange(ref _pendingTitle, null);
            if (title == null)
            {
                Volatile.Write(ref _titleSender, 0);
                // a title that came in just now, after the look above, still gets a sender
                if (Volatile.Read(ref _pendingTitle) == null || Interlocked.CompareExchange(ref _titleSender, 1, 0) != 0) return;
                continue;
            }
            var s = _settings;
            var ct = _token;
            try
            {
                await SendTitle(s, title, ct);
                if (_titleFailing) { _titleFailing = false; TitleLog(false, "Stream: the title reaches the server again."); }
                try { TitleDelivered?.Invoke(title); } catch (Exception) { /* a listener must never stop the sender */ }
            }
            catch (Exception) when (ct.IsCancellationRequested) { }      // the stream was stopped
            catch (Exception ex)
            {
                // the first failure goes to the log (a wrong password, an old server, a firewall), never the password
                if (!_titleFailing) TitleLog(true, $"Stream: the title could not be sent to {s.Host}:{s.Port}: {TitleProblem(ex, s)}");
                _titleFailing = true;
            }
        }
    }

    /// <summary>Why a title update failed, in a line for the log. The password is taken out, should a message hold it.</summary>
    internal static string TitleProblem(Exception ex, StreamSettings s)
    {
        var reason = ex switch
        {
            HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
            HttpRequestException h => h.InnerException?.Message ?? h.Message,
            _ => ex.Message,
        };
        var pw = s.Password ?? "";
        if (pw.Length > 0) reason = reason.Replace(pw, "***").Replace(Uri.EscapeDataString(pw), "***");
        return reason;
    }

    // ------------------------------------------------------------------ the connection

    private async Task RunAsync(StreamSettings s, PcmRing ring, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            System.Net.Sockets.TcpClient? client = null;
            Stream? stream = null;
            try
            {
                if (!Mp3Writer.Available())                       // Linux without libmp3lame0: do not even connect
                {
                    SetStatus(EncoderState.Error, Loc.T("EncNoLame"));
                    await Task.Delay(AuthRetryDelay, ct).ContinueWith(_ => { });
                    continue;
                }
                SetStatus(EncoderState.Connecting, Loc.T("EncConnecting", s.Host, s.Port));
                ring.Clear();                                     // drop stale audio
                (client, stream) = await SourceConnection.ConnectAsync(s, ct, HandshakeTimeout, SendTimeout, HandshakeDeadline);
                // Stop() cancels ct, but a write that the network holds up does not look at it: closing the connection
                // ends that write at once, so stopping never waits for a dead line (and the window never freezes on it)
                var connection = client;
                using var abort = ct.Register(() => { try { connection.Dispose(); } catch (Exception) { } });
                using var lame = Mp3Writer.Create(stream, 44100, 2, s.Bitrate);
                SetStatus(EncoderState.Live, Loc.T("EncLive", s.Host, s.Port, s.Bitrate));
                if (_nowPlaying.Length > 0) UpdateNowPlaying(_nowPlaying);
                while (!ct.IsCancellationRequested)
                {
                    // an empty ring: wait without holding a pool thread (a blocked wait per stream starved the pool)
                    if (!ring.TryPeek(out var chunk, out var length)) { await Task.Delay(PollInterval, ct).ContinueWith(_ => { }); continue; }
                    lame.Write(chunk, 0, length);
                    ring.Release();                               // the slot goes back to the audio thread
                }
            }
            // Only Stop() ends the loop. Anything else, including a timeout that surfaces as a cancellation, is a
            // network problem: the station must keep trying to get back on air by itself.
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (StreamAuthException)
            {
                SetStatus(EncoderState.Error, Loc.T("EncAuth"));
                await Task.Delay(AuthRetryDelay, ct).ContinueWith(_ => { });
            }
            catch (StreamMountInUseException)
            {
                // usually this PC's own previous connection, which the server has not let go yet: not the password
                SetStatus(EncoderState.Error, Loc.T("EncMountInUse", s.Host, SourceConnection.SourcePort(s)));
                await Task.Delay(MountInUseRetryDelay, ct).ContinueWith(_ => { });
            }
            catch (StreamTlsException ex)
            {
                SetStatus(EncoderState.Error, Loc.T(ex.NoAnswer ? "EncTlsNoAnswer" : "EncTls", s.Host, SourceConnection.SourcePort(s)));
                await Task.Delay(AuthRetryDelay, ct).ContinueWith(_ => { });
            }
            catch (TimeoutException)
            {
                SetStatus(EncoderState.Error, Loc.T("EncTimeout", s.Host, SourceConnection.SourcePort(s)));   // the port really tried
                await Task.Delay(RetryDelay, ct).ContinueWith(_ => { });
            }
            catch (IOException ex) when (IsSendTimeout(ex))
            {
                // the server took no audio for SendTimeout: the line is dead although nobody closed it. Not on the air
                // any more, so say so and connect again, instead of showing ON AIR until the operating system gives up
                SetStatus(EncoderState.Error, Loc.T("EncStalled", s.Host, SourceConnection.SourcePort(s)));
                await Task.Delay(RetryDelay, ct).ContinueWith(_ => { });
            }
            catch (DllNotFoundException)
            {
                // Linux without the MP3 encoder: installing libmp3lame0 is the fix, retrying is not
                SetStatus(EncoderState.Error, Loc.T("EncNoLame"));
                await Task.Delay(AuthRetryDelay, ct).ContinueWith(_ => { });
            }
            catch (Exception ex)
            {
                SetStatus(EncoderState.Error, Loc.T("EncLost", ex.Message));
                await Task.Delay(RetryDelay, ct).ContinueWith(_ => { });
            }
            finally
            {
                if (stream is System.Net.Security.SslStream ssl) { try { ssl.Dispose(); } catch (Exception) { } }
                client?.Dispose();
            }
        }
    }

    /// <summary>A write that waited <see cref="SendTimeout"/> in vain; also when TLS wraps the socket's error once more.</summary>
    private static bool IsSendTimeout(Exception ex)
    {
        for (var e = ex.InnerException; e != null; e = e.InnerException)
            if (e is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.TimedOut }) return true;
        return false;
    }

    /// <summary>How long the server may take to answer while connecting (tests use a short one).</summary>
    internal TimeSpan HandshakeTimeout { get; set; } = SourceConnection.DefaultTimeout;
    /// <summary>How long the whole handshake may take (tests use a short one).</summary>
    internal TimeSpan HandshakeDeadline { get; set; } = SourceConnection.DefaultHandshakeDeadline;
    /// <summary>How long a write of audio may wait for the server (tests use a short one).</summary>
    internal TimeSpan SendTimeout { get; set; } = SourceConnection.DefaultSendTimeout;
    /// <summary>Pause before the next attempt after a network problem.</summary>
    internal TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Pause before the next attempt after the server refused the password.</summary>
    internal TimeSpan AuthRetryDelay { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>Pause before the next attempt when the server still has another source on the mountpoint.</summary>
    internal TimeSpan MountInUseRetryDelay { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>How often the encoder thread looks for new audio when the ring is empty (an audio block is ~20-100 ms).</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    public void Dispose() => Stop();
}
