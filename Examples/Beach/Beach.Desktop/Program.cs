using MainframeEngine;

// A beach whose water is simulated on the GPU (docs/proposals/beach-simulation-demo.md).
return GameHost.Run(args, Beach.Game.Setup, typeof(Beach.Game).Assembly);
