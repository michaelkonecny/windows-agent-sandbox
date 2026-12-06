using System.Text;

namespace Sbx.Engine;

/// <summary>In-band resize for ptybridge: <c>ESC ] 777 ; rows ; cols BEL</c>.</summary>
internal static class ResizeRequest
{
    public static byte[] Encode(int rows, int cols) => Encoding.ASCII.GetBytes($"\x1b]777;{rows};{cols}\x07");
}
