// Takes the islands of a step in batches. Jolt's solver takes them one by one from a counter that all threads write to, and an island of one box on a
// floor is solved faster than that counter gets from one core to another: 1,000 boxes were solved no faster on four threads than on one.
// CMakeLists.txt puts this into a copy of Jolt's PhysicsSystem.cpp.
#pragma once

#include <Jolt/Jolt.h>

#include <Jolt/Physics/IslandBuilder.h>

#include <atomic>

namespace mfjolt
{
class IslandBatch
{
public:
	// The next island for this thread: past the last one when there are none left.
	JPH::uint32 Next(std::atomic<JPH::uint32> &next, const JPH::IslandBuilder &islands)
	{
		if (mNext == mEnd)
		{
			// They are sorted, those with the most contacts and constraints first: the ones behind this one are no larger.
			const JPH::uint32 first = next.load(std::memory_order_relaxed);
			const JPH::uint32 size = first < islands.GetNumIslands() ? cItems / JPH::Clamp(CountItems(first, islands), JPH::uint32(1), cItems) : 1;
			mNext = next.fetch_add(size);
			mEnd = mNext + size;
		}

		return mNext++;
	}

private:
	static constexpr JPH::uint32 cItems = 16; // contacts and constraints in a batch, unless one island has more

	static JPH::uint32 CountItems(JPH::uint32 island, const JPH::IslandBuilder &islands)
	{
		JPH::uint32 *begin, *end;
		JPH::uint32 count = 0;
		if (islands.GetConstraintsInIsland(island, begin, end))
			count += JPH::uint32(end - begin);
		if (islands.GetContactsInIsland(island, begin, end))
			count += JPH::uint32(end - begin);
		return count;
	}

	JPH::uint32 mNext = 0;
	JPH::uint32 mEnd = 0;
};
} // namespace mfjolt
