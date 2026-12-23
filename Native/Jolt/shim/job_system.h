// Jolt's jobs on threads that somebody else owns: the engine's job workers call Work() for as long as a step lasts.
#pragma once

#include <Jolt/Jolt.h>

#include <Jolt/Core/FixedSizeFreeList.h>
#include <Jolt/Core/JobSystemWithBarrier.h>
#include <Jolt/Core/Semaphore.h>

#include <atomic>
#include <memory>

namespace mfjolt
{
class JobSystem final : public JPH::JobSystemWithBarrier
{
public:
	JPH_OVERRIDE_NEW_DELETE

	JobSystem();

	// Opens the queue for this many workers, before they are woken.
	void Begin(JPH::uint workers);

	// Runs jobs until End. Returns at once when no step is open.
	void Work();

	// The step is over: lets the workers go.
	void End();

	int GetMaxConcurrency() const override { return int(mWorkers) + 1; }
	JobHandle CreateJob(const char *name, JPH::ColorArg color, const JobFunction &function, JPH::uint32 dependencies) override;
	void CreateJobs(const char *name, JPH::ColorArg color, const JobFunction &function, JobHandle *jobs, JPH::uint32 count, JPH::uint32 dependencies) override;

protected:
	void QueueJob(Job *job) override;
	void QueueJobs(Job **jobs, JPH::uint count) override;
	void FreeJob(Job *job) override;

private:
	static constexpr JPH::uint cJobs = 2048;     // Jolt's cMaxPhysicsJobs
	static constexpr JPH::uint cQueue = 4096;    // a power of two; more than there can be jobs

	Job *Allocate(const char *name, JPH::ColorArg color, const JobFunction &function, JPH::uint32 dependencies);
	void Enqueue(Job *job);
	Job *Dequeue();

	// A bounded queue for many writers and readers (Vyukov): a slot's turn says whose it is.
	struct Slot
	{
		std::atomic<JPH::uint64> mTurn;
		Job *mJob;
	};

	using JobList = JPH::FixedSizeFreeList<Job>;

	JPH::uint mWorkers = 0;
	JobList mJobs;
	std::unique_ptr<Slot[]> mSlots;
	alignas(JPH_CACHE_LINE_SIZE) std::atomic<JPH::uint64> mHead { 0 };
	alignas(JPH_CACHE_LINE_SIZE) std::atomic<JPH::uint64> mTail { 0 };
	alignas(JPH_CACHE_LINE_SIZE) std::atomic<bool> mOpen { false };
	std::atomic<int> mSleeping { 0 };
	JPH::Semaphore mSemaphore;
};
} // namespace mfjolt
