// macOS main thread: NSApplication (accessory: no Dock icon).
#include "mainthread.hpp"

#import <Cocoa/Cocoa.h>

#include <atomic>
#include <cstdlib>
#include <thread>

namespace {
std::atomic<bool> g_loopRunning{false};
}

namespace mfph {

int runWithMainLoop(const std::function<int()>& worker) {
	@autoreleasepool {
		[NSApplication sharedApplication];
		[NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
		g_loopRunning = true;
		std::thread([worker] {
			const int code = worker();
			dispatch_async(dispatch_get_main_queue(), ^{
				std::exit(code);
			});
		}).detach();
		[NSApp run];
	}
	return 0;
}

void runOnMainThread(const std::function<void()>& fn) {
	if (!g_loopRunning || [NSThread isMainThread]) {
		fn();
		return;
	}
	dispatch_sync(dispatch_get_main_queue(), ^{
		@autoreleasepool {
			fn();
		}
	});
}

} // namespace mfph
