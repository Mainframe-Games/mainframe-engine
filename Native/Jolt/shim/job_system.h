// Jolt's jobs on threads that somebody else owns: the engine's job workers call Work() for as long as a step lasts.
#pragma once

#include <Jolt/Jolt.h>

#include <Jolt/Core/FixedSizeFreeList.h>
#include <Jolt/Core/JobSystem.h>
#include <Jolt/Core/Semaphore.h>

#include <atomic>
#include <memory>

namespace mfjolt
{
class JobSystem final : public JPH::JobSystem
{
public:
	JPH_OVERRIDE_NEW_DELETE

	JobSystem();

	// Opens the queue for this many workers, before they are woken.
	void Begin(JPH::uint workers);

	// Runs jobs until End. Returns at once when no step is open.
	void Work();

	// The step is over, and all its jobs are done: lets the workers go.
	void End();

	int GetMaxConcurrency() const override { return int(mWorkers) + 1; }
	JobHandle CreateJob(const char *name, JPH::ColorArg color, const JobFunction &function, JPH::uint32 dependencies) override;
	void CreateJobs(const char *name, JPH::ColorArg color, const JobFunction &function, JobHandle *jobs, JPH::uint32 count, JPH::uint32 dependencies) override;

	// A step waits for all its jobs at one barrier. The caller takes them from the queue like a worker meanwhile.
	Barrier *CreateBarrier() override { return &mStep; }
	void DestroyBarrier(Barrier *) override { }
	void WaitForJobs(Barrier *barrier) override;

protected:
	void QueueJob(Job *job) override;
	void QueueJobs(Job **jobs, JPH::uint count) override;
	void FreeJob(Job *job) override;

private:
	static constexpr JPH::uint cJobs = 2048;     // Jolt's cMaxPhysicsJobs
	static constexpr JPH::uint cQueue = 4096;    // a power of two; more than there can be jobs

	class Pending final : public Barrier
	{
	public:
		explicit Pending(JobSystem &jobs) : mJobs(jobs) { }

		void AddJob(const JobHandle &job) override { AddJobs(&job, 1); }
		void AddJobs(const JobHandle *jobs, JPH::uint count) override;
		bool IsDone() const { return mCount.load(std::memory_order_seq_cst) == 0; }

	protected:
		void OnJobFinished(Job *) override { Remove(1); }

	private:
		void Remove(JPH::uint count);

		JobSystem &mJobs;
		alignas(JPH_CACHE_LINE_SIZE) std::atomic<JPH::uint> mCount { 0 };
	};

	// Runs jobs until `done`, and calls `sleep` when there were none for some time.
	template <class Done, class Sleep>
	void RunUntil(const Done &done, const Sleep &sleep);
	bool IsEmpty() const;
	void WakeWorkers(JPH::uint most);
	bool WakeCaller();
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

	Pending mStep { *this };
	JPH::uint mWorkers = 0;
	JobList mJobs;
	std::unique_ptr<Slot[]> mSlots;
	alignas(JPH_CACHE_LINE_SIZE) std::atomic<JPH::uint64> mHead { 0 };
	alignas(JPH_CACHE_LINE_SIZE) std::atomic<JPH::uint64> mTail { 0 };
	alignas(JPH_CACHE_LINE_SIZE) std::atomic<bool> mOpen { false };
	std::atomic<int> mSleeping { 0 };
	std::atomic<bool> mCallerSleeps { false };
	JPH::Semaphore mSemaphore; // of the workers
	JPH::Semaphore mCallerSemaphore;
};
} // namespace mfjolt
