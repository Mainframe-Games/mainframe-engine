// The helper's main thread. macOS delivers changes of its MIDI ports to a run loop, so there the main thread runs one and
// the protocol gets a thread of its own. Elsewhere everything runs on the main thread.
#pragma once

#include <functional>

namespace mfph {

// Runs `worker` with a main loop around it (macOS: NSApplication on this thread, `worker` on a new thread) and returns
// its result. Call from main().
int runWithMainLoop(const std::function<int()>& worker);

// Runs `fn` on the main thread and waits (inline when already there or when no main loop runs).
void runOnMainThread(const std::function<void()>& fn);

} // namespace mfph
