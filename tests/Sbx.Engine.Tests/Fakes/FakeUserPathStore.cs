using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>The user <c>PATH</c> in memory; counts writes.</summary>
internal sealed class FakeUserPathStore : IUserPathStore
{
    public string? Value { get; set; }
    public int Writes { get; private set; }

    public string? Read() => Value;

    public void Write(string value)
    {
        Value = value;
        Writes++;
    }
}
