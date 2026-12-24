using MainframeEngine;

// The upgrade sample on 2.0: the game of ../v1 as entities and systems (docs/upgrade/2.0/sameness.md).
return GameHost.Run(args, UpgradeSample.Game.Setup, typeof(UpgradeSample.Game).Assembly);
