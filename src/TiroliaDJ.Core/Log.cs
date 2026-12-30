using System.Collections.Concurrent;

namespace TiroliaDJ.Core;

/// <summary>
/// A plain text log per day in the data folder (<c>logs\tiroliadj-2026-11-15.log</c>), kept for 14 days. The developer
/// cannot look at the DJs' PCs, so this is how problems become visible afterwards: device trouble, stream drops,
/// unexpected errors.
/// <list type="bullet">
/// <item>Writing happens on a background thread: a caller (also the audio thread) only puts the line in a queue.</item>
/// <item>The same message repeated within a minute is written once, followed by "(repeated N times)", so a
/// problem that recurs every 100 ms cannot fill the disk.</item>
/// <item>It never throws. If the queue is full (the disk is gone), lines are dropped.</item>
/// <item>The summary "(repeated N more times)" is written when the window is over even if no other message follows, and
/// at once by <see cref="Flush"/> (closing, a crash), so the last repeats of a run are never lost.</item>
/// </list>
/// </summary>
public static class Log
{
    /// <summary>Days a log file is kept.</summary>
    public const int KeepDays = 14;
    /// <summary>Within this time a repeated message is only counted (tests shorten it).</summary>
    internal static TimeSpan RepeatWindow { get; set; } = TimeSpan.FromMinutes(1);

    private static readonly BlockingCollection<(DateTime Time, string Level, string Message, Exception? Error)> Queue = new(10_000);
    private static readonly object StartLock = new();
    private static Thread? _writer;
    private static volatile int _pending;

    /// <summary>Tests point the log somewhere else.</summary>
    internal static string? FolderOverride { get; set; }

    public static string Folder => FolderOverride ?? Path.Combine(AppSettings.Dir, "logs");

    public static void Info(string message) => Add("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Add("WARN", message, ex);
    public static void Error(string message, Exception? ex = null) => Add("ERROR", message, ex);

    private static void Add(string level, string message, Exception? ex)
    {
        try
        {
            EnsureWriter();
            Interlocked.Increment(ref _pending);
            if (!Queue.TryAdd((DateTime.Now, level, message.Replace("\r", " ").Replace("\n", " "), ex))) Interlocked.Decrement(ref _pending);
        }
        catch (Exception) { }
    }

    /// <summary>
    /// Waits (at most <paramref name="timeoutMs"/>) until everything queued is on disk, including the summary of messages
    /// that were suppressed as repeats; for crashes, closing and tests.
    /// </summary>
    public static void Flush(int timeoutMs = 2000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        if (_writer != null)                                   // nothing was ever logged: nothing to write
        {
            Interlocked.Increment(ref _pending);
            try { if (!Queue.TryAdd((DateTime.Now, FlushMarker, "", null))) Interlocked.Decrement(ref _pending); }
            catch (Exception) { Interlocked.Decrement(ref _pending); }
        }
        while (_pending > 0 && Environment.TickCount64 < until) Thread.Sleep(5);
    }

    /// <summary>A queue entry that is no message: write the summaries of suppressed repeats now.</summary>
    private const string FlushMarker = "\u0001flush";
    /// <summary>How long the writer waits for a message before it looks whether a repeat window ended meanwhile.</summary>
    private static readonly int IdleCheckMs = 2_000;

    private static void EnsureWriter()
    {
        if (_writer != null) return;
        lock (StartLock)
        {
            if (_writer != null) return;
            _writer = new Thread(WriteLoop) { IsBackground = true, Name = "TiroliaDJ log", Priority = ThreadPriority.BelowNormal };
            _writer.Start();
        }
    }

    // ---------------------------------------------------------------- writer thread only

    // the last few messages written, with how often each came again since (two messages that alternate are suppressed too)
    private static readonly List<(string Key, DateTime At, int Repeats)> Recent = new();
    private static DateTime _cleanedOn;

    private static void WriteLoop()
    {
        while (true)
        {
            if (!Queue.TryTake(out var item, IdleCheckMs))
            {
                // quiet for a while: a run of repeats whose window is over gets its summary now, not at the next message
                try { WriteSummaries(DateTime.Now, all: false); } catch (Exception) { }
                continue;
            }
            try
            {
                if (item.Level == FlushMarker) WriteSummaries(DateTime.Now, all: true);
                else Write(item.Time, item.Level, item.Message, item.Error);
            }
            catch (Exception) { /* a log that cannot be written must never get in the way of the broadcast */ }
            finally { Interlocked.Decrement(ref _pending); }
        }
    }

    /// <summary>
    /// Writes "repeated N more times" for messages that were suppressed: all of them (<paramref name="all"/>, at a flush,
    /// the window goes on) or only those whose window is over (they are forgotten then).
    /// </summary>
    private static void WriteSummaries(DateTime now, bool all)
    {
        var text = "";
        for (int i = Recent.Count - 1; i >= 0; i--)
        {
            var r = Recent[i];
            bool over = now - r.At >= RepeatWindow;
            if (r.Repeats > 0 && (all || over))
            {
                text = Summary(now, r.Key, r.Repeats) + text;
                Recent[i] = (r.Key, r.At, 0);
            }
            if (over) Recent.RemoveAt(i);
        }
        if (text.Length > 0) Append(now, text);
    }

    private static string Summary(DateTime time, string key, int repeats) =>
        $"{time:yyyy-MM-dd HH:mm:ss.fff} INFO  (\"{Short(key)}\" repeated {repeats} more times){Environment.NewLine}";

    private static void Append(DateTime time, string text)
    {
        var folder = Folder;
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, $"tiroliadj-{time:yyyy-MM-dd}.log"), text);
        if (_cleanedOn != time.Date) { _cleanedOn = time.Date; RemoveOld(folder, time); }
    }

    private static void Write(DateTime time, string level, string message, Exception? ex)
    {
        var key = level + " " + message + (ex == null ? "" : " " + ex.GetType().FullName + ex.Message);
        int i = Recent.FindIndex(r => r.Key == key);
        if (i >= 0 && time - Recent[i].At < RepeatWindow) { Recent[i] = (key, Recent[i].At, Recent[i].Repeats + 1); return; }

        var text = "";
        // report what was suppressed for messages whose window is over (or that make room for this one)
        foreach (var r in Recent.Where(r => r.Repeats > 0 && (time - r.At >= RepeatWindow || r.Key == key)).ToList())
            text += Summary(time, r.Key, r.Repeats);
        Recent.RemoveAll(r => time - r.At >= RepeatWindow || r.Key == key);
        Recent.Add((key, time, 0));
        if (Recent.Count > 8) Recent.RemoveAt(0);
        text += $"{time:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {message}{Environment.NewLine}";
        if (ex != null) text += ex + Environment.NewLine;
        Append(time, text);
    }

    private static string Short(string key) { var m = key.Length > 6 ? key[6..].Trim() : key; return m.Length > 80 ? m[..80] + "..." : m; }

    private static void RemoveOld(string folder, DateTime now)
    {
        foreach (var file in Directory.GetFiles(folder, "tiroliadj-*.log"))
        {
            try { if (File.GetLastWriteTime(file) < now.AddDays(-KeepDays)) File.Delete(file); }
            catch (Exception) { }
        }
    }
}
