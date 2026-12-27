// Roslyn probe (tests.md, Harness): opens the solution given with MSBuildWorkspace, as Roslyn-based tools do.
// Prints ROSLYN[ok,<projects>,<documents>] or ROSLYN[err] <message>.
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis.MSBuild;

MSBuildLocator.RegisterDefaults();
using var workspace = MSBuildWorkspace.Create();
try
{
    var solution = await workspace.OpenSolutionAsync(args[0]);
    int documents = solution.Projects.Sum(p => p.Documents.Count());
    Console.WriteLine($"ROSLYN[ok,{solution.Projects.Count()},{documents}]");
    return 0;
}
catch (Exception e)
{
    Console.WriteLine($"ROSLYN[err] {e.GetType().Name}: {e.Message}");
    return 1;
}
