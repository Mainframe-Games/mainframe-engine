#include "world.h"

namespace
{
// Jolt keeps the trees to itself. Naming a private member in an explicit instantiation is allowed, and the build breaks when a new version moves them.
template <class Tag, typename Tag::Type Member>
struct Reach
{
	friend typename Tag::Type Get(Tag) { return Member; }
};

struct TreesOf
{
	using Type = JPH::QuadTree *JPH::BroadPhaseQuadTree::*;
	friend Type Get(TreesOf);
};

struct CountOf
{
	using Type = JPH::uint JPH::BroadPhaseQuadTree::*;
	friend Type Get(CountOf);
};

struct TrackingOf
{
	using Type = JPH::QuadTree::TrackingVector JPH::BroadPhaseQuadTree::*;
	friend Type Get(TrackingOf);
};

template struct Reach<TreesOf, &JPH::BroadPhaseQuadTree::mLayers>;
template struct Reach<CountOf, &JPH::BroadPhaseQuadTree::mNumLayers>;
template struct Reach<TrackingOf, &JPH::BroadPhaseQuadTree::mTracking>;
} // namespace

namespace mfjolt
{
// ── Touches ─────────────────────────────────────────────────────────────────

// Jolt makes contacts for surfaces that are still 2 cm apart. Bodies at rest overlap by up to its slop, so those count and approaching ones do not.
constexpr float cTouchDistance = 0.002f;

void Touches::SetReports(const BodyID &body, bool reports)
{
	uint8 &now = mReports[body.GetIndex()];
	if ((now != 0) == reports)
		return;
	now = reports ? 1 : 0;
	mCount = reports ? mCount + 1 : mCount - 1;
	if (!reports)
		mTouching.erase(std::remove_if(mTouching.begin(), mTouching.end(), [&](const Pair &pair) { return BodyID(pair.mBody).GetIndex() == body.GetIndex(); }), mTouching.end());
}

void Touches::Add(const Body &first, const Body &second, const ContactManifold &manifold)
{
	const bool one = Reports(first.GetID());
	const bool two = Reports(second.GetID());
	if (!(one || two) || manifold.mPenetrationDepth < -cTouchDistance)
		return;
	const uint32 a = first.GetID().GetIndexAndSequenceNumber();
	const uint32 b = second.GetID().GetIndexAndSequenceNumber();
	const std::lock_guard<std::mutex> lock(mLock);
	if (one)
		mSeen.push_back({ a, b });
	if (two)
		mSeen.push_back({ b, a });
}

void Touches::EndStep(const PhysicsSystem &system)
{
	const BodyLockInterface &bodies = system.GetBodyLockInterfaceNoLock();
	for (const Pair &pair : mTouching)
	{
		const Body *body = bodies.TryGetBody(BodyID(pair.mBody));
		const Body *other = bodies.TryGetBody(BodyID(pair.mOther));
		if (body != nullptr && other != nullptr && !body->IsActive() && !other->IsActive() && Reports(body->GetID()))
			mSeen.push_back(pair);
	}

	std::sort(mSeen.begin(), mSeen.end());
	mSeen.erase(std::unique(mSeen.begin(), mSeen.end()), mSeen.end());
	mTouching.swap(mSeen);
	mSeen.clear();
}

uint32 Touches::Read(const BodyID &body, const PhysicsSystem &system, uint64_t *user_data, uint32 capacity) const
{
	const BodyLockInterface &bodies = system.GetBodyLockInterfaceNoLock();
	const uint32 id = body.GetIndexAndSequenceNumber();
	uint32 count = 0;
	for (auto pair = std::lower_bound(mTouching.begin(), mTouching.end(), Pair { id, 0 }); pair != mTouching.end() && pair->mBody == id; ++pair)
	{
		const Body *other = bodies.TryGetBody(BodyID(pair->mOther));
		if (other == nullptr)
			continue;
		if (count < capacity)
			user_data[count] = other->GetUserData();
		++count;
	}

	return count;
}

// ── Trees ───────────────────────────────────────────────────────────────────

void Trees::Init(const PhysicsSystem &system)
{
	mPhase = static_cast<const BroadPhaseQuadTree *>(&system.GetBroadPhaseQuery()); // the only one PhysicsSystem makes
}

template <class Query>
void Trees::ForEach(const BroadPhaseLayerFilter &layers, const Query &query) const
{
	const QuadTree *trees = mPhase->*Get(TreesOf());
	const uint count = mPhase->*Get(CountOf());
	const QuadTree::TrackingVector &tracking = mPhase->*Get(TrackingOf());
	for (uint i = 0; i < count; ++i)
		if (trees[i].HasBodies() && layers.ShouldCollide(BroadPhaseLayer(BroadPhaseLayer::Type(i))) && !query(trees[i], tracking))
			break;
}

void Trees::CastRay(const RayCast &ray, RayCastBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const
{
	ForEach(layers, [&](const QuadTree &tree, const QuadTree::TrackingVector &tracking) {
		tree.CastRay(ray, collector, objects, tracking);
		return !collector.ShouldEarlyOut();
	});
}

void Trees::CollideAABox(const AABox &box, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const
{
	ForEach(layers, [&](const QuadTree &tree, const QuadTree::TrackingVector &tracking) {
		tree.CollideAABox(box, collector, objects, tracking);
		return !collector.ShouldEarlyOut();
	});
}

void Trees::CollideSphere(Vec3Arg center, float radius, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const
{
	ForEach(layers, [&](const QuadTree &tree, const QuadTree::TrackingVector &tracking) {
		tree.CollideSphere(center, radius, collector, objects, tracking);
		return !collector.ShouldEarlyOut();
	});
}

void Trees::CollidePoint(Vec3Arg point, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const
{
	ForEach(layers, [&](const QuadTree &tree, const QuadTree::TrackingVector &tracking) {
		tree.CollidePoint(point, collector, objects, tracking);
		return !collector.ShouldEarlyOut();
	});
}

void Trees::CollideOrientedBox(const OrientedBox &box, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const
{
	ForEach(layers, [&](const QuadTree &tree, const QuadTree::TrackingVector &tracking) {
		tree.CollideOrientedBox(box, collector, objects, tracking);
		return !collector.ShouldEarlyOut();
	});
}

void Trees::CastAABox(const AABoxCast &box, CastShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const
{
	ForEach(layers, [&](const QuadTree &tree, const QuadTree::TrackingVector &tracking) {
		tree.CastAABox(box, collector, objects, tracking);
		return !collector.ShouldEarlyOut();
	});
}
} // namespace mfjolt
