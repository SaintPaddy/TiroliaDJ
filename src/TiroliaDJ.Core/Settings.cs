using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TiroliaDJ.Core.Streaming;
using TiroliaDJ.Core.Website;

namespace TiroliaDJ.Core;

/// <summary>What the mouse shows when hovering over songs and cut-off texts.</summary>
public enum HoverInfoMode { Off = 0, Text = 1, Details = 2 }

public sealed class AppSettings
{
    /// <summary>Legacy single folder; migrated into <see cref="LibraryFolders"/> on load.</summary>
    public string LibraryFolder { get; set; } = "";
    /// <summary>All music locations (local, network, USB ...).</summary>
    public List<string> LibraryFolders { get; set; } = new();
    /// <summary>Days a track whose file is gone stays hidden (with its edited tags) before a scan clears it away; 1-365.</summary>
    public int KeepMissingDays { get; set; } = Library.LibraryDb.DefaultKeepMissingDays;
    /// <summary>"" = follow the operating system; otherwise en, nl or de.</summary>
    public string Language { get; set; } = "";
    /// <summary>Look of the program: classic, dark, light or contrast.</summary>
    public string Skin { get; set; } = "classic";
    /// <summary>Icon of the windows and the taskbar button: record-waves, microphone or record-mountain.</summary>
    public string AppIcon { get; set; } = "record-waves";
    public HoverInfoMode HoverInfo { get; set; } = HoverInfoMode.Text;
    public string MainDevice { get; set; } = "";
    /// <summary>Default: no headphones at all (most of our DJs never pre-listen); "" = the standard device.</summary>
    public string CueDevice { get; set; } = Audio.AudioEngine.NoDevice;
    public double CrossfadeSeconds { get; set; } = 4;
    public bool AutoDj { get; set; } = true;
    /// <summary>Go on air with the first song as soon as the app opens. Off by default: the DJ presses play when ready.</summary>
    public bool PlayAtStart { get; set; }
    /// <summary>How the volume of different songs is evened out (default: measure every song once and play them equally loud).</summary>
    public Audio.LevelingMode Leveling { get; set; } = Audio.LevelingMode.Normalize;
    /// <summary>Measuring speed seen on this PC (seconds of music per second), used for time estimates.</summary>
    public double AnalysisSpeedX { get; set; } = 15;
    /// <summary>How hard the "radio sound" is pushed (only used in that mode).</summary>
    public Audio.RadioStrength RadioStrength { get; set; } = Audio.RadioStrength.Normal;
    /// <summary>The DJ's own radio-sound values from the advanced panel; null = the strength's preset.</summary>
    public Audio.RadioTuning? RadioCustom { get; set; }
    /// <summary>Tone control on everything the listeners hear; 0 dB everywhere = untouched.</summary>
    public Audio.EqSettings Eq { get; set; } = new();
    /// <summary>The DJ's microphone: device, level, ducking and where it is heard.</summary>
    public Audio.MicSettings Mic { get; set; } = new();
    private List<StationProfile> _stations = new();

    /// <summary>
    /// The stations the DJ streams to (USER 24 nov), at least one after loading. Each has its own stream server, station
    /// details, title, listener count and, for Tirolia-Express, the website link. See <see cref="StationProfile"/>.
    /// </summary>
    public List<StationProfile> Stations
    {
        get
        {
            // settings without stations (new, or a file of before 24 nov) get one here, made of what they had
            if (_stations.Count == 0) _stations.Add(StationProfile.FromOld(_oldStream, _oldListeners, _oldWebsite));
            return _stations;
        }
        set => _stations = value ?? new();
    }

    /// <summary>The <see cref="StationProfile.Id"/> of the station in use; unknown or "" = the first one.</summary>
    public string ActiveStation { get; set; } = "";

    /// <summary>The station in use.</summary>
    [JsonIgnore]
    public StationProfile Station => Stations.Find(p => p.Id == ActiveStation) ?? Stations[0];

    /// <summary>The stream server of the station in use (everything that uses the stream reads this).</summary>
    [JsonIgnore] public StreamSettings Stream { get => Station.Stream ??= new(); set => Station.Stream = value ?? new(); }
    /// <summary>The listener count of the station in use. Not inside <see cref="Stream"/>: changing it must never reconnect.</summary>
    [JsonIgnore] public ListenerSettings Listeners { get => Station.Listeners ??= new(); set => Station.Listeners = value ?? new(); }
    /// <summary>The website link of the station in use (off unless it is a Tirolia-Express station). Never a reason to reconnect.</summary>
    [JsonIgnore] public WebsiteSettings Website { get => Station.Website ??= new(); set => Station.Website = value ?? new(); }

    // "Stream", "Listeners" and "Website" are what settings.json held before the stations. They are still written, with
    // the station in use, so an older TiroliaDJ started on this PC finds its stream server; and read, so a file of before
    // 24 nov becomes the first station (MigrateLegacy). When "Stations" is there, they are not used for anything else.
    private StreamSettings? _oldStream;
    private ListenerSettings? _oldListeners;
    private WebsiteSettings? _oldWebsite;
    [JsonPropertyName("Stream")] public StreamSettings? OldStream { get => Station.Stream; set => _oldStream = value; }
    [JsonPropertyName("Listeners")] public ListenerSettings? OldListeners { get => Station.Listeners; set => _oldListeners = value; }
    [JsonPropertyName("Website")] public WebsiteSettings? OldWebsite { get => Station.Website; set => _oldWebsite = value; }
    /// <summary>The jingle board: sets, buttons, volume, ducking and its window. Not inside <see cref="Stream"/>: never a reason to reconnect.</summary>
    public Jingles.JingleSettings Jingles { get; set; } = new();
    /// <summary>
    /// "Stream starten" also starts the music, the moment the stream is on the air (USER 25 nov; default: the show
    /// begins with the stream). Nothing happens when music plays already. See <see cref="Audio.AudioEngine.StartTheShow"/>.
    /// </summary>
    public bool StartMusicWithStream { get; set; } = true;
    /// <summary>Stopping the stream by hand also stops the decks (default: a DJ who ends the show is done).</summary>
    public bool StopMusicWithStream { get; set; } = true;
    /// <summary>Workspace tabs with their panel layouts; null = one default tab.</summary>
    public WorkspaceSet? Workspaces { get; set; }
    /// <summary>Where the main window was; null = first start (it then opens maximised).</summary>
    public WindowPlacement? Window { get; set; }

    public static string Dir => Environment.GetEnvironmentVariable("TIROLIADJ_DATA") is { Length: > 0 } custom ? custom : System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TiroliaDJ");
    public static string FilePath => System.IO.Path.Combine(Dir, "settings.json");

    /// <summary>
    /// On Linux and macOS the data folder is for the user alone (0700). The passwords and the website's login are kept
    /// elsewhere, but the settings, the library and the log still tell which music folders there are, which accounts
    /// are used and what was played; on a PC with more than one user the others could read that (second look by the
    /// reviewer). With the folder closed, everything in it is. On Windows the profile folder is the user's own already.
    /// Called once at start-up; never throws (a folder that cannot be closed must not stop a broadcast).
    /// </summary>
    public static void KeepDataFolderPrivate(string? dir = null)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            dir ??= Dir;
            const UnixFileMode own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(dir, own);                                    // a new folder is private from the start
            if (File.GetUnixFileMode(dir) != own) File.SetUnixFileMode(dir, own);   // a folder of before is closed now
        }
        catch (Exception) { }
    }

    /// <summary>
    /// The program was called SamClone until 15 Nov 2026. On the first start under the new name the old data folder
    /// (settings, library, queue) is copied, so nothing is lost; the old folder stays untouched as a backup.
    /// Skipped when <c>TIROLIADJ_DATA</c> points elsewhere (tests, screenshots).
    /// </summary>
    public static void TakeOverOldDataFolder()
    {
        if (Environment.GetEnvironmentVariable("TIROLIADJ_DATA") is { Length: > 0 }) return;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var old = System.IO.Path.Combine(appData, "SamClone");
        CopyOldDataFolder(old, Dir);
        ScrubOldDataFolder(old, Dir);
    }

    /// <summary>
    /// The old SamClone folder stays as a backup, but its settings held the stream password in readable text, in
    /// <c>settings.json</c> and <c>settings.json.bak</c>, for ever (audit 26 dec). Once the new data folder has its own
    /// settings (the copy worked, now or at an earlier start), the passwords are taken out of the old files; the rest of
    /// them stays. Never throws. Returns how many files were changed.
    /// </summary>
    internal static int ScrubOldDataFolder(string oldDir, string newDir)
    {
        try
        {
            if (!Directory.Exists(oldDir) || !File.Exists(System.IO.Path.Combine(newDir, "settings.json"))) return 0;
            var files = new[] { "settings.json", "settings.json.bak" }.Select(f => System.IO.Path.Combine(oldDir, f))
                        .Concat(Directory.EnumerateFiles(oldDir, "settings.unreadable-*.json"));
            return files.Count(ScrubPasswords);
        }
        catch (Exception) { return 0; }
    }

    /// <summary>Copies of a damaged settings file older than this are removed (<see cref="TidyUnreadableCopies"/>).</summary>
    internal static readonly TimeSpan KeepUnreadableCopies = TimeSpan.FromDays(30);

    private static readonly HashSet<string> TidiedThisSession = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The copies of a damaged settings file (<c>settings.unreadable-….json</c>) were never cleaned up, and one of a file
    /// of before 25 nov holds the stream password in readable text (audit 26 dec). Copies older than
    /// <see cref="KeepUnreadableCopies"/> are removed; the others lose their passwords and are kept to be looked at.
    /// Once per folder per run; never throws.
    /// </summary>
    internal static void TidyUnreadableCopies(string dir, DateTime? now = null)
    {
        lock (TidiedThisSession) if (!TidiedThisSession.Add(System.IO.Path.GetFullPath(dir)) && now == null) return;
        try
        {
            if (!Directory.Exists(dir)) return;
            var before = (now ?? DateTime.Now) - KeepUnreadableCopies;
            foreach (var copy in Directory.EnumerateFiles(dir, "*.unreadable-*.json").ToList())
            {
                try
                {
                    if (MadeAt(copy) < before) File.Delete(copy);
                    else ScrubPasswords(copy);
                }
                catch (Exception) { /* in use: next start */ }
            }
        }
        catch (Exception) { }
    }

    /// <summary>
    /// When a copy of a damaged file was made: the date and time in its name (<c>settings.unreadable-20261115-093012.json</c>).
    /// Not the file's own date: a copy keeps the date of the damaged file, which can be months older.
    /// </summary>
    private static DateTime MadeAt(string copy)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(copy);
        var stamp = name[(name.LastIndexOf(".unreadable-", StringComparison.Ordinal) + ".unreadable-".Length)..];
        return DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture,
                                      System.Globalization.DateTimeStyles.None, out var made) ? made : File.GetCreationTime(copy);
    }

    /// <summary>A stream password in a settings file, in JSON as TiroliaDJ and SamClone wrote it: <c>"Password": "…"</c>.</summary>
    private static readonly System.Text.RegularExpressions.Regex PasswordField =
        new("\"Password\"\\s*:\\s*\"(?:[^\"\\\\]|\\\\.)*\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Empties every <c>"Password"</c> in a settings file, also in a damaged one (a text replacement, not a JSON read), and
    /// writes it back through a temporary file. True when something was taken out. Never throws.
    /// </summary>
    internal static bool ScrubPasswords(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxFileBytes) return false;
            var text = File.ReadAllText(path);
            var scrubbed = PasswordField.Replace(text, "\"Password\": \"\"");
            if (scrubbed == text) return false;
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(new UTF8Encoding(false).GetBytes(scrubbed));
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Copies <paramref name="oldDir"/> to <paramref name="newDir"/> if the new folder does not exist yet or is empty.
    /// The copy goes to a temporary folder first and is renamed at the end, so a failed copy never leaves a half-filled
    /// data folder behind (the next start simply tries again). Returns true when something was copied.
    /// </summary>
    internal static bool CopyOldDataFolder(string oldDir, string newDir)
    {
        try
        {
            if (!Directory.Exists(oldDir) || !Directory.EnumerateFileSystemEntries(oldDir).Any()) return false;
            if (Directory.Exists(newDir) && Directory.EnumerateFileSystemEntries(newDir).Any()) return false;

            var tmp = newDir.TrimEnd('\\', '/') + ".copying";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
            CopyTree(oldDir, tmp);
            if (Directory.Exists(newDir)) Directory.Delete(newDir);           // exists but empty
            Directory.Move(tmp, newDir);
            return true;
        }
        catch (Exception) { return false; }                                   // the old folder is untouched; next start retries
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, System.IO.Path.Combine(to, System.IO.Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, System.IO.Path.Combine(to, System.IO.Path.GetFileName(d)));
    }

    /// <summary>How the settings were read at start-up, so the app can tell the DJ when something was wrong.</summary>
    [JsonIgnore] public SettingsLoadResult LoadResult { get; private set; } = SettingsLoadResult.Ok;

    /// <summary>Where an unreadable settings file was kept (only set when the file could not be read).</summary>
    [JsonIgnore] public string? UnreadableCopy { get; private set; }

    /// <summary>
    /// The file that was read held a stream password in readable text: a file of before 25 nov 2026, or a password
    /// typed into the file by hand. The next <see cref="Save"/> moves it out (see <see cref="MovePasswordsOutOfFile"/>).
    /// </summary>
    [JsonIgnore] public bool PasswordsWereInFile { get; private set; }

    /// <summary>
    /// Reads the settings. A damaged file (power cut while saving, full disk, editing by hand) is never silently replaced
    /// by defaults: the last good version (<c>settings.json.bak</c>) is used instead, the damaged file is kept next to it,
    /// and <see cref="LoadResult"/> tells the caller what happened.
    /// </summary>
    public static AppSettings Load(string? path = null)
    {
        var passwords = StreamPasswordStore.PathFor(path);
        path ??= FilePath;
        var backup = path + ".bak";
        TidyUnreadableCopies(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? ".");
        if (!File.Exists(path) && !File.Exists(backup)) return new AppSettings { LoadResult = SettingsLoadResult.NotFound };
        if (TryRead(path, out var settings)) return settings.WithKeptPasswords(passwords);

        var kept = File.Exists(path) ? KeepUnreadable(path) : null;
        if (TryRead(backup, out var previous))
        {
            previous.LoadResult = SettingsLoadResult.FromBackup;
            previous.UnreadableCopy = kept;
            return previous.WithKeptPasswords(passwords);
        }
        return new AppSettings { LoadResult = SettingsLoadResult.Unreadable, UnreadableCopy = kept };
    }

    /// <summary>
    /// Gives each station the password that is kept for it (<see cref="StreamPasswordStore"/>). A password that stands
    /// in the settings file itself wins: it is an older file, or the DJ typed it there by hand.
    /// </summary>
    private AppSettings WithKeptPasswords(string passwordFile)
    {
        if (!File.Exists(passwordFile)) return this;
        var kept = StreamPasswordStore.Load(passwordFile, out var state);
        StreamPasswordsUnreadable = state == PasswordFileState.Unreadable;
        foreach (var p in Stations)
            if (string.IsNullOrEmpty(p.Stream.Password) && kept.TryGetValue(p.Id, out var password)) p.Stream.Password = password;
        return this;
    }

    /// <summary>
    /// The file with the saved stream passwords is there but could not be read (locked, damaged, or of another Windows
    /// user or PC). It is left alone this session (<see cref="StreamPasswordStore"/>), so nothing in it is lost; the DJ
    /// is told that his saved passwords could not be read. Cleared when a save finds the file readable again.
    /// </summary>
    [JsonIgnore] public bool StreamPasswordsUnreadable { get; private set; }

    /// <summary>
    /// The last <see cref="Save"/> could not keep the passwords typed in this session, because the password file could
    /// not be read and was left alone. They work until the app closes.
    /// </summary>
    [JsonIgnore] public bool StreamPasswordsNotKept { get; private set; }

    /// <summary>
    /// The DJ chose to start afresh with the saved stream passwords (Settings > Zenders): the unreadable file is renamed,
    /// never deleted, and the next <see cref="Save"/> writes a new one. False when it could not be renamed (still locked).
    /// </summary>
    public bool StartPasswordsAfresh(string? path = null)
    {
        var file = StreamPasswordStore.PathFor(path);
        if (StreamPasswordStore.SetAside(file) == null && StreamPasswordStore.IsUnreadable(file)) return false;
        StreamPasswordsUnreadable = false;
        return true;
    }

    /// <summary>Settings are some tens of KB (the workspaces make most of it); far beyond that the file is taken for damaged.</summary>
    internal const long MaxFileBytes = 16L << 20;

    private static bool TryRead(string path, out AppSettings settings)
    {
        settings = null!;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return false;
                if (new FileInfo(path).Length > MaxFileBytes) return false;      // not a settings file: never read into memory
                var read = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
                if (read == null) return false;
                settings = read.MigrateLegacy();
                settings._plainInFile = settings._stations.Where(p => !string.IsNullOrEmpty(p.Stream.Password))
                                                          .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Stream.Password);
                settings.PasswordsWereInFile = settings._plainInFile.Count > 0;
                return true;
            }
            // briefly locked (virus scanner, backup or sync software): try again before calling the file damaged
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 3) { Thread.Sleep(150); }
            catch (Exception) { return false; }    // half-written, empty or hand-edited file
        }
    }

    private static readonly Dictionary<string, string> KeptThisSession = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copies a damaged settings file aside (e.g. <c>settings.unreadable-20261115-093012.json</c>) so it can still be
    /// looked at. Only once per run: the settings are read more than once at start-up.
    /// </summary>
    private static string? KeepUnreadable(string path)
    {
        lock (KeptThisSession) if (KeptThisSession.TryGetValue(path, out var earlier) && File.Exists(earlier)) return earlier;
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path) ?? ".";
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            var copy = System.IO.Path.Combine(dir, $"{name}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(path, copy, overwrite: true);
            ScrubPasswords(copy);                                  // a copy to look at, not a second place for a password
            lock (KeptThisSession) KeptThisSession[path] = copy;
            return copy;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Moves the old single LibraryFolder into the folder list and repairs missing parts of a hand-edited file.</summary>
    public AppSettings MigrateLegacy()
    {
        LibraryFolders ??= new();
        Mic ??= new();
        // settings of before the stations (24 nov) become the first station; a hand-edited file is repaired
        _stations.RemoveAll(p => p == null);
        _ = Stations;                        // makes the first station when there is none
        var ids = new HashSet<string>();
        foreach (var p in _stations)
        {
            p.Repair();                      // also a station from before the listener count or the website link
            if (!ids.Add(p.Id)) { p.Id = StationProfile.NewId(); ids.Add(p.Id); }
        }
        if (!_stations.Any(p => p.Id == ActiveStation)) ActiveStation = _stations[0].Id;
        _oldStream = null; _oldListeners = null; _oldWebsite = null;
        Eq ??= new();
        Jingles ??= new();                   // settings from before the jingle board, or "Jingles": null by hand
        Jingles.Repair();
        if (!string.IsNullOrWhiteSpace(LibraryFolder))
        {
            if (!LibraryFolders.Any(f => string.Equals(f, LibraryFolder, StringComparison.OrdinalIgnoreCase)))
                LibraryFolders.Add(LibraryFolder);
            LibraryFolder = "";
        }
        return this;
    }

    /// <summary>
    /// Saves without ever leaving a half-written file: the settings go to <c>settings.json.tmp</c> first (flushed to the
    /// disk), the previous file is kept as <c>settings.json.bak</c> if it was readable, and the new file replaces the old
    /// one in a single rename. Throws on failure (full disk, no rights); see <see cref="TrySave"/>.
    /// <para>The passwords of the stream servers are not in the file (review 25 nov, 3.1): they go to
    /// <see cref="StreamPasswordStore"/>, first, so when they cannot be kept nothing on the disk has changed. A backup
    /// that still holds a readable password is replaced by the new file.</para>
    /// </summary>
    public void Save(string? path = null)
    {
        var passwordFile = StreamPasswordStore.PathFor(path);
        path ??= FilePath;
        var backup = path + ".bak";
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var passwords = Stations.Where(p => !string.IsNullOrEmpty(p.Stream?.Password))
                                .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Stream.Password);
        // a password file that could not be read is never thrown away (audit 26 dec): the store leaves it alone, or
        // reads it again and keeps what it holds for the stations that have no password here
        var kept = StreamPasswordStore.Save(passwordFile, passwords, Stations.Select(p => p.Id).ToList(), out var recovered);
        foreach (var p in Stations)
            if (string.IsNullOrEmpty(p.Stream.Password) && recovered.TryGetValue(p.Id, out var password)) p.Stream.Password = password;
        StreamPasswordsUnreadable = kept == PasswordSaveResult.LeftAlone;
        StreamPasswordsNotKept = kept == PasswordSaveResult.LeftAlone && passwords.Count > 0;
        // A password that stood in readable text in this file (a file of before 25 nov) can only move out when the
        // password file takes it. When that file is left alone, such a password stays where it was: moving it out
        // would lose it at the next start. A password typed in this session never goes into this file.
        var stillPlain = kept == PasswordSaveResult.LeftAlone
            ? _plainInFile.Where(p => Stations.Any(s => s.Id == p.Key && s.Stream.Password == p.Value)).ToDictionary(p => p.Key, p => p.Value)
            : new Dictionary<string, string>();
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(Encoding.UTF8.GetBytes(WithoutPasswords(stillPlain).ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
            fs.Flush(flushToDisk: true);
        }
        // only a good file may become the backup: a damaged one must never push out the last good version
        bool good = TryRead(path, out var before);
        bool plain = good && before.PasswordsWereInFile;      // the file that is replaced holds a password in readable text
        if (good && !plain) File.Copy(path, backup, overwrite: true);
        File.Move(tmp, path, overwrite: true);
        // such a password must not live on in the backup: the file just written is then the backup too
        if (plain || (TryRead(backup, out var old) && old.PasswordsWereInFile)) File.Copy(path, backup, overwrite: true);
        PasswordsWereInFile = stillPlain.Count > 0;
        _plainInFile = stillPlain;
    }

    /// <summary>The stream passwords that stood in readable text in the file that was read, by station id.</summary>
    private Dictionary<string, string> _plainInFile = new();

    /// <summary>
    /// What goes into the file: everything except the passwords of the stream servers, apart from those in
    /// <paramref name="keep"/> (passwords already in the file in readable text that cannot be moved out yet).
    /// </summary>
    private JsonObject WithoutPasswords(IReadOnlyDictionary<string, string> keep)
    {
        var all = JsonSerializer.SerializeToNode(this)!.AsObject();
        if (all["Stream"] is JsonObject inUse && !keep.ContainsKey(ActiveStationId)) inUse.Remove(nameof(StreamSettings.Password));
        if (all[nameof(Stations)] is JsonArray stations)
            foreach (var station in stations)
                if (station?[nameof(StationProfile.Stream)] is JsonObject stream && !keep.ContainsKey(station[nameof(StationProfile.Id)]?.GetValue<string>() ?? ""))
                    stream.Remove(nameof(StreamSettings.Password));
        return all;
    }

    private string ActiveStationId => Station.Id;

    /// <summary>
    /// At the first start after 25 nov 2026: a settings file that still holds a stream password in readable text is
    /// written again without it, and the password is kept in <see cref="StreamPasswordStore"/>. Not for settings that
    /// came from the backup or from nothing: the DJ is told about those first. True when something was moved.
    /// </summary>
    public bool MovePasswordsOutOfFile(out string? error, string? path = null)
    {
        error = null;
        if (!PasswordsWereInFile || LoadResult != SettingsLoadResult.Ok) return false;
        if (StreamPasswordsUnreadable) return false;      // the password file cannot take them now: they stay where they are
        return TrySave(out error, path);
    }

    /// <summary>Like <see cref="Save"/>, but reports a failure instead of throwing, so a full disk never closes the app.</summary>
    public bool TrySave(out string? error, string? path = null)
    {
        try { Save(path); error = null; return true; }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>An independent copy (the settings dialog edits the live object, so callers compare against this).</summary>
    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this))!.MigrateLegacy();
}

public enum SettingsLoadResult
{
    /// <summary>The settings file was read normally.</summary>
    Ok,
    /// <summary>No settings yet (first start): defaults are used.</summary>
    NotFound,
    /// <summary>The settings file was damaged; the previous good version was used.</summary>
    FromBackup,
    /// <summary>Neither the file nor its backup could be read: defaults are used.</summary>
    Unreadable,
}

/// <summary>The main window's place and size when it was last closed (the normal size, also when it was maximised).</summary>
public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 820;
    public bool Maximized { get; set; }
}
