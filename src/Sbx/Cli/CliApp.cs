using System.CommandLine;

namespace Sbx;

/// <summary>The command line (phase placeholder; commands follow with the engine).</summary>
internal static class CliApp
{
    public static int Run(string[] args)
    {
        var root = new RootCommand("sbx - Windows agent sandbox");
        return root.Parse(args).Invoke();
    }
}
