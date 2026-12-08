namespace Sbx.Engine;

/// <summary>The user's own <c>PATH</c> (not the machine's): <c>HKCU\Environment\Path</c>; faked in tests.</summary>
public interface IUserPathStore
{
    string? Read();
    /// <summary>Stores the value and tells running programs the environment changed.</summary>
    void Write(string value);
}
