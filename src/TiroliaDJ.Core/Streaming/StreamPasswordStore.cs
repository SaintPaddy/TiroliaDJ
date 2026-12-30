using System.Text;
using System.Text.Json;

namespace TiroliaDJ.Core.Streaming;

/// <summary>What <see cref="StreamPasswordStore"/> found when it looked at the password file.</summary>
public enum PasswordFileState
{
    /// <summary>The file was read.</summary>
    Read,
    /// <summary>There is no file: no station has a kept password.</summary>
    NoFile,
    /// <summary>
    /// There is a file, but it could not be read, also not after trying again: locked by a virus scanner or backup
    /// software, damaged, or encrypted for another Windows user or PC. It is left alone for the rest of the session.
    /// </summary>
    Unreadable,
}

/// <summary>What <see cref="StreamPasswordStore.Save(string, IReadOnlyDictionary{string, string}, IReadOnlyCollection{string}?, out Dictionary{string, string})"/> did.</summary>
public enum PasswordSaveResult
{
    /// <summary>The file now holds exactly the passwords that were given (or there is no file, when there were none).</summary>
    Saved,
    /// <summary>
    /// The file could not be read when the settings were loaded and still cannot: it was not touched, so the passwords
    /// in it are not lost. Passwords typed in this session only live until the app closes.
    /// </summary>
    LeftAlone,
}

/// <summary>
/// Keeps the passwords of the stream servers outside <c>settings.json</c> (review 25 nov, 3.1). They stood there in
/// readable text, also in its backup, and the data folder is what a DJ sends in when he asks for help: his password
/// went along. Now <c>settings.json</c> holds no password at all, and <c>stream.passwords</c> holds them per station
/// (<see cref="StationProfile.Id"/>), kept like the website's login (<see cref="UserOnlyFile"/>): on Windows encrypted
/// for the Windows user, on Linux readable only by the user and outside the data folder.
/// <para>What follows from that: a data folder copied to another PC or to another Windows user brings everything except
/// the passwords. The DJ types them once in Settings > Zenders.</para>
/// <para><b>A file that cannot be read is never thrown away</b> (audit 26 dec). Before, one failed read (a virus scanner
/// holding the file for a moment, a hiccup of the Windows encryption) gave "no passwords", and the next save of the
/// settings wrote that: the file was deleted and every station's password was gone. Now reading is tried three times,
/// "no file" and "cannot read the file" are told apart, and a file that could not be read is not deleted or
/// overwritten for the rest of the session (<see cref="IsUnreadable"/>). A save in that session first tries to read it
/// again and, when that works, keeps what was in it. Only the DJ can decide to start afresh
/// (<see cref="SetAside"/>), and even then the old file is kept under another name.</para>
/// </summary>
public static class StreamPasswordStore
{
    public const string FileName = "stream.passwords";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TiroliaDJ stream passwords v1");

    /// <summary>How often a read is tried before the file counts as unreadable, and the pause in between.</summary>
    internal const int ReadAttempts = 3;
    internal static readonly TimeSpan ReadRetryPause = TimeSpan.FromMilliseconds(150);

    /// <summary>The password files that could not be read in this session (full paths).</summary>
    private static readonly HashSet<string> Unreadable = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>The file for this PC and user.</summary>
    public static string DefaultPath => UserOnlyFile.DefaultPath(FileName);

    /// <summary>
    /// The file that belongs to a settings file: <see cref="DefaultPath"/> for the app's own settings (null), next to
    /// the settings file for any other (tests, tools).
    /// </summary>
    public static string PathFor(string? settingsPath) => settingsPath == null
        ? DefaultPath
        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, FileName);

    /// <summary>
    /// The password file could not be read in this session: it is left alone until the app closes, a save in between
    /// first tries to read it again, and the DJ is told that his saved passwords could not be read.
    /// </summary>
    public static bool IsUnreadable(string path)
    {
        lock (Unreadable) return Unreadable.Contains(Path.GetFullPath(path));
    }

    /// <summary>
    /// The kept passwords by station id. Empty when there are none or the file cannot be read (damaged, another Windows
    /// user's file, another PC): the DJ then types the password again, and the server says so when he forgets.
    /// A file that cannot be read is remembered as such (<see cref="IsUnreadable"/>); it is never removed because of that.
    /// </summary>
    public static Dictionary<string, string> Load(string path) => Load(path, out _);

    /// <inheritdoc cref="Load(string)"/>
    public static Dictionary<string, string> Load(string path, out PasswordFileState state)
    {
        var read = TryRead(path, out state);
        if (state == PasswordFileState.Unreadable)
        {
            lock (Unreadable) Unreadable.Add(Path.GetFullPath(path));
            Log.Warn("Stream passwords: the file with the saved passwords could not be read; it is left untouched in this session.");
        }
        return read;
    }

    /// <summary>Reads the file, three times when it fails. Changes nothing: not the file, not what this session knows of it.</summary>
    private static Dictionary<string, string> TryRead(string path, out PasswordFileState state)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var bytes = UserOnlyFile.Read(path, Entropy);
                if (bytes == null) { state = PasswordFileState.NoFile; return new(); }
                var read = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes) ?? new();
                foreach (var id in read.Where(p => string.IsNullOrEmpty(p.Value)).Select(p => p.Key).ToList()) read.Remove(id);
                state = PasswordFileState.Read;
                return read;
            }
            // locked for a moment (virus scanner, backup or sync software) or a hiccup of the encryption: try again
            catch (Exception) when (attempt < ReadAttempts) { Thread.Sleep(ReadRetryPause); }
            catch (Exception) { state = PasswordFileState.Unreadable; return new(); }
        }
    }

    /// <summary>Keeps exactly these passwords (no station with a password: no file). Throws when it cannot be written.</summary>
    public static void Save(string path, IReadOnlyDictionary<string, string> passwords) => Save(path, passwords, null, out _);

    /// <summary>
    /// Keeps exactly these passwords (no station with a password: no file). Throws when it cannot be written.
    /// <para>When the file could not be read in this session (<see cref="IsUnreadable"/>) it is read once more first:</para>
    /// <list type="bullet">
    /// <item>Still unreadable: the file is not touched at all and <see cref="PasswordSaveResult.LeftAlone"/> comes back.</item>
    /// <item>Readable now: the passwords in it of the stations in <paramref name="stations"/> (all of them, when null)
    /// that were not given are kept too, and come back in <paramref name="recovered"/>, so the app can use them.</item>
    /// </list>
    /// </summary>
    public static PasswordSaveResult Save(string path, IReadOnlyDictionary<string, string> passwords, IReadOnlyCollection<string>? stations,
                                          out Dictionary<string, string> recovered)
    {
        recovered = new();
        if (IsUnreadable(path))
        {
            var kept = TryRead(path, out var state);
            if (state == PasswordFileState.Unreadable) return PasswordSaveResult.LeftAlone;
            foreach (var (id, password) in kept)
                if (!passwords.ContainsKey(id) && (stations == null || stations.Contains(id))) recovered[id] = password;
            if (recovered.Count > 0) passwords = passwords.Concat(recovered).ToDictionary(p => p.Key, p => p.Value);
            Forget(path);
        }
        if (passwords.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);       // throws when it cannot go: an old password must not stay behind
            UserOnlyFile.Delete(path);                      // and a temporary file left by a power cut
            return PasswordSaveResult.Saved;
        }
        UserOnlyFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(passwords), Entropy);
        return PasswordSaveResult.Saved;
    }

    /// <summary>
    /// The DJ chose to start afresh with a password file that cannot be read (Settings > Zenders): the file is renamed
    /// to <c>stream.passwords.unreadable-&lt;date&gt;-&lt;time&gt;</c>, never deleted, and the next save writes a new one.
    /// Returns the new name, or null when the file could not be renamed (still locked); it is then still left alone.
    /// </summary>
    public static string? SetAside(string path)
    {
        try
        {
            if (!File.Exists(path)) { Forget(path); return null; }
            var aside = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            for (int n = 2; File.Exists(aside); n++) aside = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}-{n}";
            File.Move(path, aside);
            Forget(path);
            Log.Info("Stream passwords: the unreadable password file was set aside at the DJ's request; a new one is made at the next save.");
            return aside;
        }
        catch (Exception) { return null; }
    }

    private static void Forget(string path)
    {
        lock (Unreadable) Unreadable.Remove(Path.GetFullPath(path));
    }
}
