namespace Sbx.Engine;

/// <summary>One console input event, reduced to what the VT relay needs.</summary>
internal sealed record ConsoleEvent(ConsoleEventKind Kind, bool KeyDown = false, char Char = '\0', int Repeat = 1)
{
    public static ConsoleEvent Key(char c, bool down = true, int repeat = 1) => new(ConsoleEventKind.Key, down, c, repeat);
    public static ConsoleEvent Resize() => new(ConsoleEventKind.Resize);
    public static ConsoleEvent Other() => new(ConsoleEventKind.Other);
}
