namespace MainframeEngine.Ecs;

/// <summary>
/// Leaves a component, or one field of it, out of the hash of the game's state that recordings hold and replays compare
/// (docs/input/input-replay.md#state-hashes): for what differs between two runs of the same input and does not matter to the
/// game, such as a time from the clock or a number that a server gave.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Field)]
public sealed class NoStateHashAttribute : Attribute;
