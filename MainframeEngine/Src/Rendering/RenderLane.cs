using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace MainframeEngine;

/// <summary>
/// The thread that records, submits and presents a frame while the main thread already simulates the next one
/// (docs/rendering/pipelined-frame.md, ADR 0437). One frame at a time: <see cref="Start"/> hands it over, <see cref="Finish"/> waits
/// for it. Whatever the recording reads may only be changed after <see cref="Join"/>, which costs one read while no frame is
/// being recorded. A failed recording is rethrown by <see cref="Finish"/>, on the main thread. No allocation after the first frame.
/// </summary>
internal sealed class RenderLane : IDisposable
{
    public const string ThreadName = "Render";

    private static RenderLane? s_recording; // the lane with a frame in work: one, since a process has one engine that runs
    private static long s_allocated;
    [ThreadStatic] private static bool t_isLane;

    private readonly Action _record;
    private readonly Thread _thread;
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly AutoResetEvent _go = new(false);
    private readonly ManualResetEvent _done = new(true);
    private Exception? _fault;
    private volatile bool _stops;
    private long _joinTicks;

    // What Pace goes by, in stopwatch ticks.
    private const int Remembered = 8;
    private readonly long[] _recordings = new long[Remembered];
    private readonly long[] _leads = new long[Remembered]; // from a frame's start to its first join
    private int _recordingCount, _leadCount;
    private long _started, _frameBegan;
    private bool _leadTaken = true;
    private bool _isUpdated;
    private long _ended; // written by the lane

    /// <param name="record">Records one frame, on the lane's thread.</param>
    public RenderLane(Action record)
    {
        _record = record;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _done.Reset();
        Profiler.WarmGate();
        _thread.Start();
        _done.WaitOne(); // its start-up allocates: not in a frame that a gate counts
    }

    /// <summary>Whether the calling thread is a lane's.</summary>
    public static bool IsCurrent => t_isLane;

    /// <summary>Whether a frame is being recorded now.</summary>
    public static bool IsRecording => Volatile.Read(ref s_recording) is not null;

    /// <summary>What the lanes allocated so far, as of the end of the last frame recorded (for the allocation gates).</summary>
    public static long AllocatedBytes => Volatile.Read(ref s_allocated);

    /// <summary>Stopwatch ticks that the main thread waited in <see cref="Join"/> since <see cref="TakeJoinTicks"/> was last asked.</summary>
    public long TakeJoinTicks() => Interlocked.Exchange(ref _joinTicks, 0);

    /// <summary>
    /// Before a change to something that a recording reads: waits until the frame in work is recorded and submitted. On the main
    /// thread and in the jobs it scheduled; the recording's own threads, and threads of nobody's, go on.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Join()
    {
        if (Volatile.Read(ref s_recording) is { } lane)
            lane.WaitForFrame();
    }

    /// <summary>
    /// Main thread, before it takes the next frame's input: waits here for as long as it would later wait in <see cref="Join"/>. The input
    /// is then as fresh as without the lane, whichever of the two threads is the slower one. Goes by the last frames: the shortest
    /// recording and the longest way to the first join, so that it is rather too short than too long.
    /// </summary>
    public void Pace()
    {
        if (IsRecording && _recordingCount >= Remembered && _leadCount >= Remembered)
        {
            var ticks = PaceTicks(_recordings, _leads, Stopwatch.GetTimestamp() - _started, Stopwatch.Frequency);
            var milliseconds = (int)(ticks * 1000 / Stopwatch.Frequency);
            if (milliseconds > 0)
            {
                using (EngineMarkers.WaitRender.Auto())
                    _done.WaitOne(milliseconds);
            }
        }

        _frameBegan = Stopwatch.GetTimestamp();
        _leadTaken = false;
    }

    /// <summary>How long to wait when a recording has run for <paramref name="elapsed"/>; 0 or less for not at all.</summary>
    internal static long PaceTicks(ReadOnlySpan<long> recordings, ReadOnlySpan<long> leads, long elapsed, long frequency)
    {
        var recording = long.MaxValue;
        foreach (var ticks in recordings)
            recording = Math.Min(recording, ticks);
        var lead = 0L;
        foreach (var ticks in leads)
            lead = Math.Max(lead, ticks);
        return recording - elapsed - lead - frequency / 2000; // half a millisecond to spare
    }

    // The first join of a frame, or its end when the recording was done before.
    private void TakeLead()
    {
        if (_leadTaken)
            return;
        _leadTaken = true;
        _leads[_leadCount++ % Remembered] = Stopwatch.GetTimestamp() - _frameBegan;
    }

    /// <summary>The tree's own join, after the last of the systems that may run beside a recording.</summary>
    public static void JoinAfterUpdate()
    {
        if (Volatile.Read(ref s_recording) is not { } lane)
            return;
        lane._isUpdated = true;
        lane.WaitForFrame();
    }

    /// <summary>Frames whose update had to wait before its end (<see cref="Join"/>): something in it changes what is drawn.</summary>
    public long EarlyJoinCount { get; private set; }

    /// <summary>Main thread: records the frame that was prepared. The last one must be finished.</summary>
    public void Start()
    {
        _done.Reset();
        _started = Stopwatch.GetTimestamp();
        _isUpdated = false;
        Volatile.Write(ref s_recording, this);
        _go.Set();
    }

    /// <summary>Main thread: waits for the frame in work, and throws what it failed with.</summary>
    public void Finish()
    {
        WaitForFrame();
        TakeLead();
        _recordings[_recordingCount++ % Remembered] = Volatile.Read(ref _ended) - _started;
        if (_fault is not { } fault)
            return;
        _fault = null;
        ExceptionDispatchInfo.Throw(fault);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WaitForFrame()
    {
        if (t_isLane || Volatile.Read(ref s_recording) != this)
            return;
        var isOwner = Environment.CurrentManagedThreadId == _owner;
        if (!isOwner && !JobScheduler.IsInsideGameJob)
            return;
        if (!isOwner)
        {
            _done.WaitOne();
            return;
        }

        if (!_isUpdated)
        {
            _isUpdated = true;
            EarlyJoinCount++;
        }

        TakeLead();
        var start = Stopwatch.GetTimestamp();
        using (EngineMarkers.WaitRender.Auto())
            _done.WaitOne();
        var spin = new SpinWait();
        while (Volatile.Read(ref s_recording) == this) // an instruction or two
            spin.SpinOnce(-1);
        Interlocked.Add(ref _joinTicks, Stopwatch.GetTimestamp() - start);
    }

    private void Run()
    {
        t_isLane = true;
        Profiler.SetThreadName(ThreadName);
        _go.WaitOne(0); // a thread's first wait allocates
        Jobs.Shared.WarmCaller(); // so does its first wait for a job, which may come in any frame
        var before = GC.GetAllocatedBytesForCurrentThread();
        _done.Set();
        while (true)
        {
            _go.WaitOne();
            if (_stops)
                return;
            try
            {
                _record();
            }
            catch (Exception e)
            {
                _fault = e; // Finish throws it where the engine reports crashes
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread();
            Volatile.Write(ref s_allocated, s_allocated + allocated - before);
            before = allocated;
            Volatile.Write(ref _ended, Stopwatch.GetTimestamp());
            _done.Set();
            Volatile.Write(ref s_recording, null); // last: from here on Start may come, which must not meet this frame's signal
        }
    }

    /// <summary>Waits for the frame in work and ends the thread.</summary>
    public void Dispose()
    {
        if (_stops)
            return;
        WaitForFrame();
        _stops = true;
        _go.Set();
        _thread.Join();
        _go.Dispose();
        _done.Dispose();
    }
}
