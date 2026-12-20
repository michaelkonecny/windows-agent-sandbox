namespace Sbx.Engine;

/// <summary>The effective launch command (spec, Launch command technical design). Log <see cref="Source"/>, never <see cref="Text"/>: it may hold a secret.</summary>
public sealed record LaunchCommand(string Text, LaunchCommandSource Source);
