/*
 * mfjolt: a flat C ABI over Jolt Physics 5.7 (https://github.com/jrouwe/JoltPhysics, MIT) for the engine's 3D physics.
 * Part of Mainframe Engine (docs/proposals/jolt-physics.md, memory/decisions/0341-mfjolt-native-shim.md).
 *
 * - A world is an opaque pointer, a body a 32-bit id (never 0xffffffff), a shape an opaque reference-counted pointer.
 * - Calls that touch many bodies take arrays. No call allocates managed memory or calls back.
 * - Positions are metres, quaternions x y z w. `mfjolt_real3` is float; a double-precision build changes only that type.
 * - Functions that can fail return an MFJOLT_* code or NULL, and leave the reason in mfjolt_last_error (per thread).
 * - Between mfjolt_step_begin and the return of mfjolt_step, only mfjolt_work may be called on that world. Queries may run from
 *   any thread while no step and no change to bodies is going on.
 */
#ifndef MFJOLT_H
#define MFJOLT_H

#include <stddef.h>
#include <stdint.h>

#ifdef _WIN32
#  ifdef MFJOLT_BUILDING
#    define MFJOLT_API __declspec(dllexport)
#  else
#    define MFJOLT_API __declspec(dllimport)
#  endif
#else
#  define MFJOLT_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* ABI version: major << 16 | minor. */
#define MFJOLT_ABI_VERSION ((0u << 16) | 1u)

#define MFJOLT_OK 0
#define MFJOLT_ERROR_ARGUMENT 1
#define MFJOLT_ERROR_FULL 2        /* no room for more bodies */

/* Bits of mfjolt_step's result: a buffer of the world was too small and contacts were ignored. */
#define MFJOLT_STEP_MANIFOLDS_FULL 1u
#define MFJOLT_STEP_PAIRS_FULL 2u
#define MFJOLT_STEP_CONTACTS_FULL 4u

#define MFJOLT_NO_BODY 0xffffffffu

typedef struct mfjolt_world mfjolt_world;
typedef struct mfjolt_shape mfjolt_shape;

typedef struct mfjolt_real3 { float x, y, z; } mfjolt_real3;
typedef struct mfjolt_float3 { float x, y, z; } mfjolt_float3;
typedef struct mfjolt_quat { float x, y, z, w; } mfjolt_quat;

typedef struct mfjolt_world_desc
{
	uint32_t max_bodies;
	uint32_t max_body_pairs;
	uint32_t max_contacts;
	uint32_t temp_bytes;       /* scratch memory of a step; more is taken from the heap when it runs out */
	uint32_t velocity_steps;   /* solver iterations, at least 2 */
	uint32_t position_steps;
	mfjolt_float3 gravity;
} mfjolt_world_desc;

enum { MFJOLT_STATIC = 0, MFJOLT_KINEMATIC = 1, MFJOLT_DYNAMIC = 2 };

#define MFJOLT_BODY_CAN_SLEEP 1u
#define MFJOLT_BODY_CONTINUOUS 2u  /* continuous collision detection */
#define MFJOLT_BODY_SENSOR 4u

typedef struct mfjolt_body_desc
{
	const mfjolt_shape *shape;
	uint64_t user_data;
	mfjolt_real3 position;
	mfjolt_quat rotation;
	mfjolt_float3 linear_velocity;
	mfjolt_float3 angular_velocity;
	uint32_t layer;            /* what it is; two bodies collide when either one's mask has a bit of the other's layer */
	uint32_t mask;
	uint32_t motion;           /* MFJOLT_STATIC ... */
	uint32_t flags;            /* MFJOLT_BODY_* */
	float mass;                /* kg; 0: from the shape's volume */
	float friction;
	float restitution;
	float linear_damping;
	float angular_damping;
	float gravity_factor;
} mfjolt_body_desc;

typedef struct mfjolt_pose
{
	uint64_t user_data;
	mfjolt_real3 position;
	mfjolt_quat rotation;
	mfjolt_float3 linear_velocity;
	mfjolt_float3 angular_velocity;
	uint32_t body;
} mfjolt_pose;

typedef struct mfjolt_ray
{
	mfjolt_real3 from;
	mfjolt_float3 along;       /* to the end of the ray, in metres */
	uint32_t mask;             /* bodies with a layer in it are hit */
} mfjolt_ray;

typedef struct mfjolt_ray_hit
{
	uint64_t user_data;
	mfjolt_real3 position;
	mfjolt_float3 normal;
	float fraction;            /* 0..1 along the ray */
	uint32_t body;             /* MFJOLT_NO_BODY: nothing was hit, and the rest is zero */
} mfjolt_ray_hit;

/* A piece of a compound shape. */
typedef struct mfjolt_part
{
	const mfjolt_shape *shape;
	mfjolt_float3 position;
	mfjolt_quat rotation;
} mfjolt_part;

MFJOLT_API uint32_t mfjolt_abi_version(void);

/* Jolt's version: major << 16 | minor << 8 | patch. */
MFJOLT_API uint32_t mfjolt_library_version(void);

/* Why the last call on this thread failed; "" when none has. Valid until the next failure. */
MFJOLT_API const char *mfjolt_last_error(void);

/* Bytes that Jolt has allocated now, for all worlds and shapes; on Windows without its aligned blocks. */
MFJOLT_API uint64_t mfjolt_allocated_bytes(void);

/* Shapes. They start with one reference, a body or a compound holds its own; mfjolt_shape_release gives the caller's back. Safe on any thread. */
MFJOLT_API mfjolt_shape *mfjolt_shape_box(const mfjolt_float3 *half_extents, float convex_radius);
MFJOLT_API mfjolt_shape *mfjolt_shape_sphere(float radius);
MFJOLT_API mfjolt_shape *mfjolt_shape_capsule(float half_height, float radius); /* half the height of the cylinder between the caps */
MFJOLT_API mfjolt_shape *mfjolt_shape_cylinder(float half_height, float radius, float convex_radius);
MFJOLT_API mfjolt_shape *mfjolt_shape_convex(const mfjolt_float3 *points, uint32_t count, float convex_radius);
MFJOLT_API mfjolt_shape *mfjolt_shape_mesh(const mfjolt_float3 *vertices, uint32_t vertex_count, const uint32_t *indices, uint32_t index_count);
/* samples: size * size heights, row by row along z; the first is at `offset`, neighbours are scale.x and scale.z apart. */
MFJOLT_API mfjolt_shape *mfjolt_shape_height_field(const float *samples, uint32_t size, const mfjolt_float3 *offset, const mfjolt_float3 *scale);
MFJOLT_API mfjolt_shape *mfjolt_shape_compound(const mfjolt_part *parts, uint32_t count);
MFJOLT_API void mfjolt_shape_release(mfjolt_shape *shape);

MFJOLT_API mfjolt_world *mfjolt_world_create(const mfjolt_world_desc *desc);
MFJOLT_API void mfjolt_world_destroy(mfjolt_world *world);
MFJOLT_API void mfjolt_world_set_gravity(mfjolt_world *world, const mfjolt_float3 *gravity);

/* Adds `count` bodies as one batch and writes their ids; none on an error. */
MFJOLT_API int32_t mfjolt_bodies_add(mfjolt_world *world, const mfjolt_body_desc *descs, uint32_t count, uint32_t *ids);
/* Removes bodies; ids that are not in the world are ignored. */
MFJOLT_API void mfjolt_bodies_remove(mfjolt_world *world, const uint32_t *ids, uint32_t count);
MFJOLT_API uint32_t mfjolt_body_count(const mfjolt_world *world);
/* Rebuilds the search tree; after adding many bodies in small batches. */
MFJOLT_API void mfjolt_optimize(mfjolt_world *world);

/* Moves kinematic bodies so that they arrive at the poses after `delta` seconds. */
MFJOLT_API void mfjolt_move_kinematic(mfjolt_world *world, const mfjolt_pose *targets, uint32_t count, float delta);

/*
 * One fixed step, on the caller and on the threads that call mfjolt_work:
 *   mfjolt_step_begin(world, workers);   the caller, before it wakes that many workers (0: the caller does it all)
 *   mfjolt_work(world);                  each worker; returns when the step is over (at once after that)
 *   mfjolt_step(world, delta, substeps); the caller; does not need any worker to come
 * Returns MFJOLT_STEP_* bits. The caller waits for its workers to have left before the next mfjolt_step_begin or a destroy.
 */
MFJOLT_API void mfjolt_step_begin(mfjolt_world *world, uint32_t workers);
MFJOLT_API void mfjolt_work(mfjolt_world *world);
MFJOLT_API uint32_t mfjolt_step(mfjolt_world *world, float delta, uint32_t substeps);

/* Bodies that are awake, and their poses: at most `capacity` written, the number returned. */
MFJOLT_API uint32_t mfjolt_active_count(const mfjolt_world *world);
MFJOLT_API uint32_t mfjolt_read_active(const mfjolt_world *world, mfjolt_pose *poses, uint32_t capacity);
/* The poses of given bodies; one that is not in the world gets MFJOLT_NO_BODY. */
MFJOLT_API void mfjolt_read_poses(const mfjolt_world *world, const uint32_t *ids, mfjolt_pose *poses, uint32_t count);

/* The nearest hit of each ray. Split a large batch over threads by calling it on parts. */
MFJOLT_API void mfjolt_cast_rays(const mfjolt_world *world, const mfjolt_ray *rays, mfjolt_ray_hit *hits, uint32_t count);

/* A hash of everything that the next step depends on: equal for equal simulations. */
MFJOLT_API uint64_t mfjolt_state_hash(const mfjolt_world *world);

#ifdef __cplusplus
}
#endif

#endif /* MFJOLT_H */
