namespace Sbx.SystemTests;

/// <summary>Every system test class joins this collection: one sbx data folder, so tests run one at a time.</summary>
[CollectionDefinition("system", DisableParallelization = true)]
public sealed class SystemCollection;
