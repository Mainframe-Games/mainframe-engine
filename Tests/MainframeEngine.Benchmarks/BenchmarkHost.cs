using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Perfolizer.Horology;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Runs BenchmarkDotNet, then optionally writes or checks <c>baseline.json</c>. A benchmark regresses
/// when its mean is more than <see cref="RegressionThreshold"/> slower than the baseline, or when it
/// allocates more per operation. Baselines are machine-specific: compare on the machine that wrote them.
/// <c>--allocations-only</c> checks only that allocation-free benchmarks (0 B in the baseline) still allocate nothing,
/// which holds on any machine and runtime, on a short run in this process (1 launch, 3 warm-ups, 3 iterations of 100 ms):
/// CI runs it.
/// </summary>
/// <remarks>
/// A run that produces no results (a filter that matches nothing, a benchmark that failed to build or run) fails the
/// comparison and never writes a baseline. Benchmarks build from this project's own <c>.csproj</c> (recorded at build
/// time), not from a search of the repository: BenchmarkDotNet's search also finds the copies in git worktrees
/// (<c>.claude/worktrees/</c>) and then refuses to build anything.
/// </remarks>
public static class BenchmarkHost
{
    public const double RegressionThreshold = 0.10;

    /// <summary>Benchmarks that set a library beside another: not the engine's allocations, so <c>--allocations-only</c> skips them.</summary>
    public const string ComparisonCategory = "Comparison";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, NewLine = "\n" }; // baseline.json is committed

    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var bdnArgs = new List<string>();
        string? writePath = null, comparePath = null;
        var allocationsOnly = false;
        var ownProcessChild = false;
        int shard = 1, shards = 1;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--baseline-write" when i + 1 < args.Length:
                    writePath = args[++i];
                    break;
                case "--baseline-compare" when i + 1 < args.Length:
                    comparePath = args[++i];
                    break;
                case "--allocations-only":
                    allocationsOnly = true;
                    break;
                case "--shard" when i + 1 < args.Length:
                    (shard, shards) = ParseShard(args[++i]);
                    break;
                case OwnProcessChildArg:
                    ownProcessChild = true;
                    break;
                default:
                    bdnArgs.Add(args[i]);
                    break;
            }
        }

        var types = ShardTypes(shard, shards);
        var config = CreateConfig(allocationsOnly);
        // Allocations-only runs in this process; an [OwnProcess] benchmark runs in a child process of its own.
        if (allocationsOnly)
            config = config.AddFilter(new SimpleFilter(b => IsOwnProcess(b) == ownProcessChild && !b.Descriptor.HasCategory(ComparisonCategory)));
        var summaries = BenchmarkSwitcher.FromTypes(types).Run([.. bdnArgs], config).ToArray();
        var current = Collect(summaries, out var failed);
        if (ownProcessChild && current.Benchmarks.Count == 0 && failed.Count == 0)
            return 0; // the filter matched none of them
        if (allocationsOnly && !ownProcessChild && types.Any(t => t.GetMethods().Any(m => m.IsDefined(typeof(OwnProcessAttribute)))))
            current = current with { Benchmarks = [.. current.Benchmarks, .. RunOwnProcessChild(bdnArgs, shard, shards, failed)] };

        if (current.Benchmarks.Count == 0 || failed.Count > 0)
        {
            Console.WriteLine(current.Benchmarks.Count == 0
                ? "No benchmark produced a result (does the filter match any? did the build fail?)."
                : $"{failed.Count} benchmark(s) produced no result: {string.Join(", ", failed)}.");
            if (writePath is not null)
                Console.WriteLine($"Baseline not written: {writePath}");
            return 1;
        }

        if (writePath is not null)
        {
            File.WriteAllText(writePath, JsonSerializer.Serialize(current, JsonOptions));
            Console.WriteLine($"Baseline written: {writePath} ({current.Benchmarks.Count} benchmarks)");
        }

        if (comparePath is null)
            return 0;

        var baseline = JsonSerializer.Deserialize<Baseline>(File.ReadAllText(comparePath), JsonOptions)
                       ?? throw new InvalidDataException($"Empty baseline: {comparePath}");
        if (allocationsOnly)
            current = MeasureAgain(baseline, current, types);
        return Compare(baseline, current, allocationsOnly) ? 0 : 1;
    }

    // BenchmarkDotNet counts the allocations of the whole process, and the runtime hands them out to a thread in blocks of 8 KB: one block for something else while a slow machine
    // manages 300 operations reads as 29 B each. What a benchmark allocates itself it allocates every time, so the smallest of three runs counts, as in AllocationGate.SmallestWindow.
    // The runs after the first last a second, and a slow benchmark's as long as a thousand operations take: a block that something else takes in every one of them is then less than
    // the 24 B of the smallest object each time (IsOfOthers).
    private static Baseline MeasureAgain(Baseline baseline, Baseline current, Type[] types)
    {
        var free = baseline.Benchmarks.Where(b => b.AllocatedBytes == 0).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var suspects = current.Benchmarks.Where(b => b.AllocatedBytes > 0 && free.Contains(b.Name)).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            if (suspects.Count == 0)
                break;
            Console.WriteLine($"Measuring again: {string.Join(", ", suspects)}");
            var again = new Dictionary<string, BaselineEntry>(StringComparer.Ordinal);
            foreach (var suspect in current.Benchmarks.Where(b => suspects.Contains(b.Name)))
            {
                var thousandOperationsMs = (int)Math.Clamp(suspect.MeanNs * 1000 / 1_000_000, 1000, 30_000);
                var config = CreateConfig(shortRun: true, thousandOperationsMs, iterations: 1).AddFilter(new SimpleFilter(b => !IsOwnProcess(b) && NameOf(b) == suspect.Name));
                foreach (var entry in Collect(BenchmarkSwitcher.FromTypes(types).Run(["--filter", "*"], config), out _, longRun: true).Benchmarks)
                    again[entry.Name] = entry;
            }

            current = current with { Benchmarks = [.. current.Benchmarks.Select(b => again.TryGetValue(b.Name, out var now) && now.AllocatedBytes < b.AllocatedBytes ? now : b)] };
        }

        return current;
    }

    // Type.Method[params], without the job name so short and default runs compare.
    private static string NameOf(BenchmarkCase benchmark)
    {
        var name = $"{benchmark.Descriptor.Type.Name}.{benchmark.Descriptor.WorkloadMethod.Name}";
        return benchmark.HasParameters ? $"{name}({benchmark.Parameters.DisplayInfo})" : name;
    }

    private const string OwnProcessChildArg = "--own-process-child";

    private static (int Shard, int Shards) ParseShard(string value)
    {
        var parts = value.Split('/');
        if (parts.Length == 2 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var k) &&
            int.TryParse(parts[1], CultureInfo.InvariantCulture, out var n) && n >= 1 && k >= 1 && k <= n)
            return (k, n);
        throw new ArgumentException($"--shard {value}: expected k/n with 1 <= k <= n.");
    }

    /// <summary>
    /// The benchmark classes of shard <paramref name="shard"/> of <paramref name="shards"/>: every class in exactly one
    /// shard, balanced on their benchmark methods (a short run takes about the same time for each), largest first.
    /// </summary>
    internal static Type[] ShardTypes(int shard, int shards)
    {
        var types = typeof(BenchmarkHost).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetMethods().Any(m => m.IsDefined(typeof(BenchmarkAttribute))))
            .Select(t => (Type: t, Weight: t.GetMethods().Count(m => m.IsDefined(typeof(BenchmarkAttribute)))))
            .OrderByDescending(t => t.Weight).ThenBy(t => t.Type.Name, StringComparer.Ordinal);
        var loads = new int[shards];
        var mine = new List<Type>();
        foreach (var (type, weight) in types)
        {
            var least = Array.IndexOf(loads, loads.Min());
            loads[least] += weight;
            if (least == shard - 1)
                mine.Add(type);
        }

        return [.. mine];
    }

    private static bool IsOwnProcess(BenchmarkCase benchmark) => benchmark.Descriptor.WorkloadMethod.IsDefined(typeof(OwnProcessAttribute));

    // shortcut: every [OwnProcess] benchmark of the shard shares one child process; fine while there is one, give each its
    // own when a second needs it.
    private static List<BaselineEntry> RunOwnProcessChild(List<string> bdnArgs, int shard, int shards, List<string> failed)
    {
        var results = Path.Combine(Path.GetTempPath(), $"mf-bench-own-process-{Environment.ProcessId}.json");
        File.Delete(results);
        var self = Environment.ProcessPath ?? "dotnet";
        var psi = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(BenchmarkHost).Assembly.Location);
        foreach (var arg in (string[])[.. bdnArgs, "--allocations-only", OwnProcessChildArg,
                     "--shard", $"{shard}/{shards}", "--baseline-write", results])
            psi.ArgumentList.Add(arg);
        using var child = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {self}.");
        child.WaitForExit();
        if (child.ExitCode != 0)
        {
            failed.Add($"[OwnProcess] benchmarks (child process exited with {child.ExitCode})");
            return [];
        }

        if (!File.Exists(results))
            return [];
        var entries = JsonSerializer.Deserialize<Baseline>(File.ReadAllText(results), JsonOptions)?.Benchmarks ?? [];
        File.Delete(results);
        return [.. entries];
    }

    // The default job, built by a toolchain that knows this project's file instead of searching for it. A short run when
    // only allocations count (BenchmarkDotNet's own --job short drops that toolchain).
    private static ManualConfig CreateConfig(bool shortRun, int iterationMs = 100, int iterations = 3)
    {
        // DisableParallelBuild: BenchmarkDotNet 0.15.8 decides on parallel builds from the runtime's version, which it has
        // no entry for on .NET 11 (NotImplementedException); every benchmark builds as one partition anyway.
        // WithBuildTimeout: the generated project rebuilds the engine without the shared compiler, 70–120 s on CI's Linux
        // runner, so the default 120 s failed runs at random.
        var config = ManualConfig.Create(DefaultConfig.Instance).WithOptions(ConfigOptions.DisableParallelBuild)
            .WithBuildTimeout(TimeSpan.FromMinutes(10));
        var job = shortRun
            ? Job.Default.WithLaunchCount(1).WithWarmupCount(iterations).WithIterationCount(iterations).WithIterationTime(TimeInterval.FromMilliseconds(iterationMs))
            : Job.Default;
        // Allocations-only runs in this process: whether a benchmark allocates does not need a process of its own, and the
        // generated project's rebuild of the engine took as long as the benchmarks on CI (~120 s, 2026-12).
        if (shortRun)
            return config.AddJob(job.WithToolchain(InProcessEmitToolchain.Instance).AsDefault());
        var project = typeof(BenchmarkHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BenchmarkProjectFile")?.Value;
        if (project is null || !File.Exists(project))
            return config.AddJob(job.AsDefault()); // moved binaries: fall back to BenchmarkDotNet's own search

        var tfm = $"net{Environment.Version.Major}.{Environment.Version.Minor}";
        var standard = CsProjCoreToolchain.From(new NetCoreAppSettings(tfm, runtimeFrameworkVersion: null!, name: tfm));
        var toolchain = new Toolchain($"{standard.Name} ({Path.GetFileName(project)})", new KnownProjectGenerator(project, tfm),
            standard.Builder, standard.Executor);
        return config.AddJob(job.WithToolchain(toolchain).AsDefault());
    }

    private sealed class KnownProjectGenerator(string projectFile, string tfm)
        // null: BenchmarkDotNet's own defaults (dotnet on PATH, default packages folder and runtime), as CsProjCoreToolchain passes.
        : CsProjGenerator(tfm, cliPath: null!, packagesPath: null!, runtimeFrameworkVersion: null!, isNetCore: true)
    {
        protected override FileInfo GetProjectFilePath(Type benchmarkTarget, ILogger logger) => new(projectFile);
    }

    // What the rest of the process took while a benchmark was measured again: up to a few allocation blocks (14 KB was seen), and less than the 24 B of the smallest object for each operation.
    private static bool IsOfOthers(long total, long operations) => total <= 32_768 && total < 24 * operations;

    private static Baseline Collect(IEnumerable<Summary> summaries, out List<string> failed, bool longRun = false)
    {
        var entries = new List<BaselineEntry>();
        failed = [];
        foreach (var summary in summaries)
            foreach (var report in summary.Reports)
            {
                var name = NameOf(report.BenchmarkCase);
                if (report.ResultStatistics is not { } stats)
                {
                    failed.Add(name);
                    continue;
                }

                var allocated = report.GcStats.GetBytesAllocatedPerOperation(report.BenchmarkCase) ?? 0;
                if (longRun && IsOfOthers(report.GcStats.GetTotalAllocatedBytes(excludeAllocationQuantumSideEffects: false) ?? 0, report.GcStats.TotalOperations))
                    allocated = 0;
                entries.Add(new BaselineEntry(name, Math.Round(stats.Mean, 3), allocated));
            }

        return new Baseline(
            Machine: $"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} cores",
            Runtime: RuntimeInformation.FrameworkDescription,
            Recorded: DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Benchmarks: [.. entries.OrderBy(e => e.Name, StringComparer.Ordinal)]);
    }

    private static bool Compare(Baseline baseline, Baseline current, bool allocationsOnly)
    {
        var ok = true;
        var expected = baseline.Benchmarks.ToDictionary(b => b.Name, StringComparer.Ordinal);
        Console.WriteLine($"Comparing against baseline from {baseline.Recorded} ({baseline.Machine}):");
        foreach (var now in current.Benchmarks)
        {
            if (!expected.TryGetValue(now.Name, out var then))
            {
                Console.WriteLine($"  NEW   {now.Name}: {now.MeanNs:0.###} ns, {now.AllocatedBytes} B");
                continue;
            }

            var change = then.MeanNs > 0 ? (now.MeanNs - then.MeanNs) / then.MeanNs : 0;
            var slower = !allocationsOnly && change > RegressionThreshold;
            // Allocations-only: byte counts of benchmarks that allocate by design drift with the runtime; 0 B must stay 0 B.
            var allocates = allocationsOnly ? then.AllocatedBytes == 0 && now.AllocatedBytes > 0 : now.AllocatedBytes > then.AllocatedBytes;
            ok &= !slower && !allocates;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {(slower || allocates ? "FAIL" : "ok  ")}  {now.Name}: {then.MeanNs:0.###} → {now.MeanNs:0.###} ns ({change:+0.0%;-0.0%}), {then.AllocatedBytes} → {now.AllocatedBytes} B"));
        }

        Console.WriteLine(ok ? "No regressions." : allocationsOnly
            ? "Regressions found (an allocation-free benchmark allocates)."
            : $"Regressions found (> {RegressionThreshold:P0} slower or more allocation).");
        return ok;
    }

    public sealed record Baseline(string Machine, string Runtime, string Recorded, IReadOnlyList<BaselineEntry> Benchmarks);

    public sealed record BaselineEntry(string Name, double MeanNs, long AllocatedBytes);
}
