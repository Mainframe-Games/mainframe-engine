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
// How long a thread without a job looks for one before it sleeps. A step alternates between jobs for one thread and jobs for all, for some tens of
// microseconds each, and waking a thread takes as long.
constexpr std::chrono::microseconds cSpinTime(50);
constexpr uint cLooksPerClock = 32;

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
	mOpen.store(false, std::memory_order_seq_cst);
	WakeWorkers(~uint(0));
}

// A thread says that it sleeps before it looks for a reason not to: whoever queues a job or ends the wait after that look sees it.

void JobSystem::Work()
{
	const auto done = [this] { return !mOpen.load(std::memory_order_seq_cst); };
	RunUntil(done, [&] {
		mSleeping.fetch_add(1, std::memory_order_seq_cst);
		if (!done() && IsEmpty())
			mSemaphore.Acquire();
		mSleeping.fetch_sub(1, std::memory_order_seq_cst);
	});
}

// The caller sleeps apart from the workers. One of them that woke for nothing and lay down again could take the signal that all jobs are done, and
// no other would come.
void JobSystem::WaitForJobs(Barrier *barrier)
{
	const Pending &jobs = *static_cast<const Pending *>(barrier);
	const auto done = [&jobs] { return jobs.IsDone(); };
	RunUntil(done, [&] {
		mCallerSleeps.store(true, std::memory_order_seq_cst);
		if ((done() || !IsEmpty()) && mCallerSleeps.exchange(false, std::memory_order_seq_cst))
			return;
		mCallerSemaphore.Acquire(); // who took the flag down has signalled, or will
	});
}

template <class Done, class Sleep>
void JobSystem::RunUntil(const Done &done, const Sleep &sleep)
{
	using Clock = std::chrono::steady_clock;
	Clock::time_point idle;
	uint looks = 0;
	while (!done())
	{
		if (Job *job = Dequeue())
		{
			job->Execute();
			job->Release();
			looks = 0;
			continue;
		}

		if (looks++ % cLooksPerClock != 0)
		{
			Pause();
			continue;
		}

		const Clock::time_point now = Clock::now();
		if (looks == 1)
			idle = now;
		if (now - idle < cSpinTime)
			continue;
		looks = 0;
		sleep();
	}
}

bool JobSystem::IsEmpty() const
{
	const uint64 head = mHead.load(std::memory_order_seq_cst);
	return mTail.load(std::memory_order_seq_cst) == head;
}

void JobSystem::WakeWorkers(uint most)
{
	if (const int sleeping = mSleeping.load(std::memory_order_seq_cst); sleeping > 0)
		mSemaphore.Release(JPH::min(uint(sleeping), most));
}

bool JobSystem::WakeCaller()
{
	if (!mCallerSleeps.load(std::memory_order_seq_cst) || !mCallerSleeps.exchange(false, std::memory_order_seq_cst))
		return false;
	mCallerSemaphore.Release();
	return true;
}

void JobSystem::Pending::AddJobs(const JobHandle *jobs, uint count)
{
	mCount.fetch_add(count, std::memory_order_relaxed); // before a job can end and be taken off
	uint done = 0;
	for (uint i = 0; i < count; ++i)
		if (!jobs[i].GetPtr()->SetBarrier(this))
			++done;
	if (done > 0)
		Remove(done);
}

void JobSystem::Pending::Remove(uint count)
{
	JobSystem &jobs = mJobs;
	if (mCount.fetch_sub(count, std::memory_order_seq_cst) == count)
		jobs.WakeCaller();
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
	for (uint i = 0; i < count; ++i)
		Enqueue(jobs[i]);
	if (WakeCaller() && --count == 0)
		return;
	WakeWorkers(count);
}
} // namespace mfjolt
