namespace Sbx.Tests;

/// <summary>Records the hand-over: <c>release</c>, the session, <c>retake</c> — then reports the result at once.</summary>
internal sealed class FakeSessionHost : ISessionHost
{
    public List<string> Events { get; } = [];

    public void HandOver(Func<int> session, Action<int> done, Action<Exception> failed)
    {
        Events.Add("release");
        int code;
        try { code = session(); }
        catch (Exception e)
        {
            Events.Add("retake");
            failed(e);
            return;
        }
        Events.Add($"session exit {code}");
        Events.Add("retake");
        done(code);
    }
}
