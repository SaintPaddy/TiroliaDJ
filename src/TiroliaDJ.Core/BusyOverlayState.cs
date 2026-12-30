namespace TiroliaDJ.Core;

/// <summary>What the cover over the main window says.</summary>
public enum BusyKind
{
    /// <summary>No cover: the DJ works with the window.</summary>
    None,
    /// <summary>"Loading...": the app is starting; the real window waits behind the cover until it is ready.</summary>
    Loading,
    /// <summary>"Closing...": the DJ closed the app; the closing steps run.</summary>
    Closing,
}

/// <summary>
/// Which cover the main window shows. It starts as <see cref="BusyKind.Loading"/>, goes away when the start-up says it
/// is ready or (the safety net) when <see cref="TimedOut"/> is called, and turns into <see cref="BusyKind.Closing"/>
/// when the DJ closes the app. Closing is final: a start-up that finishes later never takes the closing cover away, and
/// a second close is recognised so the closing steps never run twice. Used on the screen's thread only, no locking.
/// </summary>
public sealed class BusyOverlayState
{
    public BusyKind Showing { get; private set; } = BusyKind.Loading;

    /// <summary>Raised after <see cref="Showing"/> changed.</summary>
    public event Action? Changed;

    public bool IsClosing => Showing == BusyKind.Closing;

    /// <summary>The start-up is done: the cover goes. Returns false when there was nothing to remove (closing, or already gone).</summary>
    public bool Ready() => Leave();

    /// <summary>
    /// The safety timeout: the cover goes even though the start-up has not said it is ready, so a step that never ends can
    /// not leave the DJ behind it for good. Returns true when it removed the cover (the caller then logs the failure).
    /// </summary>
    public bool TimedOut() => Leave();

    /// <summary>
    /// The DJ closes the app. Returns true the first time (the caller shows the cover and starts the closing steps), false
    /// when closing already began (a second click on X).
    /// </summary>
    public bool BeginClosing()
    {
        if (Showing == BusyKind.Closing) return false;
        Showing = BusyKind.Closing;
        Changed?.Invoke();
        return true;
    }

    private bool Leave()
    {
        if (Showing != BusyKind.Loading) return false;
        Showing = BusyKind.None;
        Changed?.Invoke();
        return true;
    }
}
