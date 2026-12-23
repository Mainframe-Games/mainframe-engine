// What asks the world and changes nothing: rays, moving shapes, overlaps. Any number of threads at once, but not beside a step.
#include "world.h"

#include <Jolt/Physics/Collision/AABoxCast.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollidePointResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/CollisionCollectorImpl.h>
#include <Jolt/Physics/Collision/CollisionDispatch.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/Shape/CompoundShape.h>
#include <Jolt/Physics/Collision/Shape/DecoratedShape.h>
#include <Jolt/Physics/Collision/ShapeCast.h>

using namespace JPH;
using namespace mfjolt;

// Jolt's own narrow phase copies a TransformedShape for every body it looks at, which counts a reference to the shape up and down. All threads
// that ask about bodies with the same shape write to that one counter. The collectors below go to the shape of the body and leave the counter alone.
namespace
{
constexpr float cNoNormal = 1.0e-12f; // squared

uint32_t PartOf(const Body &body, const SubShapeID &id)
{
	const Shape *shape = body.GetShape();
	if (shape->GetSubType() == EShapeSubType::OffsetCenterOfMass)
		shape = static_cast<const DecoratedShape *>(shape)->GetInnerShape(); // has no part in the id
	if (shape->GetType() != EShapeType::Compound)
		return 0;
	SubShapeID rest;
	const CompoundShape *compound = static_cast<const CompoundShape *>(shape);
	return compound->GetCompoundUserData(compound->GetSubShapeIndexFromID(id, rest));
}

// The bodies near something, each handed to Visit(const Body &) of a collector for its shape.
template <class Base, class Visitor>
class Near final : public Base
{
public:
	Near(const mfjolt_world &world, uint32_t exclude, Visitor &visitor) : mBodies(world.mSystem.GetBodyLockInterfaceNoLock()), mExclude(exclude), mVisitor(visitor) { }

	void AddHit(const typename Base::ResultType &result) override
	{
		BodyID id;
		if constexpr (std::is_same_v<typename Base::ResultType, BodyID>)
			id = result;
		else
			id = result.mBodyID;
		if (id == mExclude)
			return;
		const Body *body = mBodies.TryGetBody(id);
		if (body == nullptr)
			return;
		mVisitor.Visit(*body);
		this->UpdateEarlyOutFraction(mVisitor.GetEarlyOutFraction());
	}

private:
	const BodyLockInterface &mBodies;
	const BodyID mExclude;
	Visitor &mVisitor;
};

class NearestOnRay
{
public:
	NearestOnRay(const RayCast &ray, bool skips_inside) : mRay(ray) { mSettings.mTreatConvexAsSolid = !skips_inside; }

	void Visit(const Body &body)
	{
		mNearest.Reset();
		if (mBody != nullptr)
			mNearest.UpdateEarlyOutFraction(mHit.mFraction);
		body.GetShape()->CastRay(mRay.Transformed(body.GetInverseCenterOfMassTransform().ToMat44()), mSettings, SubShapeIDCreator(), mNearest);
		if (!mNearest.HadHit())
			return;
		mHit = mNearest.mHit;
		mBody = &body;
	}

	float GetEarlyOutFraction() const { return mBody != nullptr ? mHit.GetEarlyOutFraction() : CollisionCollectorTraitsCastRay::InitialEarlyOutFraction; }

	const Body *mBody = nullptr;
	RayCastResult mHit;

private:
	const RayCast &mRay;
	RayCastSettings mSettings;
	ClosestHitCollisionCollector<CastRayCollector> mNearest;
};

class FirstInWay
{
public:
	FirstInWay(const ShapeCast &cast) : mCast(cast) { mSettings.mReturnDeepestPoint = true; }

	void Visit(const Body &body)
	{
		mNearest.Reset();
		if (mBody != nullptr)
			mNearest.UpdateEarlyOutFraction(mHit.GetEarlyOutFraction());
		mSettings.mActiveEdgeMovementDirection = mCast.mDirection;
		CollisionDispatch::sCastShapeVsShapeWorldSpace(mCast, mSettings, body.GetShape(), Vec3::sOne(), {}, body.GetCenterOfMassTransform().ToMat44(), SubShapeIDCreator(),
			SubShapeIDCreator(), mNearest);
		if (!mNearest.HadHit())
			return;
		mHit = mNearest.mHit;
		mBody = &body;
	}

	float GetEarlyOutFraction() const { return mBody != nullptr ? mHit.GetEarlyOutFraction() : CollisionCollectorTraitsCastShape::InitialEarlyOutFraction; }

	const Body *mBody = nullptr;
	ShapeCastResult mHit;

private:
	const ShapeCast &mCast;
	ShapeCastSettings mSettings;
	ClosestHitCollisionCollector<CastShapeCollector> mNearest;
};

void Fill(mfjolt_shape_hit &hit, const Body &body, const CollideShapeResult &result, float fraction)
{
	const float length = result.mPenetrationAxis.LengthSq();
	hit = {};
	hit.user_data = body.GetUserData();
	hit.body = body.GetID().GetIndexAndSequenceNumber();
	hit.part = PartOf(body, result.mSubShapeID2);
	hit.position = OutReal(RVec3(result.mContactPointOn2));
	hit.normal = Out(length > cNoNormal ? -result.mPenetrationAxis / std::sqrt(length) : Vec3::sZero());
	hit.fraction = fraction;
	hit.depth = result.mPenetrationDepth;
}

// Every hit of a shape that stands still.
class Around
{
public:
	Around(const Shape *shape, Mat44Arg place, float distance) : mShape(shape), mPlace(place) { mCollector.mSettings.mMaxSeparationDistance = distance; }

	void Visit(const Body &body)
	{
		mCollector.mBody = &body;
		CollisionDispatch::sCollideShapeVsShape(mShape, body.GetShape(), Vec3::sOne(), Vec3::sOne(), mPlace, body.GetCenterOfMassTransform().ToMat44(), SubShapeIDCreator(),
			SubShapeIDCreator(), mCollector.mSettings, mCollector);
	}

	float GetEarlyOutFraction() const { return CollisionCollectorTraitsCollideShape::InitialEarlyOutFraction; }

	struct Collector final : CollideShapeCollector
	{
		void AddHit(const CollideShapeResult &result) override
		{
			mHits.emplace_back();
			Fill(mHits.back(), *mBody, result, 0.0f);
		}

		const Body *mBody = nullptr;
		CollideShapeSettings mSettings;
		Array<mfjolt_shape_hit> mHits;
	};

	Collector mCollector;

private:
	const Shape *mShape;
	const Mat44 mPlace;
};

// Bodies that pass a test, once each: the broad phase names a body once.
template <class Test>
class Passing
{
public:
	Passing(const Test &test, uint64_t *user_data, uint32_t capacity) : mTest(test), mUserData(user_data), mCapacity(capacity) { }

	void Visit(const Body &body)
	{
		if (!mTest(body))
			return;
		if (mCount < mCapacity)
			mUserData[mCount] = body.GetUserData();
		++mCount;
	}

	float GetEarlyOutFraction() const { return CollisionCollectorTraitsCollideShape::InitialEarlyOutFraction; }

	uint32_t mCount = 0;

private:
	const Test &mTest;
	uint64_t *mUserData;
	const uint32_t mCapacity;
};

bool Overlap(const Shape *first, Mat44Arg first_place, const Shape *second, Mat44Arg second_place)
{
	if (first->MustBeStatic() && second->MustBeStatic())
		return false;
	AnyHitCollisionCollector<CollideShapeCollector> any;
	CollisionDispatch::sCollideShapeVsShape(first, second, Vec3::sOne(), Vec3::sOne(), first_place, second_place, SubShapeIDCreator(), SubShapeIDCreator(), {}, any);
	return any.HadHit();
}

// Where the centre of mass of a shape at a place is, or false for a place that is none.
bool PlaceOf(const mfjolt_shape *shape, const mfjolt_place *place, Mat44 &transform)
{
	Quat rotation;
	if (shape == nullptr || place == nullptr || !Finite(place->position) || !In(place->rotation, rotation))
		return false;
	transform = Mat44::sRotationTranslation(rotation, Vec3(InReal(place->position))).PreTranslated(In(shape)->GetCenterOfMass());
	return true;
}
} // namespace

extern "C" {

MFJOLT_API void mfjolt_cast_rays(const mfjolt_world *world, const mfjolt_ray *rays, mfjolt_ray_hit *hits, uint32_t count)
{
	for (uint32_t i = 0; i < count; ++i)
	{
		const mfjolt_ray &from = rays[i];
		mfjolt_ray_hit &hit = hits[i];
		hit = {};
		hit.body = MFJOLT_NO_BODY;
		if (!Finite(from.from) || !Finite(from.along))
			continue;
		const RayCast ray(Vec3(InReal(from.from)), In(from.along));
		NearestOnRay nearest(ray, (from.flags & MFJOLT_RAY_SKIPS_INSIDE) != 0);
		Near<RayCastBodyCollector, NearestOnRay> collector(*world, from.exclude, nearest);
		world->mTrees.CastRay(ray, collector, {}, MaskFilter(world->mLayers, from.mask));
		const Body *body = nearest.mBody;
		if (body == nullptr)
			continue;
		const RVec3 position(ray.GetPointOnRay(nearest.mHit.mFraction));
		hit.user_data = body->GetUserData();
		hit.position = OutReal(position);
		if (nearest.mHit.mFraction > 0.0f)
			hit.normal = Out(body->GetWorldSpaceSurfaceNormal(nearest.mHit.mSubShapeID2, position));
		hit.fraction = nearest.mHit.mFraction;
		hit.body = body->GetID().GetIndexAndSequenceNumber();
		hit.part = PartOf(*body, nearest.mHit.mSubShapeID2);
	}
}

MFJOLT_API int32_t mfjolt_cast_shape(const mfjolt_world *world, const mfjolt_shape *shape, const mfjolt_place *place, const mfjolt_float3 *motion,
	uint32_t mask, uint32_t exclude, mfjolt_shape_hit *hit)
{
	Mat44 start;
	*hit = {};
	hit->body = MFJOLT_NO_BODY;
	if (!PlaceOf(shape, place, start) || !Finite(*motion) || In(shape)->MustBeStatic())
		return 0;
	const ShapeCast cast(In(shape), Vec3::sOne(), start, In(*motion));
	FirstInWay first(cast);
	Near<CastShapeBodyCollector, FirstInWay> collector(*world, exclude, first);
	AABoxCast box;
	box.mBox = cast.mShapeWorldBounds;
	box.mDirection = cast.mDirection;
	world->mTrees.CastAABox(box, collector, {}, MaskFilter(world->mLayers, mask));
	if (first.mBody == nullptr)
		return 0;
	Fill(*hit, *first.mBody, first.mHit, first.mHit.mFraction);
	return 1;
}

MFJOLT_API uint32_t mfjolt_collide_shape(const mfjolt_world *world, const mfjolt_shape *shape, const mfjolt_place *place, float distance,
	uint32_t mask, uint32_t exclude, mfjolt_shape_hit *hits, uint32_t capacity)
{
	Mat44 at;
	if (!PlaceOf(shape, place, at) || !(distance >= 0.0f) || In(shape)->MustBeStatic())
		return 0;
	Around around(In(shape), at, distance);
	Near<CollideShapeBodyCollector, Around> collector(*world, exclude, around);
	AABox bounds = In(shape)->GetWorldSpaceBounds(at, Vec3::sOne());
	bounds.ExpandBy(Vec3::sReplicate(distance));
	world->mTrees.CollideAABox(bounds, collector, {}, MaskFilter(world->mLayers, mask));
	Array<mfjolt_shape_hit> &found = around.mCollector.mHits;
	std::stable_sort(found.begin(), found.end(), [](const mfjolt_shape_hit &a, const mfjolt_shape_hit &b) { return a.depth != b.depth ? a.depth > b.depth : a.body < b.body; });
	std::copy_n(found.begin(), min(uint32_t(found.size()), capacity), hits);
	return uint32_t(found.size());
}

MFJOLT_API uint32_t mfjolt_overlap_shape(const mfjolt_world *world, const mfjolt_shape *shape, const mfjolt_place *place, uint32_t mask,
	uint32_t exclude, uint64_t *user_data, uint32_t capacity)
{
	Mat44 at;
	if (!PlaceOf(shape, place, at))
		return 0;
	const auto test = [&](const Body &body) { return Overlap(In(shape), at, body.GetShape(), body.GetCenterOfMassTransform().ToMat44()); };
	Passing<decltype(test)> passing(test, user_data, capacity);
	Near<CollideShapeBodyCollector, decltype(passing)> collector(*world, exclude, passing);
	world->mTrees.CollideAABox(In(shape)->GetWorldSpaceBounds(at, Vec3::sOne()), collector, {}, MaskFilter(world->mLayers, mask));
	return passing.mCount;
}

MFJOLT_API uint32_t mfjolt_overlap_point(const mfjolt_world *world, const mfjolt_real3 *point, uint32_t mask, uint32_t exclude,
	uint64_t *user_data, uint32_t capacity)
{
	if (!Finite(*point))
		return 0;
	const Vec3 at(InReal(*point));
	const auto test = [&](const Body &body) {
		AnyHitCollisionCollector<CollidePointCollector> any;
		body.GetShape()->CollidePoint(Vec3(body.GetInverseCenterOfMassTransform() * RVec3(at)), SubShapeIDCreator(), any);
		return any.HadHit();
	};
	Passing<decltype(test)> passing(test, user_data, capacity);
	Near<CollideShapeBodyCollector, decltype(passing)> collector(*world, exclude, passing);
	world->mTrees.CollidePoint(at, collector, {}, MaskFilter(world->mLayers, mask));
	return passing.mCount;
}

MFJOLT_API int32_t mfjolt_shapes_overlap(const mfjolt_shape *first, const mfjolt_place *first_place, const mfjolt_shape *second,
	const mfjolt_place *second_place)
{
	Mat44 a, b;
	if (!PlaceOf(first, first_place, a) || !PlaceOf(second, second_place, b) ||
		!In(first)->GetWorldSpaceBounds(a, Vec3::sOne()).Overlaps(In(second)->GetWorldSpaceBounds(b, Vec3::sOne())))
		return 0;
	return Overlap(In(first), a, In(second), b) ? 1 : 0;
}

MFJOLT_API uint32_t mfjolt_read_touching(const mfjolt_world *world, uint32_t id, uint64_t *user_data, uint32_t capacity)
{
	const Body *body = world->Find(id);
	return body != nullptr ? world->mTouches.Read(body->GetID(), world->mSystem, user_data, capacity) : 0;
}

} // extern "C"
