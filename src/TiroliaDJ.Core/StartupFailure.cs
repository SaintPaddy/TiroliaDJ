using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace TiroliaDJ.Core;

/// <summary>
/// When TiroliaDJ cannot start, the DJ must not just see the program vanish: a small message from the operating system
/// says that it failed, why, and where the log is. It uses no Avalonia (that may be what failed): a Windows message box,
/// on Linux zenity, kdialog or xmessage, whichever the PC has, and the error output as the last resort.
/// </summary>
public static class StartupFailure
{
    /// <summary>Tests replace the window by a recorder (title, text); nothing is shown on a PC then.</summary>
    internal static Action<string, string>? ShowOverride { get; set; }

    private static string Language(CultureInfo culture) => culture.TwoLetterISOLanguageName is "nl" or "de" ? culture.TwoLetterISOLanguageName : "en";

    /// <summary>The window title.</summary>
    public static string Title(bool running, CultureInfo? culture = null) => (Language(culture ?? CultureInfo.CurrentUICulture), running) switch
    {
        ("nl", false) => "TiroliaDJ kan niet starten",
        ("nl", true) => "TiroliaDJ is gestopt",
        ("de", false) => "TiroliaDJ kann nicht starten",
        ("de", true) => "TiroliaDJ wurde beendet",
        (_, false) => "TiroliaDJ cannot start",
        _ => "TiroliaDJ has stopped",
    };

    /// <summary>What went wrong and where to look: the reason, the log folder, and what to do next.</summary>
    public static string Describe(Exception error, string logFolder, bool running, CultureInfo? culture = null)
    {
        var reason = $"{error.GetType().Name}: {error.Message}".Replace("\r", " ").Replace("\n", " ");
        if (reason.Length > 300) reason = reason[..300] + "...";
        return Language(culture ?? CultureInfo.CurrentUICulture) switch
        {
            "nl" => (running ? "TiroliaDJ is onverwacht gestopt." : "TiroliaDJ kon niet starten.") +
                    $"\n\nWat er misging:\n{reason}\n\nDe details staan in het logboek, in deze map:\n{logFolder}\n\n" +
                    "Start het programma opnieuw. Lukt dat niet, stuur dan het nieuwste bestand uit die map naar degene die TiroliaDJ voor u heeft ingesteld.",
            "de" => (running ? "TiroliaDJ wurde unerwartet beendet." : "TiroliaDJ konnte nicht starten.") +
                    $"\n\nWas schiefging:\n{reason}\n\nDie Einzelheiten stehen im Protokoll, in diesem Ordner:\n{logFolder}\n\n" +
                    "Starten Sie das Programm erneut. Wenn das nicht hilft, schicken Sie die neueste Datei aus diesem Ordner an die Person, die TiroliaDJ eingerichtet hat.",
            _ => (running ? "TiroliaDJ stopped unexpectedly." : "TiroliaDJ could not start.") +
                 $"\n\nWhat went wrong:\n{reason}\n\nThe details are in the log, in this folder:\n{logFolder}\n\n" +
                 "Start the program again. If that does not help, send the newest file in that folder to the person who set up TiroliaDJ for you.",
        };
    }

    /// <summary>Shows the message and waits until the DJ has read it. Never throws.</summary>
    public static void Report(Exception error, bool running = false)
    {
        try
        {
            string folder;
            try { folder = Log.Folder; } catch (Exception) { folder = "(unknown)"; }
            var title = Title(running);
            var text = Describe(error, folder, running);
            if (ShowOverride != null) { ShowOverride(title, text); return; }
            Show(title, text);
        }
        catch (Exception) { /* the message is the last thing that can still go wrong; the log has the real error */ }
    }

    private static void Show(string title, string text)
    {
        if (OperatingSystem.IsWindows()) { MessageBoxW(IntPtr.Zero, text, title, MbOk | MbIconError | MbSetForeground); return; }
        if (OperatingSystem.IsLinux() && ShowOnLinux(title, text)) return;
        Console.Error.WriteLine(title + Environment.NewLine + text);       // no dialog tool: at least a terminal sees it
    }

    private static bool ShowOnLinux(string title, string text)
    {
        foreach (var (program, args) in new[]
        {
            ("zenity", new[] { "--error", "--no-markup", "--title", title, "--text", text }),
            ("kdialog", new[] { "--title", title, "--error", text }),
            ("xmessage", new[] { "-center", title + "\n\n" + text }),
        })
        {
            try
            {
                var start = new ProcessStartInfo(program) { UseShellExecute = false };
                foreach (var a in args) start.ArgumentList.Add(a);
                using var p = Process.Start(start);
                if (p == null) continue;
                p.WaitForExit();                                // until the DJ clicks OK
                return true;
            }
            catch (Exception) { /* not installed: the next one */ }
        }
        return false;
    }

    private const uint MbOk = 0, MbIconError = 0x10, MbSetForeground = 0x10000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
