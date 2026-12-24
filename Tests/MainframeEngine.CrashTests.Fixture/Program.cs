using System.Runtime.InteropServices;
using MainframeEngine;
using MainframeEngine.Ecs;

return GameHost.Run(args, CrashFixture.Crasher.Setup, typeof(CrashFixture.Crasher).Assembly);

namespace CrashFixture
{

    /// <summary>
    /// Crashes the game the way <c>++ crash=&lt;kind&gt;</c> says, on the third physics step (the session is running):
    /// <c>managed</c> (a throw in the system), <c>setup</c> (a throw in the setup),
    /// <c>thread</c>, <c>task</c> (an unobserved task; the game then plays on), <c>failfast</c>, <c>stackoverflow</c>,
    /// <c>native</c> (a segmentation fault / access violation), or <c>none</c>. The ends without a report crash after 1.5 s.
    /// For the run reports: <c>error</c> (logs one), <c>check</c> (a value, a passed and a failed check), <c>hang</c> and <c>quit</c> (code 42).
    /// </summary>
    public sealed partial class Crasher
    {
        private int _steps;
        private string _kind = "none";

        public static void Setup(GameSetup game)
        {
            var crasher = new Crasher();
            foreach (var arg in GameHost.UserArgs)
                if (arg.StartsWith("crash=", StringComparison.Ordinal))
                    crasher._kind = arg["crash=".Length..];
            Log.Info($"[Fixture] Crasher ready: crash={crasher._kind}");
            CrashReporter.SetContext("fixture", () => "crash=" + crasher._kind);
            if (crasher._kind == "setup")
                throw new ArgumentException("The fixture failed in its setup.");
            game.World.SetResource(crasher);
            AddSystems(game.Schedules);
        }

        [System(Schedule.FixedUpdate)]
        private static void Step(ResMut<Crasher> crasher, ResMut<GameExit> exit) => crasher.Value.Step(ref exit.Value);

        private void Step(ref GameExit exit)
        {
            if (++_steps == 2 && _kind == "task")
            {
                StartFaultingTask();
                return;
            }

            if (_kind == "task" && _steps > 2)
            {
                // The finalizer of the faulted task raises UnobservedTaskException.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                return;
            }

            // The ends without a report come later: the file log flushes once a second, and the next start reads its tail.
            if (_steps != (_kind is "failfast" or "stackoverflow" or "native" ? 90 : 3))
                return;
            Log.Info($"[Fixture] Crashing now: {_kind}");
            switch (_kind)
            {
                case "error":
                    Log.Error("[Fixture] Something is wrong.");
                    break;
                case "check":
                    RunReport.Value("score", 12.5);
                    RunReport.Check("holds", true);
                    RunReport.Check("does not hold", false);
                    break;
                case "hang":
                    Thread.Sleep(Timeout.Infinite);
                    break;
                case "quit":
                    exit.Quit(42);
                    break;
                case "managed":
                    throw new InvalidOperationException("The fixture failed in its system.");
                case "thread":
                    var thread = new Thread(static () => throw new FormatException("The fixture's worker thread failed.")) { IsBackground = true };
                    thread.Start();
                    thread.Join();
                    break;
                case "failfast":
                    Environment.FailFast("The fixture failed fast.");
                    break;
                case "stackoverflow":
                    Recurse(0);
                    break;
                case "native":
                    NativeFault();
                    break;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void StartFaultingTask() =>
            _ = Task.Run(static () => throw new TimeoutException("The fixture's task failed and nobody looked."));

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int Recurse(int depth)
        {
            Span<byte> pad = stackalloc byte[256];
            pad[0] = (byte)depth;
            return Recurse(depth + 1) + pad[0];
        }

        private static void NativeFault()
        {
            if (OperatingSystem.IsWindows())
                RaiseException(0xC0000005, 0, 0, 0);
            else
                _ = strlen(8); // a read of address 8 inside libc: a native segmentation fault, not a NullReferenceException
        }

        [DllImport("libc", EntryPoint = "strlen")]
        private static extern nint strlen(nint text);

        [DllImport("kernel32.dll")]
        private static extern void RaiseException(uint code, uint flags, uint count, nint arguments);
    }
}
