using MainframeEngine;

// Runs project.mfproj with the engine's GameHost: the window, input map and settings come from the project file, the
// entities and systems from Game.Setup (MyGame). Flags: --max-frames <n>, --hidden, --headless, --fixed-fps <n>,
// --no-vsync, --screenshot <file.png>, --seed <n>.
return GameHost.Run(args, MyGame.Game.Setup, typeof(MyGame.Game).Assembly);
