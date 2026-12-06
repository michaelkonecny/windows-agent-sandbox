using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests.SessionRunnerTests;

/// <summary>Console input events → container bytes (cases ported from the Python suite).</summary>
public class ConsoleInputEncoderTests
{
    readonly ConsoleInputEncoder encoder = new();

    static (int, int)? NoSize() => throw new InvalidOperationException("terminal size should not be consulted");

    static ConsoleEvent Key(char c, bool down = true) => ConsoleEvent.Key(c, down);

    string Encode(params ConsoleEvent[] events) => Encoding.UTF8.GetString(encoder.Encode(events, NoSize));

    [Fact]
    public void NoEventsYieldNothing() => Assert.Equal("", Encode());

    [Fact]
    public void TypedCharactersAreForwarded() => Assert.Equal("ls\r", Encode(Key('l'), Key('s'), Key('\r')));

    [Fact]
    public void KeyUpEventsAreIgnored() => Assert.Equal("a", Encode(Key('a'), Key('a', down: false)));

    [Fact]
    public void ModifierOnlyKeysAreIgnored() => Assert.Equal("", Encode(Key('\0')));

    [Fact]
    public void CtrlCIsForwardedAsAByte() => Assert.Equal("\x03", Encode(Key('\x03')));

    [Fact]
    public void EscapeSequenceCharactersPassThroughInOrder() => Assert.Equal("\x1b[A", Encode(Key('\x1b'), Key('['), Key('A')));

    [Fact]
    public void NonAsciiIsUtf8Encoded() => Assert.Equal("é"u8.ToArray(), encoder.Encode([Key('é')], NoSize));

    [Fact]
    public void SurrogatePairsBecomeOneUtf8CharacterAlsoAcrossReads()
    {
        string emoji = "😀";
        var first = encoder.Encode([Key(emoji[0])], NoSize);
        var second = encoder.Encode([Key(emoji[1])], NoSize);
        Assert.Empty(first);
        Assert.Equal(Encoding.UTF8.GetBytes(emoji), second);
    }

    [Fact]
    public void RepeatCountRepeatsTheCharacter() => Assert.Equal("xxx", Encoding.UTF8.GetString(encoder.Encode([ConsoleEvent.Key('x', repeat: 3)], NoSize)));

    [Fact]
    public void ResizeEventEmitsAResizeRequest() =>
        Assert.Equal(ResizeRequest.Encode(40, 100), encoder.Encode([ConsoleEvent.Resize()], () => (40, 100)));

    [Fact]
    public void ResizeRequestIsEsc777RowsColsBel() => Assert.Equal("\x1b]777;40;100\x07", Encoding.ASCII.GetString(ResizeRequest.Encode(40, 100)));

    [Fact]
    public void ResizeIsInterleavedWithKeystrokesInOrder() =>
        Assert.Equal([.. "a"u8.ToArray(), .. ResizeRequest.Encode(24, 80), .. "b"u8.ToArray()],
            encoder.Encode([Key('a'), ConsoleEvent.Resize(), Key('b')], () => (24, 80)));

    [Fact]
    public void UnavailableTerminalSizeIsSkipped() =>
        Assert.Equal("ab", Encoding.UTF8.GetString(encoder.Encode([Key('a'), ConsoleEvent.Resize(), Key('b')], () => null)));

    [Fact]
    public void OtherEventsAreIgnored() => Assert.Equal("", Encode(ConsoleEvent.Other()));
}
