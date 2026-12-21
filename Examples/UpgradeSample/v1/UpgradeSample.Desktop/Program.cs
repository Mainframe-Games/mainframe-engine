using MainframeEngine;

// The upgrade sample: a small complete game on the 1.x node API (docs/upgrade/2.0/sameness.md).
// `--write-scenes <dir>` regenerates its scene files from SceneBuilder.
if (args is ["--write-scenes", var directory])
    return UpgradeSample.SceneBuilder.WriteAll(Path.GetFullPath(directory));
return GameHost.Run(args, typeof(UpgradeSample.Game).Assembly);
