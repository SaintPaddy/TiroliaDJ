namespace TiroliaDJ.Core.Library;

/// <summary>
/// Which audio files the app lists and which of them it can actually play on this computer. The readers that come with
/// the app (MP3, Ogg, WAV) work everywhere; FLAC, M4A, AAC and WMA go through Media Foundation, which only Windows has.
/// A library on Linux that listed them anyway gave Auto DJ songs it could not open (review of 26 dec).
/// </summary>
public static class AudioFormats
{
    /// <summary>Every format the library knows (what a Windows PC can play).</summary>
    public static readonly string[] All = { ".mp3", ".ogg", ".wav", ".flac", ".m4a", ".aac", ".wma" };

    /// <summary>The formats that need Media Foundation, so only play on Windows.</summary>
    public static readonly string[] MediaFoundationOnly = { ".flac", ".m4a", ".aac", ".wma" };

    /// <summary>True when this computer has Media Foundation (Windows). Tests ask for the Linux answer on Windows too.</summary>
    public static bool HasMediaFoundation => OperatingSystem.IsWindows();

    /// <summary>The extensions (lower case, with the dot) that can be played here.</summary>
    public static IReadOnlyList<string> Decodable(bool mediaFoundation = true) =>
        mediaFoundation ? All : All.Where(e => !MediaFoundationOnly.Contains(e)).ToArray();

    /// <summary>The extensions that are listed but cannot be played (empty on Windows).</summary>
    public static IReadOnlyList<string> Undecodable(bool mediaFoundation) =>
        mediaFoundation ? Array.Empty<string>() : MediaFoundationOnly;

    /// <summary>True when the file name ends in a format the library knows at all.</summary>
    public static bool IsKnown(string? path) => Array.IndexOf(All, Ext(path)) >= 0;

    /// <summary>True when the file can be played on this computer.</summary>
    public static bool IsDecodable(string? path) => IsDecodable(path, HasMediaFoundation);

    /// <summary>True when the file can be played where Media Foundation is (<paramref name="mediaFoundation"/>) or is not.</summary>
    public static bool IsDecodable(string? path, bool mediaFoundation)
    {
        var ext = Ext(path);
        if (Array.IndexOf(All, ext) < 0) return false;
        return mediaFoundation || Array.IndexOf(MediaFoundationOnly, ext) < 0;
    }

    /// <summary>
    /// True for a format that is listed but cannot be played here (a FLAC file on Linux). A file with an unknown ending
    /// is not "known undecodable": the library only ever holds files its scan recognised.
    /// </summary>
    public static bool IsListedButUndecodable(string? path, bool mediaFoundation)
        => !mediaFoundation && Array.IndexOf(MediaFoundationOnly, Ext(path)) >= 0;

    private static string Ext(string? path) => string.IsNullOrEmpty(path) ? "" : System.IO.Path.GetExtension(path).ToLowerInvariant();
}
