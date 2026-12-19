namespace MainframeEngine.Benchmarks;

/// <summary>
/// The benchmark needs a process of its own (its setup changes process-wide state before first use, such as an
/// <c>AppContext</c> switch read into a <c>static readonly</c>). <c>--allocations-only</c> runs benchmarks in the host's
/// process; it runs these in a child process.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class OwnProcessAttribute : Attribute;
