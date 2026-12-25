// The world behind an mfjolt_world and what the parts of the shim share. Not public.
#pragma once

#include "mfjolt.h"

#include <Jolt/Jolt.h>

#include "job_system.h"

#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Core/UnorderedMap.h>
#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseQuadTree.h>
#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/Collision/GroupFilter.h>
#include <Jolt/Physics/Collision/Shape/Shape.h>
#include <Jolt/Physics/PhysicsSystem.h>

#include <algorithm>
#include <cmath>
#include <mutex>

namespace mfjolt
{
using namespace JPH;

// Keeps the reason for mfjolt_last_error.
void Fail(const char *format, ...);

// ── Conversions ─────────────────────────────────────────────────────────────

inline Vec3 In(const mfjolt_float3 &v) { return Vec3(v.x, v.y, v.z); }
inline RVec3 InReal(const mfjolt_real3 &v) { return RVec3(v.x, v.y, v.z); }
inline mfjolt_float3 Out(Vec3Arg v) { return { v.GetX(), v.GetY(), v.GetZ() }; }
inline mfjolt_real3 OutReal(RVec3Arg v) { return { float(v.GetX()), float(v.GetY()), float(v.GetZ()) }; }
inline mfjolt_quat Out(QuatArg q) { return { q.GetX(), q.GetY(), q.GetZ(), q.GetW() }; }

inline bool Finite(const mfjolt_float3 &v) { return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z); }
inline bool Finite(const mfjolt_real3 &v) { return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z); }

// A unit quaternion, or false for one that has no direction.
inline bool In(const mfjolt_quat &q, Quat &rotation)
{
	const Vec4 v(q.x, q.y, q.z, q.w);
	const float length = v.Length();
	if (!std::isfinite(length) || length < 1.0e-6f)
		return false;
	rotation = Quat(v / length);
	return true;
}

inline const Shape *In(const mfjolt_shape *shape) { return reinterpret_cast<const Shape *>(shape); }

// ── Layers ──────────────────────────────────────────────────────────────────

// Jolt's object layer is the number of a (layer, mask) pair with the kind of body in the low bits: 32 layers and 32 masks and a kind do not fit in 64 bits.
enum Kind : uint32 { cStill = 0, cMoving = 1, cSensor = 2, cKinds = 3 };

class Layers final : public BroadPhaseLayerInterface, public ObjectVsBroadPhaseLayerFilter, public ObjectLayerPairFilter
{
public:
	ObjectLayer OfKind(ObjectLayer layer, Kind kind) const { return ObjectLayer((layer & ~ObjectLayer(3)) | ObjectLayer(kind)); }

	ObjectLayer Find(uint32 layer, uint32 mask, Kind kind)
	{
		const uint64 key = uint64(mask) << 32 | layer;
		auto found = mNumbers.find(key);
		uint32 number;
		if (found != mNumbers.end())
		{
			number = found->second;
		}
		else
		{
			number = uint32(mPairs.size());
			mPairs.push_back({ layer, mask });
			mNumbers.insert(std::make_pair(key, number));
		}

		return ObjectLayer(number << 2 | uint32(kind));
	}

	uint32 LayerOf(ObjectLayer layer) const { return mPairs[layer >> 2].mLayer; }

	uint GetNumBroadPhaseLayers() const override { return cKinds; }
	BroadPhaseLayer GetBroadPhaseLayer(ObjectLayer layer) const override { return BroadPhaseLayer(BroadPhaseLayer::Type(layer & 3)); }
#if defined(JPH_EXTERNAL_PROFILE) || defined(JPH_PROFILE_ENABLED)
	const char *GetBroadPhaseLayerName(BroadPhaseLayer) const override { return "mfjolt"; }
#endif

	bool ShouldCollide(ObjectLayer layer, BroadPhaseLayer other) const override { return (layer & 3) != cStill || other != BroadPhaseLayer(BroadPhaseLayer::Type(cStill)); }

	bool ShouldCollide(ObjectLayer first, ObjectLayer second) const override
	{
		const Pair &a = mPairs[first >> 2];
		const Pair &b = mPairs[second >> 2];
		return ((a.mLayer & b.mMask) | (b.mLayer & a.mMask)) != 0;
	}

private:
	struct Pair
	{
		uint32 mLayer;
		uint32 mMask;
	};

	Array<Pair> mPairs;
	UnorderedMap<uint64, uint32> mNumbers;
};

class MaskFilter final : public ObjectLayerFilter
{
public:
	MaskFilter(const Layers &layers, uint32 mask) : mLayers(layers), mMask(mask) { }

	bool ShouldCollide(ObjectLayer layer) const override { return (mLayers.LayerOf(layer) & mMask) != 0; }

private:
	const Layers &mLayers;
	uint32 mMask;
};

// ── Which bodies never collide ──────────────────────────────────────────────

// Bodies of the same group, and pairs that were named. Only bodies that have either carry the filter, so the others cost nothing.
class Exclusions final : public GroupFilter
{
public:
	// The bodies that `body` never collides with; none forgets it.
	void Set(uint32 body, const uint32_t *others, uint32 count)
	{
		if (count == 0)
			mOthers.erase(body);
		else
			mOthers[body].assign(others, others + count);
	}

	bool Has(uint32 body) const { return mOthers.find(body) != mOthers.end(); }

	bool CanCollide(const CollisionGroup &first, const CollisionGroup &second) const override
	{
		if (first.GetGroupID() != CollisionGroup::cInvalidGroup && first.GetGroupID() == second.GetGroupID())
			return false;
		const auto others = mOthers.find(first.GetSubGroupID());
		if (others == mOthers.end())
			return true;
		for (const uint32 other : others->second)
			if (other == second.GetSubGroupID())
				return false;
		return true;
	}

private:
	UnorderedMap<uint32, Array<uint32>> mOthers; // by the number of the body in its id
};

// ── What touches the bodies that report it ──────────────────────────────────

class Touches final : public ContactListener
{
public:
	explicit Touches(uint32 max_bodies) : mReports(max_bodies, uint8(0)) { }

	bool Reports(const BodyID &body) const { return mReports[body.GetIndex()] != 0; }
	void SetReports(const BodyID &body, bool reports);

	// How many bodies report. Without any the world needs no listener.
	uint32 GetCount() const { return mCount; }

	void OnContactAdded(const Body &first, const Body &second, const ContactManifold &manifold, ContactSettings &) override { Add(first, second, manifold); }
	void OnContactPersisted(const Body &first, const Body &second, const ContactManifold &manifold, ContactSettings &) override { Add(first, second, manifold); }

	// Before a step of substeps this long.
	void BeginStep(float delta) { mDelta = delta; }

	// After a step: pairs that were not seen in it stay only while both bodies sleep.
	void EndStep(const PhysicsSystem &system);

	// The bodies that touch `body` after the last step.
	uint32 Read(const BodyID &body, const PhysicsSystem &system, mfjolt_touch *touches, uint32 capacity) const;

private:
	struct Pair
	{
		uint32 mBody; // reports
		uint32 mOther;
		RVec3 mPosition;
		Vec3 mNormal;   // from the other one
		Vec3 mVelocity; // of the body, past the other one, before they met
		float mImpulse;

		bool operator<(const Pair &other) const { return mBody != other.mBody ? mBody < other.mBody : mOther < other.mOther; }
		bool operator==(const Pair &other) const { return mBody == other.mBody && mOther == other.mOther; }
	};

	void Add(const Body &first, const Body &second, const ContactManifold &manifold);

	Array<uint8> mReports; // by the number of the body in its id
	uint32 mCount = 0;
	float mDelta = 0.0f;
	std::mutex mLock;
	Array<Pair> mSeen;     // in this step, in any order
	Array<Pair> mTouching; // after the last step, sorted
};

// ── The search tree without its lock ────────────────────────────────────────

// Jolt takes a lock for every query so that one may run beside a step, and all threads that cast rays then write to that one lock: on an M5 rays
// got slower with each thread. The ABI allows no query beside a step or a change, so this one goes to the trees directly.
class Trees final : public BroadPhaseQuery
{
public:
	void Init(const PhysicsSystem &system);

	void CastRay(const RayCast &ray, RayCastBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const override;
	void CollideAABox(const AABox &box, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const override;
	void CollideSphere(Vec3Arg center, float radius, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const override;
	void CollidePoint(Vec3Arg point, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const override;
	void CollideOrientedBox(const OrientedBox &box, CollideShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const override;
	void CastAABox(const AABoxCast &box, CastShapeBodyCollector &collector, const BroadPhaseLayerFilter &layers, const ObjectLayerFilter &objects) const override;
	AABox GetBounds() const override { return mPhase->GetBounds(); }

private:
	template <class Query>
	void ForEach(const BroadPhaseLayerFilter &layers, const Query &query) const;

	const BroadPhaseQuadTree *mPhase = nullptr;
};
} // namespace mfjolt

struct mfjolt_world
{
	JPH_OVERRIDE_NEW_DELETE

	explicit mfjolt_world(const mfjolt_world_desc &desc) : mTouches(desc.max_bodies), mTemp(desc.temp_bytes)
	{
		using namespace mfjolt;
		mSystem.Init(desc.max_bodies, 0, desc.max_body_pairs, desc.max_contacts, mLayers, mLayers, mLayers);
		mSystem.SetGravity(In(desc.gravity));
		PhysicsSettings settings = mSystem.GetPhysicsSettings();
		settings.mNumVelocitySteps = max(desc.velocity_steps, uint32(2));
		settings.mNumPositionSteps = max(desc.position_steps, uint32(1));
		mSystem.SetPhysicsSettings(settings);
		mSystem.SetCombineFriction([](const Body &first, const SubShapeID &, const Body &second, const SubShapeID &) { return max(first.GetFriction(), second.GetFriction()); });
		mTrees.Init(mSystem);
	}

	const JPH::Body *Find(uint32_t id) const
	{
		const JPH::BodyID body(id);
		return body.IsInvalid() ? nullptr : mSystem.GetBodyLockInterfaceNoLock().TryGetBody(body);
	}

	JPH::Body *Find(uint32_t id)
	{
		const JPH::BodyID body(id);
		return body.IsInvalid() ? nullptr : mSystem.GetBodyLockInterfaceNoLock().TryGetBody(body);
	}

	mfjolt::Layers mLayers; // these before the system, which keeps references to them
	mfjolt::Touches mTouches;
	JPH::Ref<mfjolt::Exclusions> mExclusions = new mfjolt::Exclusions();
	mfjolt::Trees mTrees;
	JPH::TempAllocatorImplWithMallocFallback mTemp;
	mfjolt::JobSystem mJobs;
	JPH::PhysicsSystem mSystem;
};
