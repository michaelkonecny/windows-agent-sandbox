namespace Sbx.Tests;

/// <summary>TUI tests run one at a time — Terminal.Gui keeps some process-wide state.</summary>
[CollectionDefinition("tui", DisableParallelization = true)]
public sealed class TuiCollection;
