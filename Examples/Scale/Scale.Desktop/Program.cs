using MainframeEngine;

// A city of 454,400 pieces with 100,000 pedestrians, to time the engine with `mfe perf` (docs/tools/perf-runs.md#the-scale-scene).
return GameHost.Run(args, Scale.Game.Setup, typeof(Scale.Game).Assembly);
