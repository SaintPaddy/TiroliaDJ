namespace TiroliaDJ.Core;

/// <summary>
/// The steps of closing the app (save the queue, the settings, stop the stream, close the sound devices, close the
/// library). Every step has its own try/catch: one that fails is logged and the next one still runs, so a full disk
/// that stops the queue from being saved can never keep the library from being closed properly. The slow steps run on
/// a background thread, so the window is gone at once; <see cref="WaitForBackground"/> lets the program wait for them
/// before it ends.
/// </summary>
public static class ClosingSteps
{
    private static readonly object Gate = new();
    private static readonly List<Task> Running = new();

    /// <summary>Runs the steps one after the other, in the order given. Returns the names of the steps that failed.</summary>
    public static IReadOnlyList<string> Run(IEnumerable<(string Name, Action Step)> steps)
    {
        var failed = new List<string>();
        foreach (var (name, step) in steps)
        {
            try { step(); }
            catch (Exception ex)
            {
                failed.Add(name);
                Log.Error($"Closing: the step '{name}' failed; the next steps still run", ex);
            }
        }
        return failed;
    }

    /// <summary>As <see cref="Run"/>, on a thread of its own; the task never fails.</summary>
    public static Task RunInBackground(IEnumerable<(string Name, Action Step)> steps)
    {
        var list = steps.ToList();
        var task = Task.Factory.StartNew(() => { Run(list); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        lock (Gate) { Running.RemoveAll(t => t.IsCompleted); Running.Add(task); }
        return task;
    }

    /// <summary>Waits (at most <paramref name="timeout"/>) for everything started with <see cref="RunInBackground"/>; false when time ran out.</summary>
    public static bool WaitForBackground(TimeSpan timeout)
    {
        Task[] all;
        lock (Gate) all = Running.ToArray();
        try { return Task.WaitAll(all, timeout); }
        catch (Exception) { return true; }                    // a step cannot fail the task, but whatever happens: do not hold up the exit
    }
}
