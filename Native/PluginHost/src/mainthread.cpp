// Windows / Linux: no separate main loop, and no windows of plugins yet.
#include "mainthread.hpp"

namespace mfph {

int runWithMainLoop(const std::function<int()>& worker) { return worker(); }

void runOnMainThread(const std::function<void()>& fn) { fn(); }

void postToMainThread(std::function<void()> fn) { fn(); }

EditorWindow* openEditorWindow(Steinberg::IPlugView*, const std::string&, std::function<void(bool)>, std::string& error) {
	error = "the windows of plugins only open on macOS so far";
	return nullptr;
}

void closeEditorWindow(EditorWindow*) {}

} // namespace mfph
