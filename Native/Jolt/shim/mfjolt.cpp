// mfjolt: the C ABI in include/mfjolt.h over Jolt Physics (external/JoltPhysics, compiled into this library).
#include "mfjolt.h"

#include "world.h"

#include <Jolt/Core/Factory.h>
#include <Jolt/Core/QuickSort.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/EmptyShape.h>
#include <Jolt/Physics/Collision/Shape/HeightFieldShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/OffsetCenterOfMassShape.h>
#include <Jolt/Physics/Collision/Shape/RotatedTranslatedShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>
#include <Jolt/Physics/StateRecorder.h>
#include <Jolt/RegisterTypes.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>

#if defined(_WIN32)
#include <malloc.h>
#elif defined(__APPLE__)
#include <malloc/malloc.h>
#else
#include <malloc.h>
#endif

using namespace JPH;
using namespace mfjolt;

static_assert(sizeof(mfjolt_world_desc) == 36 && sizeof(mfjolt_body_desc) == 120 && sizeof(mfjolt_pose) == 64 &&
				  sizeof(mfjolt_ray) == 36 && sizeof(mfjolt_ray_hit) == 48 && sizeof(mfjolt_part) == 40 && sizeof(mfjolt_place) == 28 &&
				  sizeof(mfjolt_body_settings) == 32 && sizeof(mfjolt_shape_hit) == 48,
	"the C# structs have these sizes");

namespace
{
thread_local char sError[256] = "";
std::atomic<int64> sAllocated { 0 };
} // namespace

void mfjolt::Fail(const char *format, ...)
{
	va_list args;
	va_start(args, format);
	std::vsnprintf(sError, sizeof(sError), format, args);
	va_end(args);
}

namespace
{
// ── Memory: the platform's allocator, counted ───────────────────────────────

int64 SizeOf(void *block)
{
#if defined(_WIN32)
	return int64(_msize(block));
#elif defined(__APPLE__)
	return int64(malloc_size(block));
#else
	return int64(malloc_usable_size(block));
#endif
}

void *Count(void *block)
{
	if (block != nullptr)
		sAllocated.fetch_add(SizeOf(block), std::memory_order_relaxed);
	return block;
}

void CountedFree(void *block)
{
	if (block == nullptr)
		return;
	sAllocated.fetch_sub(SizeOf(block), std::memory_order_relaxed);
	std::free(block);
}

void *CountedReallocate(void *block, size_t, size_t size)
{
	if (block != nullptr)
		sAllocated.fetch_sub(SizeOf(block), std::memory_order_relaxed);
	return Count(std::realloc(block, size));
}

#if defined(_WIN32)
// Not counted: the size of such a block cannot be asked for without its alignment, which Jolt does not hand back.
void *CountedAlignedAllocate(size_t size, size_t alignment)
{
	return _aligned_malloc(size, alignment);
}

void CountedAlignedFree(void *block)
{
	_aligned_free(block);
}
#else
void *CountedAlignedAllocate(size_t size, size_t alignment)
{
	void *block = nullptr;
	return posix_memalign(&block, alignment, size) == 0 ? Count(block) : nullptr;
}

void CountedAlignedFree(void *block)
{
	CountedFree(block);
}
#endif

void WriteTrace(const char *format, ...)
{
	va_list args;
	va_start(args, format);
	std::vfprintf(stderr, format, args);
	va_end(args);
	std::fputc('\n', stderr);
}

#ifdef JPH_ENABLE_ASSERTS
bool ReportAssert(const char *expression, const char *message, const char *file, uint line)
{
	std::fprintf(stderr, "[mfjolt] %s:%u: %s %s\n", file, line, expression, message != nullptr ? message : "");
	return true; // break
}
#endif

void Initialize()
{
	static std::once_flag once;
	std::call_once(once, [] {
		Allocate = [](size_t size) { return Count(std::malloc(size)); };
		Reallocate = CountedReallocate;
		Free = CountedFree;
		AlignedAllocate = CountedAlignedAllocate;
		AlignedFree = CountedAlignedFree;
		JPH::Trace = WriteTrace;
		JPH_IF_ENABLE_ASSERTS(JPH::AssertFailed = ReportAssert;)
		Factory::sInstance = new Factory();
		RegisterTypes();
	});
}

mfjolt_shape *Give(const ShapeSettings::ShapeResult &result)
{
	if (result.HasError())
	{
		Fail("%s", result.GetError().c_str());
		return nullptr;
	}

	Shape *shape = result.Get().GetPtr();
	shape->AddRef();
	return reinterpret_cast<mfjolt_shape *>(shape);
}

// Hashes what Jolt would save, eight bytes at a time.
class HashRecorder final : public StateRecorder
{
public:
	void WriteBytes(const void *data, size_t count) override
	{
		const uint8 *bytes = static_cast<const uint8 *>(data);
		for (; count >= 8; count -= 8, bytes += 8)
		{
			uint64 part;
			std::memcpy(&part, bytes, 8);
			Mix(part);
		}

		if (count > 0)
		{
			uint64 part = 0;
			std::memcpy(&part, bytes, count);
			Mix(part ^ uint64(count) << 56);
		}
	}

	void ReadBytes(void *, size_t) override { }
	bool IsEOF() const override { return false; }
	bool IsFailed() const override { return false; }

	uint64 GetHash() const { return mHash; }

private:
	void Mix(uint64 part)
	{
		mHash = (mHash ^ part) * 0x9e3779b97f4a7c15ull;
		mHash ^= mHash >> 32;
	}

	uint64 mHash = 0xcbf29ce484222325ull;
};
} // namespace

namespace
{
void Write(const Body &body, mfjolt_pose &pose)
{
	pose.user_data = body.GetUserData();
	pose.position = OutReal(body.GetPosition());
	pose.rotation = Out(body.GetRotation());
	const bool moves = !body.IsStatic();
	pose.linear_velocity = Out(moves ? body.GetLinearVelocity() : Vec3::sZero());
	pose.angular_velocity = Out(moves ? body.GetAngularVelocity() : Vec3::sZero());
	pose.body = body.GetID().GetIndexAndSequenceNumber();
}

// All six locked leaves a dynamic body that nothing moves; Jolt takes that as no mass.
EAllowedDOFs Unlocked(uint32_t locked)
{
	static_assert(uint(EAllowedDOFs::TranslationX) == MFJOLT_LOCK_X && uint(EAllowedDOFs::RotationZ) == MFJOLT_LOCK_TURN_Z);
	return EAllowedDOFs(~locked & uint32_t(EAllowedDOFs::All));
}

// Gives the body the filter for its group and its excluded bodies, or takes it away when it has neither.
void SetGroup(mfjolt_world &world, Body &body, uint32_t group)
{
	const uint32 index = body.GetID().GetIndex();
	if (group == 0 && !world.mExclusions->Has(index))
		body.SetCollisionGroup(CollisionGroup());
	else
		body.SetCollisionGroup(CollisionGroup(world.mExclusions, group == 0 ? CollisionGroup::cInvalidGroup : group, index));
}

bool Convert(mfjolt_world &world, const mfjolt_body_desc &desc, uint32_t index, BodyCreationSettings &settings)
{
	Quat rotation;
	if (desc.shape == nullptr || desc.motion > MFJOLT_DYNAMIC || !Finite(desc.position) || !Finite(desc.linear_velocity) ||
		!Finite(desc.angular_velocity) || !In(desc.rotation, rotation) || !(desc.mass >= 0.0f) || !std::isfinite(desc.mass))
	{
		Fail("body %u: no shape, an unknown kind of motion, or a pose, velocity or mass that is not a number", index);
		return false;
	}

	const Shape *shape = In(desc.shape);
	if (desc.motion == MFJOLT_DYNAMIC && shape->MustBeStatic())
	{
		Fail("body %u: its shape is only for static and kinematic bodies", index);
		return false;
	}

	const bool sensor = (desc.flags & MFJOLT_BODY_SENSOR) != 0;
	const EMotionType motion = desc.motion == MFJOLT_STATIC ? EMotionType::Static : desc.motion == MFJOLT_KINEMATIC ? EMotionType::Kinematic : EMotionType::Dynamic;
	const Kind kind = sensor ? cSensor : motion == EMotionType::Static ? cStill : cMoving;
	settings = BodyCreationSettings(shape, InReal(desc.position), rotation, motion, world.mLayers.Find(desc.layer, desc.mask, kind));
	settings.mUserData = desc.user_data;
	settings.mLinearVelocity = In(desc.linear_velocity);
	settings.mAngularVelocity = In(desc.angular_velocity);
	settings.mIsSensor = sensor;
	settings.mAllowSleeping = (desc.flags & MFJOLT_BODY_CAN_SLEEP) != 0;
	settings.mMotionQuality = (desc.flags & MFJOLT_BODY_CONTINUOUS) != 0 ? EMotionQuality::LinearCast : EMotionQuality::Discrete;
	settings.mFriction = desc.friction;
	settings.mRestitution = desc.restitution;
	settings.mLinearDamping = desc.linear_damping;
	settings.mAngularDamping = desc.angular_damping;
	settings.mGravityFactor = desc.gravity_factor;
	settings.mMaxLinearVelocity = 1.0e7f; // Jolt's 500 m/s would hold back a kinematic body that is moved far in one step
	settings.mMaxAngularVelocity = 1.0e3f;
	settings.mAllowDynamicOrKinematic = (desc.flags & MFJOLT_BODY_CHANGES_MOTION) != 0;
	if (motion == EMotionType::Dynamic)
		settings.mAllowedDOFs = Unlocked(desc.locked_axes);
	if (motion == EMotionType::Kinematic)
	{
		// Never used while it is kinematic, and a triangle mesh has none.
		settings.mOverrideMassProperties = EOverrideMassProperties::MassAndInertiaProvided;
		settings.mMassPropertiesOverride.mMass = 1.0f;
		settings.mMassPropertiesOverride.mInertia = Mat44::sIdentity();
	}
	else if (desc.mass > 0.0f)
	{
		settings.mOverrideMassProperties = EOverrideMassProperties::CalculateInertia;
		settings.mMassPropertiesOverride.mMass = desc.mass;
	}

	return true;
}
} // namespace

extern "C" {

MFJOLT_API uint32_t mfjolt_abi_version(void)
{
	return MFJOLT_ABI_VERSION;
}

MFJOLT_API uint32_t mfjolt_library_version(void)
{
	return uint32_t(JPH_VERSION_MAJOR) << 16 | uint32_t(JPH_VERSION_MINOR) << 8 | uint32_t(JPH_VERSION_PATCH);
}

MFJOLT_API const char *mfjolt_last_error(void)
{
	return sError;
}

MFJOLT_API uint64_t mfjolt_allocated_bytes(void)
{
	return uint64_t(max(sAllocated.load(std::memory_order_relaxed), int64(0)));
}

MFJOLT_API mfjolt_shape *mfjolt_shape_box(const mfjolt_float3 *half_extents, float convex_radius)
{
	Initialize();
	if (half_extents == nullptr || !Finite(*half_extents) || !(half_extents->x > 0.0f) || !(half_extents->y > 0.0f) || !(half_extents->z > 0.0f))
	{
		Fail("a box needs a size");
		return nullptr;
	}

	const Vec3 half = In(*half_extents);
	return Give(BoxShapeSettings(half, Clamp(convex_radius, 0.0f, half.ReduceMin())).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_sphere(float radius)
{
	Initialize();
	return Give(SphereShapeSettings(radius).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_capsule(float half_height, float radius)
{
	Initialize();
	if (half_height <= 0.0f)
		return mfjolt_shape_sphere(radius);
	return Give(CapsuleShapeSettings(half_height, radius).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_cylinder(float half_height, float radius, float convex_radius)
{
	Initialize();
	if (!(half_height > 0.0f) || !(radius > 0.0f))
	{
		Fail("a cylinder needs a height and a radius");
		return nullptr;
	}

	return Give(CylinderShapeSettings(half_height, radius, Clamp(convex_radius, 0.0f, min(half_height, radius))).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_convex(const mfjolt_float3 *points, uint32_t count, float convex_radius)
{
	Initialize();
	if (points == nullptr || count < 3)
	{
		Fail("a convex shape needs three points or more");
		return nullptr;
	}

	Array<Vec3> list;
	list.reserve(count);
	for (uint32_t i = 0; i < count; ++i)
	{
		if (!Finite(points[i]))
		{
			Fail("point %u is not a number", i);
			return nullptr;
		}

		list.push_back(In(points[i]));
	}

	return Give(ConvexHullShapeSettings(list, max(convex_radius, 0.0f)).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_mesh(const mfjolt_float3 *vertices, uint32_t vertex_count, const uint32_t *indices, uint32_t index_count)
{
	Initialize();
	if (vertices == nullptr || indices == nullptr || index_count == 0 || index_count % 3 != 0)
	{
		Fail("a mesh needs vertices and three indices for each triangle");
		return nullptr;
	}

	VertexList points;
	points.reserve(vertex_count);
	for (uint32_t i = 0; i < vertex_count; ++i)
	{
		if (!Finite(vertices[i]))
		{
			Fail("vertex %u is not a number", i);
			return nullptr;
		}

		points.push_back(Float3(vertices[i].x, vertices[i].y, vertices[i].z));
	}

	IndexedTriangleList triangles;
	triangles.reserve(index_count / 3);
	for (uint32_t i = 0; i < index_count; i += 3)
	{
		if (indices[i] >= vertex_count || indices[i + 1] >= vertex_count || indices[i + 2] >= vertex_count)
		{
			Fail("triangle %u names a vertex that is not there", i / 3);
			return nullptr;
		}

		triangles.push_back(IndexedTriangle(indices[i], indices[i + 1], indices[i + 2], 0));
	}

	return Give(MeshShapeSettings(std::move(points), std::move(triangles)).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_height_field(const float *samples, uint32_t size, const mfjolt_float3 *offset, const mfjolt_float3 *scale)
{
	Initialize();
	if (samples == nullptr || offset == nullptr || scale == nullptr || size < 4 || size > 16384 || !Finite(*offset) || !Finite(*scale) ||
		!(scale->x > 0.0f) || !(scale->z > 0.0f))
	{
		Fail("a height field needs 4 to 16384 samples a side and a scale");
		return nullptr;
	}

	return Give(HeightFieldShapeSettings(samples, In(*offset), In(*scale), size).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_compound(const mfjolt_part *parts, uint32_t count)
{
	Initialize();
	if (parts == nullptr || count == 0)
	{
		Fail("a compound shape needs parts");
		return nullptr;
	}

	StaticCompoundShapeSettings settings;
	for (uint32_t i = 0; i < count; ++i)
	{
		Quat rotation;
		if (parts[i].shape == nullptr || !Finite(parts[i].position) || !In(parts[i].rotation, rotation))
		{
			Fail("part %u has no shape or no place", i);
			return nullptr;
		}

		if (count == 1)
			return Give(RotatedTranslatedShapeSettings(In(parts[i].position), rotation, In(parts[i].shape)).Create());
		settings.AddShape(In(parts[i].position), rotation, In(parts[i].shape), i);
	}

	return Give(settings.Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_centred(const mfjolt_shape *shape)
{
	Initialize();
	if (shape == nullptr)
	{
		Fail("no shape");
		return nullptr;
	}

	return Give(OffsetCenterOfMassShapeSettings(-In(shape)->GetCenterOfMass(), In(shape)).Create());
}

MFJOLT_API mfjolt_shape *mfjolt_shape_empty(void)
{
	Initialize();
	return Give(EmptyShapeSettings().Create());
}

MFJOLT_API int32_t mfjolt_shape_is_concave(const mfjolt_shape *shape)
{
	return shape != nullptr && In(shape)->MustBeStatic() ? 1 : 0;
}

MFJOLT_API void mfjolt_shape_release(mfjolt_shape *shape)
{
	if (shape != nullptr)
		reinterpret_cast<Shape *>(shape)->Release();
}

MFJOLT_API mfjolt_world *mfjolt_world_create(const mfjolt_world_desc *desc)
{
	Initialize();
	if (desc == nullptr || desc->max_bodies == 0 || desc->max_bodies > BodyID::cMaxBodyIndex || desc->max_body_pairs == 0 ||
		desc->max_contacts == 0 || !Finite(desc->gravity))
	{
		Fail("a world needs room for bodies, pairs and contacts");
		return nullptr;
	}

	return new mfjolt_world(*desc);
}

MFJOLT_API void mfjolt_world_destroy(mfjolt_world *world)
{
	if (world == nullptr)
		return;
	BodyIDVector bodies;
	world->mSystem.GetBodies(bodies);
	if (!bodies.empty())
	{
		BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
		interface.RemoveBodies(bodies.data(), int(bodies.size()));
		interface.DestroyBodies(bodies.data(), int(bodies.size()));
	}

	delete world;
}

MFJOLT_API void mfjolt_world_set_gravity(mfjolt_world *world, const mfjolt_float3 *gravity)
{
	if (gravity != nullptr && Finite(*gravity))
		world->mSystem.SetGravity(In(*gravity));
}

MFJOLT_API int32_t mfjolt_bodies_add(mfjolt_world *world, const mfjolt_body_desc *descs, uint32_t count, uint32_t *ids)
{
	if (world == nullptr || (count > 0 && (descs == nullptr || ids == nullptr)))
	{
		Fail("no world or no bodies");
		return MFJOLT_ERROR_ARGUMENT;
	}

	if (count == 0)
		return MFJOLT_OK;
	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	BodyIDVector created;
	created.reserve(count);
	int32_t result = MFJOLT_OK;
	BodyCreationSettings settings;
	for (uint32_t i = 0; i < count; ++i)
	{
		if (!Convert(*world, descs[i], i, settings))
		{
			result = MFJOLT_ERROR_ARGUMENT;
			break;
		}

		Body *body = interface.CreateBody(settings);
		if (body == nullptr)
		{
			Fail("the world has room for %u bodies", world->mSystem.GetMaxBodies());
			result = MFJOLT_ERROR_FULL;
			break;
		}

		if (descs[i].group != 0)
			SetGroup(*world, *body, descs[i].group);
		if ((descs[i].flags & MFJOLT_BODY_REPORTS_TOUCH) != 0)
			world->mTouches.SetReports(body->GetID(), true);
		created.push_back(body->GetID());
	}

	if (result != MFJOLT_OK)
	{
		for (const BodyID &id : created)
			world->mTouches.SetReports(id, false);
		if (!created.empty())
			interface.DestroyBodies(created.data(), int(created.size()));
		return result;
	}

	for (uint32_t i = 0; i < count; ++i)
		ids[i] = created[i].GetIndexAndSequenceNumber();
	const BodyInterface::AddState state = interface.AddBodiesPrepare(created.data(), int(count)); // reorders `created`
	interface.AddBodiesFinalize(created.data(), int(count), state, EActivation::Activate);
	return MFJOLT_OK;
}

MFJOLT_API void mfjolt_bodies_remove(mfjolt_world *world, const uint32_t *ids, uint32_t count)
{
	const BodyLockInterface &bodies = world->mSystem.GetBodyLockInterfaceNoLock();
	BodyIDVector found;
	found.reserve(count);
	for (uint32_t i = 0; i < count; ++i)
	{
		const BodyID id(ids[i]);
		if (!id.IsInvalid() && bodies.TryGetBody(id) != nullptr)
			found.push_back(id);
	}

	// An id that is named twice must not be removed twice.
	QuickSort(found.begin(), found.end());
	found.erase(std::unique(found.begin(), found.end()), found.end());
	if (found.empty())
		return;
	for (const BodyID &id : found)
	{
		world->mTouches.SetReports(id, false);
		world->mExclusions->Set(id.GetIndex(), nullptr, 0);
	}

	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	interface.RemoveBodies(found.data(), int(found.size()));
	interface.DestroyBodies(found.data(), int(found.size()));
}

MFJOLT_API uint32_t mfjolt_body_count(const mfjolt_world *world)
{
	return world->mSystem.GetNumBodies();
}

MFJOLT_API void mfjolt_optimize(mfjolt_world *world)
{
	world->mSystem.OptimizeBroadPhase();
}

MFJOLT_API void mfjolt_body_set(mfjolt_world *world, uint32_t id, const mfjolt_body_settings *settings)
{
	Body *body = world->Find(id);
	if (body == nullptr)
		return;
	body->SetFriction(settings->friction);
	body->SetRestitution(settings->restitution);
	world->mTouches.SetReports(body->GetID(), (settings->flags & MFJOLT_BODY_REPORTS_TOUCH) != 0);
	if (!body->CanBeKinematicOrDynamic())
		return;
	const bool sleeps = (settings->flags & MFJOLT_BODY_CAN_SLEEP) != 0;
	if (sleeps != body->GetAllowSleeping())
		body->SetAllowSleeping(sleeps);
	world->mSystem.GetBodyInterfaceNoLock().SetMotionQuality(body->GetID(), (settings->flags & MFJOLT_BODY_CONTINUOUS) != 0 ? EMotionQuality::LinearCast : EMotionQuality::Discrete);
	MotionProperties &motion = *body->GetMotionPropertiesUnchecked();
	motion.SetLinearDamping(settings->linear_damping);
	motion.SetAngularDamping(settings->angular_damping);
	motion.SetGravityFactor(settings->gravity_factor);
	if (!body->IsDynamic())
		return;
	MassProperties mass;
	mass.mMass = 1.0f;
	mass.mInertia = Mat44::sIdentity();
	if (!body->GetShape()->MustBeStatic()) // else its new shape is still to come
		mass = body->GetShape()->GetMassProperties();
	if (settings->mass > 0.0f)
		mass.ScaleToMass(settings->mass);
	motion.SetMassProperties(Unlocked(settings->locked_axes), mass);
}

MFJOLT_API void mfjolt_body_set_motion(mfjolt_world *world, uint32_t id, uint32_t motion)
{
	const Body *body = world->Find(id);
	if (body == nullptr || !body->CanBeKinematicOrDynamic() || motion > MFJOLT_DYNAMIC)
		return;
	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	interface.SetMotionType(body->GetID(), motion == MFJOLT_STATIC ? EMotionType::Static : motion == MFJOLT_KINEMATIC ? EMotionType::Kinematic : EMotionType::Dynamic,
		motion == MFJOLT_STATIC ? EActivation::DontActivate : EActivation::Activate);
	if (!body->IsSensor())
		interface.SetObjectLayer(body->GetID(), world->mLayers.OfKind(body->GetObjectLayer(), motion == MFJOLT_STATIC ? cStill : cMoving));
}

MFJOLT_API int32_t mfjolt_body_set_shape(mfjolt_world *world, uint32_t id, const mfjolt_shape *shape)
{
	const Body *body = world->Find(id);
	if (body == nullptr)
		return MFJOLT_OK;
	if (shape == nullptr || (body->IsDynamic() && In(shape)->MustBeStatic()))
	{
		Fail("no shape, or one that is only for static and kinematic bodies");
		return MFJOLT_ERROR_ARGUMENT;
	}

	world->mSystem.GetBodyInterfaceNoLock().SetShape(body->GetID(), In(shape), false, EActivation::DontActivate);
	return MFJOLT_OK;
}

MFJOLT_API void mfjolt_body_set_filter(mfjolt_world *world, uint32_t id, uint32_t layer, uint32_t mask, uint32_t group)
{
	Body *body = world->Find(id);
	if (body == nullptr)
		return;
	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	SetGroup(*world, *body, group);
	interface.SetObjectLayer(body->GetID(), world->mLayers.Find(layer, mask, Kind(body->GetObjectLayer() & 3)));
	interface.InvalidateContactCache(body->GetID());
}

MFJOLT_API void mfjolt_body_set_excluded(mfjolt_world *world, uint32_t id, const uint32_t *others, uint32_t count)
{
	Body *body = world->Find(id);
	if (body == nullptr)
		return;
	Array<uint32_t> indices;
	indices.reserve(count);
	for (uint32_t i = 0; i < count; ++i)
		indices.push_back(BodyID(others[i]).GetIndex());
	world->mExclusions->Set(body->GetID().GetIndex(), indices.data(), count);
	const CollisionGroup::GroupID group = body->GetCollisionGroup().GetGroupID();
	SetGroup(*world, *body, group == CollisionGroup::cInvalidGroup ? 0 : group);
	world->mSystem.GetBodyInterfaceNoLock().InvalidateContactCache(body->GetID());
}

MFJOLT_API void mfjolt_body_set_place(mfjolt_world *world, uint32_t id, const mfjolt_place *place)
{
	const Body *body = world->Find(id);
	Quat rotation;
	if (body != nullptr && Finite(place->position) && In(place->rotation, rotation))
		world->mSystem.GetBodyInterfaceNoLock().SetPositionAndRotation(body->GetID(), InReal(place->position), rotation, EActivation::DontActivate);
}

MFJOLT_API void mfjolt_body_set_velocity(mfjolt_world *world, uint32_t id, const mfjolt_float3 *linear, const mfjolt_float3 *angular)
{
	const Body *body = world->Find(id);
	if (body != nullptr && !body->IsStatic() && Finite(*linear) && Finite(*angular))
		world->mSystem.GetBodyInterfaceNoLock().SetLinearAndAngularVelocity(body->GetID(), In(*linear), In(*angular));
}

MFJOLT_API void mfjolt_body_add_force(mfjolt_world *world, uint32_t id, const mfjolt_float3 *force, const mfjolt_real3 *at)
{
	const Body *body = world->Find(id);
	if (body == nullptr || !body->IsDynamic() || !Finite(*force) || (at != nullptr && !Finite(*at)))
		return;
	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	if (at != nullptr)
		interface.AddForce(body->GetID(), In(*force), InReal(*at));
	else
		interface.AddForce(body->GetID(), In(*force));
}

MFJOLT_API void mfjolt_body_add_torque(mfjolt_world *world, uint32_t id, const mfjolt_float3 *torque)
{
	const Body *body = world->Find(id);
	if (body != nullptr && body->IsDynamic() && Finite(*torque))
		world->mSystem.GetBodyInterfaceNoLock().AddTorque(body->GetID(), In(*torque));
}

MFJOLT_API void mfjolt_body_add_impulse(mfjolt_world *world, uint32_t id, const mfjolt_float3 *impulse, const mfjolt_real3 *at)
{
	const Body *body = world->Find(id);
	if (body == nullptr || !body->IsDynamic() || !Finite(*impulse) || (at != nullptr && !Finite(*at)))
		return;
	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	if (at != nullptr)
		interface.AddImpulse(body->GetID(), In(*impulse), InReal(*at));
	else
		interface.AddImpulse(body->GetID(), In(*impulse));
}

MFJOLT_API void mfjolt_body_wake(mfjolt_world *world, uint32_t id)
{
	Body *body = world->Find(id);
	if (body == nullptr || body->IsStatic())
		return;
	if (body->IsActive())
		body->ResetSleepTimer();
	else
		world->mSystem.GetBodyInterfaceNoLock().ActivateBody(body->GetID());
}

MFJOLT_API void mfjolt_body_wake_neighbours(mfjolt_world *world, uint32_t id)
{
	const Body *body = world->Find(id);
	if (body == nullptr)
		return;
	AABox bounds = body->GetWorldSpaceBounds();
	bounds.ExpandBy(Vec3::sReplicate(0.05f));
	world->mSystem.GetBodyInterfaceNoLock().ActivateBodiesInAABox(bounds, {}, {});
}

MFJOLT_API void mfjolt_move_kinematic(mfjolt_world *world, const mfjolt_pose *targets, uint32_t count, float delta)
{
	if (!(delta > 0.0f))
		return;
	BodyInterface &interface = world->mSystem.GetBodyInterfaceNoLock();
	for (uint32_t i = 0; i < count; ++i)
	{
		const Body *body = world->Find(targets[i].body);
		Quat rotation;
		if (body != nullptr && body->IsKinematic() && Finite(targets[i].position) && In(targets[i].rotation, rotation))
			interface.MoveKinematic(body->GetID(), InReal(targets[i].position), rotation, delta);
	}
}

MFJOLT_API void mfjolt_step_begin(mfjolt_world *world, uint32_t workers)
{
	world->mJobs.Begin(min(workers, uint32_t(255)));
}

MFJOLT_API void mfjolt_work(mfjolt_world *world)
{
	world->mJobs.Work();
}

MFJOLT_API uint32_t mfjolt_step(mfjolt_world *world, float delta, uint32_t substeps)
{
	uint32_t result = 0;
	if (delta > 0.0f && std::isfinite(delta))
	{
		world->mSystem.SetContactListener(world->mTouches.GetCount() > 0 ? &world->mTouches : nullptr);
		const uint32_t steps = Clamp(substeps, uint32_t(1), uint32_t(64));
		world->mTouches.BeginStep(delta / float(steps));
		result = uint32_t(world->mSystem.Update(delta, int(steps), &world->mTemp, &world->mJobs));
		if (world->mTouches.GetCount() > 0)
			world->mTouches.EndStep(world->mSystem);
	}

	world->mJobs.End();
	return result;
}

MFJOLT_API uint32_t mfjolt_active_count(const mfjolt_world *world)
{
	return world->mSystem.GetNumActiveBodies(EBodyType::RigidBody);
}

MFJOLT_API uint32_t mfjolt_read_active(const mfjolt_world *world, mfjolt_pose *poses, uint32_t capacity)
{
	const BodyLockInterface &bodies = world->mSystem.GetBodyLockInterfaceNoLock();
	const BodyID *active = world->mSystem.GetActiveBodiesUnsafe(EBodyType::RigidBody);
	const uint32_t count = min(mfjolt_active_count(world), capacity);
	for (uint32_t i = 0; i < count; ++i)
		Write(*bodies.TryGetBody(active[i]), poses[i]);
	return count;
}

MFJOLT_API void mfjolt_read_poses(const mfjolt_world *world, const uint32_t *ids, mfjolt_pose *poses, uint32_t count)
{
	for (uint32_t i = 0; i < count; ++i)
	{
		const Body *body = world->Find(ids[i]);
		if (body != nullptr)
		{
			Write(*body, poses[i]);
			continue;
		}

		poses[i] = {};
		poses[i].body = MFJOLT_NO_BODY;
	}
}

MFJOLT_API uint64_t mfjolt_state_hash(const mfjolt_world *world)
{
	HashRecorder recorder;
	world->mSystem.SaveState(recorder);
	return recorder.GetHash();
}

} // extern "C"
