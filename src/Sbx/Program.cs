using System.CommandLine;

namespace Sbx;

public static class Program
{
    public static int Main(string[] args)
    {
        var root = new RootCommand("sbx — Windows agent sandbox");
        return root.Parse(args).Invoke();
    }
}
