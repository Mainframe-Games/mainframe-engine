#include "job_system.h"

#include <chrono>
#include <thread>

#if defined(JPH_CPU_X86)
#include <immintrin.h>
#endif

namespace mfjolt
{
using JPH::uint;
using JPH::uint32;
using JPH::uint64;

namespace
{
// How often an idle worker looks for a job before it sleeps. The jobs of a step follow each other within microseconds, and waking a thread costs more.
constexpr int cSpins = 2000;

void Pause()
{
#if defined(JPH_CPU_X86)
	_mm_pause();
#elif defined(_MSC_VER)
	__yield();
#elif defined(JPH_CPU_ARM)
	__asm__ __volatile__("yield");
#endif
}
} // namespace

JobSystem::JobSystem() :
	JobSystemWithBarrier(8), // Jolt's cMaxPhysicsBarriers
	mSlots(new Slot[cQueue])
{
	mJobs.Init(cJobs, cJobs);
	for (uint i = 0; i < cQueue; ++i)
	{
		mSlots[i].mTurn.store(i, std::memory_order_relaxed);
		mSlots[i].mJob = nullptr;
	}
}

void JobSystem::Begin(uint workers)
{
	mWorkers = workers;
	mOpen.store(true, std::memory_order_seq_cst);
}

void JobSystem::End()
{
	// Jobs that the caller has done itself, through its barrier, are still in the queue.
	while (Job *job = Dequeue())
	{
		job->Execute();
		job->Release();
	}

	mOpen.store(false, std::memory_order_seq_cst);
	if (const int sleeping = mSleeping.load(std::memory_order_seq_cst); sleeping > 0)
		mSemaphore.Release(uint(sleeping));
}

void JobSystem::Work()
{
	int spins = 0;
	while (mOpen.load(std::memory_order_acquire))
	{
		if (Job *job = Dequeue())
		{
			job->Execute();
			job->Release();
			spins = 0;
			continue;
		}

		if (++spins < cSpins)
		{
			Pause();
			continue;
		}

		// Says that it sleeps before it looks again: whoever queues a job or ends the step after that look sees it.
		spins = 0;
		mSleeping.fetch_add(1, std::memory_order_seq_cst);
		const uint64 head = mHead.load(std::memory_order_seq_cst);
		if (mOpen.load(std::memory_order_seq_cst) && mTail.load(std::memory_order_seq_cst) == head)
			mSemaphore.Acquire();
		mSleeping.fetch_sub(1, std::memory_order_seq_cst);
	}
}

JobSystem::Job *JobSystem::Allocate(const char *name, JPH::ColorArg color, const JobFunction &function, uint32 dependencies)
{
	for (;;)
	{
		const uint32 index = mJobs.ConstructObject(name, color, this, function, dependencies);
		if (index != JobList::cInvalidObjectIndex)
			return &mJobs.Get(index);
		std::this_thread::sleep_for(std::chrono::microseconds(100));
	}
}

JPH::JobHandle JobSystem::CreateJob(const char *name, JPH::ColorArg color, const JobFunction &function, uint32 dependencies)
{
	Job *job = Allocate(name, color, function, dependencies);
	JobHandle handle(job); // the job may end before this returns
	if (dependencies == 0)
		QueueJob(job);
	return handle;
}

void JobSystem::CreateJobs(const char *name, JPH::ColorArg color, const JobFunction &function, JobHandle *jobs, uint32 count, uint32 dependencies)
{
	for (uint32 i = 0; i < count; ++i)
		jobs[i] = JobHandle(Allocate(name, color, function, dependencies));
	if (dependencies == 0)
	{
		static_assert(sizeof(JobHandle) == sizeof(Job *));
		QueueJobs(reinterpret_cast<Job **>(jobs), count);
	}
}

void JobSystem::FreeJob(Job *job)
{
	mJobs.DestructObject(job);
}

void JobSystem::Enqueue(Job *job)
{
	job->AddRef(); // the queue's
	uint64 tail = mTail.load(std::memory_order_relaxed);
	for (;;)
	{
		Slot &slot = mSlots[tail & (cQueue - 1)];
		const uint64 turn = slot.mTurn.load(std::memory_order_acquire);
		if (turn == tail)
		{
			if (mTail.compare_exchange_weak(tail, tail + 1, std::memory_order_seq_cst, std::memory_order_relaxed))
			{
				slot.mJob = job;
				slot.mTurn.store(tail + 1, std::memory_order_release);
				return;
			}
		}
		else
		{
			tail = mTail.load(std::memory_order_relaxed);
		}
	}
}

JobSystem::Job *JobSystem::Dequeue()
{
	uint64 head = mHead.load(std::memory_order_relaxed);
	for (;;)
	{
		Slot &slot = mSlots[head & (cQueue - 1)];
		const uint64 turn = slot.mTurn.load(std::memory_order_acquire);
		if (turn == head + 1)
		{
			if (mHead.compare_exchange_weak(head, head + 1, std::memory_order_seq_cst, std::memory_order_relaxed))
			{
				Job *job = slot.mJob;
				slot.mTurn.store(head + cQueue, std::memory_order_release);
				return job;
			}
		}
		else if (turn <= head)
		{
			return nullptr; // empty, or its writer is not done
		}
		else
		{
			head = mHead.load(std::memory_order_relaxed);
		}
	}
}

void JobSystem::QueueJob(Job *job)
{
	QueueJobs(&job, 1);
}

void JobSystem::QueueJobs(Job **jobs, uint count)
{
	// Without workers the caller does every job through its barrier.
	if (mWorkers == 0 || count == 0)
		return;
	for (uint i = 0; i < count; ++i)
		Enqueue(jobs[i]);
	if (const int sleeping = mSleeping.load(std::memory_order_seq_cst); sleeping > 0)
		mSemaphore.Release(JPH::min(uint(sleeping), count));
}
} // namespace mfjolt
