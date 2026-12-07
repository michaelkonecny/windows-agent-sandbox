namespace Sbx.Tests;

/// <summary>Timers on a virtual clock advanced by the test; background work runs at once.</summary>
internal sealed class FakeScheduler : ITuiScheduler
{
    readonly List<(TimeSpan Due, int Order, Action Action)> timers = [];
    int order;

    public TimeSpan Now { get; private set; }

    public void After(TimeSpan delay, Action action) => timers.Add((Now + delay, order++, action));

    public void Background<T>(Func<T> work, Action<T> done, Action<Exception> failed)
    {
        T result;
        try { result = work(); }
        catch (Exception e) { failed(e); return; }
        done(result);
    }

    /// <summary>Moves the clock, running every timer that falls due (including ones set meanwhile), in order.</summary>
    public void Advance(TimeSpan by)
    {
        var until = Now + by;
        while (timers.Where(t => t.Due <= until).OrderBy(t => t.Due).ThenBy(t => t.Order).FirstOrDefault() is { Action: not null } next)
        {
            timers.Remove(next);
            Now = next.Due;
            next.Action();
        }
        Now = until;
    }
}
