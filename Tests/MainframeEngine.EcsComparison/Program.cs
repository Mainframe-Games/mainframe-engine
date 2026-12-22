using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using MainframeEngine.EcsComparison;

// Runs every case on the three libraries in turn, round by round, so that heat and other load hit them alike, and
// prints the medians as a Markdown table. No BenchmarkDotNet: it runs one case after the other, minutes apart.
//   just bench-ecs [rounds]
var rounds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 60;
Func<ILibrary>[] libraries = [static () => new Mainframe(), static () => new Friflo_(), static () => new Arch_()];

if (!RuntimeFeature.IsDynamicCodeCompiled)
    Friflo_.RegisterForAot();

var order = Enumerable.Range(0, 100_000).ToArray();
new Random(359).Shuffle(order);

const int K100 = 100_000;
const int M1 = 1_000_000;
Case[] cases =
[
    new("Iterate 1 component, 100k", 20, x => x.Create1(K100), null, x => x.Iterate1(), null),
    new("Iterate 2 components, 100k", 20, x => x.Create2(K100), null, x => x.Iterate2(), null),
    new("Iterate 3 components, 100k", 20, x => x.Create3(K100), null, x => x.Iterate3(), null),
    new("Iterate 2 components, 100k in 4 archetypes", 20, x => x.CreateMixed(K100), null, x => x.Iterate2(), null),
    new("Iterate 2 components, 1M", 3, x => x.Create2(M1), null, x => x.Iterate2(), null),
    new("Read by handle, shuffled, 100k", 1, x => x.Create2(K100), null, x => Sink.Value += x.ReadShuffled(order), null),
    new("Create 100k with 1 component, new world", 1, null, null, x => x.Create1(K100), null, NewWorld: true),
    new("Create 100k with 3 components, new world", 1, null, null, x => x.Create3(K100), null, NewWorld: true),
    new("Create 100k with 3 components, warm world", 1, x => x.Create3(K100), x => x.DeleteAll(), x => x.Create3(K100), null),
    new("Delete 100k with 3 components", 1, null, x => x.Create3(K100), x => x.DeleteAll(), null),
    new("Add a component to 100k", 1, x => x.Create2(K100), null, x => x.AddThird(), x => x.RemoveThird()),
    new("Remove a component from 100k", 1, x => x.Create2(K100), x => x.AddThird(), x => x.RemoveThird(), null),
];

Console.WriteLine($"{Environment.ProcessorCount} cores, .NET {Environment.Version}, {(RuntimeFeature.IsDynamicCodeCompiled ? "JIT" : "NativeAOT")}, {rounds} rounds, medians in microseconds");
Console.WriteLine();
Console.WriteLine("| Case | Mainframe | Friflo | Arch | Mainframe / Friflo | Bytes per run (M, F, A) |");
Console.WriteLine("|---|---|---|---|---|---|");
foreach (var c in cases)
{
    var times = new double[libraries.Length][];
    var bytes = new long[libraries.Length];
    var worlds = new ILibrary[libraries.Length];
    for (var l = 0; l < libraries.Length; l++)
    {
        times[l] = new double[rounds];
        bytes[l] = long.MaxValue;
        worlds[l] = libraries[l]();
        c.Setup?.Invoke(worlds[l]);
    }

    const int Warmup = 40; // tiered compilation: past 30 calls, then time for the background compile
    for (var round = -Warmup; round < rounds; round++)
    {
        if (round == 0)
            Thread.Sleep(300);
        for (var turn = 0; turn < libraries.Length; turn++)
        {
            var l = (turn + round + Warmup) % libraries.Length;
            if (c.NewWorld)
            {
                worlds[l].Dispose();
                worlds[l] = libraries[l]();
            }

            c.Before?.Invoke(worlds[l]);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < c.Repeat; i++)
                c.Run(worlds[l]);
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMicroseconds / c.Repeat;
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            c.After?.Invoke(worlds[l]);
            if (round < 0)
                continue;
            times[l][round] = elapsed;
            bytes[l] = Math.Min(bytes[l], allocated / c.Repeat);
        }

        if (c.NewWorld)
            GC.Collect(); // the dropped worlds, outside the timed part
    }

    var medians = times.Select(static t => { Array.Sort(t); return t[t.Length / 2]; }).ToArray();
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"| {c.Name} | {medians[0]:0.0} | {medians[1]:0.0} | {medians[2]:0.0} | {medians[0] / medians[1]:0.00} | {string.Join(", ", bytes)} |"));
    foreach (var world in worlds)
        world.Dispose();
    GC.Collect();
}

/// <summary>Setup runs once per world, Before and After around every round, and only Run is timed.</summary>
internal sealed record Case(string Name, int Repeat, Action<ILibrary>? Setup, Action<ILibrary>? Before, Action<ILibrary> Run, Action<ILibrary>? After, bool NewWorld = false);

internal static class Sink
{
    public static int Value;
}
