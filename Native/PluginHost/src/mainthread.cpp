// Windows / Linux: no separate main loop.
#include "mainthread.hpp"

namespace mfph {

int runWithMainLoop(const std::function<int()>& worker) { return worker(); }

void runOnMainThread(const std::function<void()>& fn) { fn(); }

} // namespace mfph
