namespace TiroliaDJ.Core;

public sealed partial class Loc
{
    /// <summary>
    /// The texts of the cover over the main window ("Loading...", "Closing..."). In a file of their own so this block never
    /// collides with other work on <c>Localization.cs</c>. <see cref="Lookup"/> and <see cref="Keys"/> include them.
    /// </summary>
    private static readonly Dictionary<string, (string en, string nl, string de)> OverlayTable = new()
    {
        ["OverlayLoading"] = ("Loading…", "Laden…", "Wird geladen…"),
        ["OverlayClosing"] = ("Closing…", "Afsluiten…", "Wird beendet…"),
        ["OverlayClosingSub"] = ("Saving your settings and closing the stream and the sound.",
                                 "Je instellingen worden bewaard en de stream en het geluid worden afgesloten.",
                                 "Deine Einstellungen werden gespeichert, Stream und Ton werden beendet."),
    };
}
