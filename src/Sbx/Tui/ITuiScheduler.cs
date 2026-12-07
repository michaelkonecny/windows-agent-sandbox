namespace Sbx;

/// <summary>Timers and background work for the TUI — the app's main loop in production, driven by hand in tests.</summary>
internal interface ITuiScheduler
{
    /// <summary>Runs <paramref name="action"/> on the UI thread once <paramref name="delay"/> has passed.</summary>
    void After(TimeSpan delay, Action action);

    /// <summary>Runs <paramref name="work"/> off the UI thread; then <paramref name="done"/> or <paramref name="failed"/> on it.</summary>
    void Background<T>(Func<T> work, Action<T> done, Action<Exception> failed);
}
