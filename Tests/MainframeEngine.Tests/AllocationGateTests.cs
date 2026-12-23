using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests;

/// <summary>
/// <see cref="AllocationGate"/> itself: it ignores bytes that do not repeat and reports the ones that do, however few,
/// and every 0-byte gate in the unit tests goes through it.
/// </summary>
public sealed class AllocationGateTests
{
    private static object? _kept;

    [Fact]
    public void BytesThatDoNotRepeatAreNotReported()
    {
        var windows = 0;
        var allocated = AllocationGate.SmallestWindow(() =>
        {
            if (windows++ == 0)
                _kept = new byte[4096]; // what a first window can pick up: a late JIT, a lazily created object
        });

        Assert.Equal(0, allocated);
        Assert.InRange(windows, 2, AllocationGate.MaxWindows);
        Assert.NotNull(_kept);
    }

    [Fact]
    public void ASmallAllocationInEveryWindowIsReported()
    {
        var windows = 0;
        var allocated = AllocationGate.SmallestWindow(() =>
        {
            windows++;
            _kept = new object(); // 24 B: far below any threshold that would hide the noise
        });

        Assert.InRange(allocated, 1, 64);
        Assert.Equal(AllocationGate.MaxWindows, windows);
        Assert.NotNull(_kept);
    }

    [Fact]
    public void TheSmallestWindowIsReported()
    {
        var windows = 0;
        var allocated = AllocationGate.SmallestWindow(() => _kept = new byte[windows++ == 1 ? 16 : 4096]);
        Assert.InRange(allocated, 16, 128);
    }

    [Fact]
    public void BytesAllocatedElsewhereCountAndExcludedBytesDoNot()
    {
        long workers = 0;
        Assert.Equal(100, AllocationGate.SmallestWindow(() => workers += 100, elsewhere: () => workers));

        long library = 0;
        var allocated = AllocationGate.SmallestWindow(
            () =>
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                _kept = new byte[256];
                library += GC.GetAllocatedBytesForCurrentThread() - before;
            },
            excluded: () => library);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void EveryZeroByteGateMeasuresThroughTheGate()
    {
        // A test that reads the counter around a single window fails about once in a few hundred runs under a parallel
        // suite, which is every few CI runs once there are dozens of such tests.
        var tests = Path.Combine(TestPaths.RepositoryRoot(), "Tests", "MainframeEngine.Tests");
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(tests, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(tests, file).Replace('\\', '/');
            if (relative.StartsWith("AllocationGate", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i].TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith('*') || lines[i].Contains("alloc-direct:", StringComparison.Ordinal))
                    continue;
                if (lines[i].Contains("GC.GetAllocatedBytesForCurrentThread(", StringComparison.Ordinal) || lines[i].Contains("GC.GetTotalAllocatedBytes(", StringComparison.Ordinal))
                    hits.Add($"{relative}:{i + 1}: {code}");
            }
        }

        Assert.True(hits.Count == 0,
            "Measure a 0-byte gate with AllocationGate.SmallestWindow, or mark a measurement that cannot repeat with `// alloc-direct: <reason>`:\n" + string.Join("\n", hits));
    }
}
