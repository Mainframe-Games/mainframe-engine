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
#define MFJOLT_ABI_VERSION ((0u << 16) | 4u)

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
typedef struct mfjolt_joint mfjolt_joint;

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
#define MFJOLT_BODY_CHANGES_MOTION 8u   /* mfjolt_body_set_motion may be called; costs a static body its motion data */
#define MFJOLT_BODY_REPORTS_TOUCH 16u   /* mfjolt_read_touching may be called */

/* Bits of locked axes: the body does not move along, or turn about, the world's axis. */
#define MFJOLT_LOCK_X 1u
#define MFJOLT_LOCK_Y 2u
#define MFJOLT_LOCK_Z 4u
#define MFJOLT_LOCK_TURN_X 8u
#define MFJOLT_LOCK_TURN_Y 16u
#define MFJOLT_LOCK_TURN_Z 32u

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
	float friction;            /* of two bodies the larger counts, for restitution too */
	float restitution;
	float linear_damping;      /* per second: v' = -damping * v */
	float angular_damping;
	float gravity_factor;
	uint32_t group;            /* bodies of the same group never collide; 0: none */
	uint32_t locked_axes;      /* MFJOLT_LOCK_*, dynamic bodies only */
} mfjolt_body_desc;

/* What of a body can change while it is in the world, beside its pose, its shape and its filter. */
typedef struct mfjolt_body_settings
{
	uint32_t flags;            /* MFJOLT_BODY_CAN_SLEEP, _CONTINUOUS and _REPORTS_TOUCH; the others stay as they are */
	uint32_t locked_axes;
	float mass;                /* kg, with the inertia of the shape; 0: from the shape's volume */
	float friction;
	float restitution;
	float linear_damping;
	float angular_damping;
	float gravity_factor;
} mfjolt_body_settings;

typedef struct mfjolt_place
{
	mfjolt_real3 position;
	mfjolt_quat rotation;
} mfjolt_place;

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
	uint32_t exclude;          /* a body that is not hit, or MFJOLT_NO_BODY */
	uint32_t flags;            /* MFJOLT_RAY_* */
} mfjolt_ray;

/* Without it a ray that starts inside a convex shape hits it at once, with fraction 0 and no normal. */
#define MFJOLT_RAY_SKIPS_INSIDE 1u

typedef struct mfjolt_ray_hit
{
	uint64_t user_data;
	mfjolt_real3 position;
	mfjolt_float3 normal;
	float fraction;            /* 0..1 along the ray */
	uint32_t body;             /* MFJOLT_NO_BODY: nothing was hit, and the rest is zero */
	uint32_t part;             /* of a compound shape: its number in mfjolt_shape_compound's parts */
	uint32_t reserved;
} mfjolt_ray_hit;

/* What touches a body after a step, or bounced off it within the step. */
typedef struct mfjolt_touch
{
	uint64_t user_data;        /* of the other body */
	mfjolt_real3 position;     /* the middle of where they touch */
	mfjolt_float3 normal;      /* from the other body */
	mfjolt_float3 velocity;    /* of this body there, past the other one, before the step pushed them apart */
	float impulse;             /* N s: about what that push took; for bodies at rest about what a step of gravity does */
} mfjolt_touch;

/* Where another shape meets a body. */
typedef struct mfjolt_shape_hit
{
	uint64_t user_data;
	mfjolt_real3 position;     /* on the body's surface */
	mfjolt_float3 normal;      /* of the body's surface, towards the other shape; a unit vector or zero */
	float fraction;            /* of a cast: how far the shape moved, 0..1 */
	float depth;               /* how deep the shapes overlap; negative: how far they are apart */
	uint32_t body;
	uint32_t part;
} mfjolt_shape_hit;

/* A piece of a compound shape. */
typedef struct mfjolt_part
{
	const mfjolt_shape *shape;
	mfjolt_float3 position;
	mfjolt_quat rotation;
} mfjolt_part;

/* How a joint's axis may move. */
#define MFJOLT_AXIS_FREE 0u
#define MFJOLT_AXIS_LIMITED 1u     /* between `lower` and `upper`; held at one value when they are equal */
#define MFJOLT_AXIS_LOCKED 3u      /* held at 0 */
#define MFJOLT_AXIS_MOTOR 4u       /* or'ed to it */
#define MFJOLT_AXIS_SPRING 8u

/* An offset (metres) or an angle (radians) of body 2's frame in body 1's. */
typedef struct mfjolt_joint_axis
{
	uint32_t flags;            /* MFJOLT_AXIS_* */
	float lower, upper;
	float motor_velocity;
	float motor_max;           /* N or N m */
	float spring_target;
	float spring_frequency;    /* Hz, whatever the masses are */
	float spring_damping;      /* 1: no overshoot */
} mfjolt_joint_axis;

#define MFJOLT_JOINT_LENGTH 1u     /* linear[0] is the distance between the anchors; the other two are not used */
#define MFJOLT_JOINT_CONE 2u       /* angular[0] is the twist about X, angular[1] the angle between the two X axes; the third is not used */

typedef struct mfjolt_joint_desc
{
	uint32_t body1, body2;     /* MFJOLT_NO_BODY: the world */
	mfjolt_place frame1;       /* in the bodies */
	mfjolt_place frame2;
	uint32_t flags;            /* MFJOLT_JOINT_* */
	mfjolt_joint_axis linear[3];  /* along the axes of frame 1 */
	mfjolt_joint_axis angular[3]; /* XYZ Euler angles, Rx(x) Ry(y) Rz(z) */
} mfjolt_joint_desc;

/* Impulses in the last step or substep, N s and N m s; angular motors do not count. */
typedef struct mfjolt_joint_load
{
	float linear_impulse;
	float angular_impulse;
} mfjolt_joint_load;

/* Springs that draw body 2 towards a pose in body 1's space, each only as strong as its maximum. A frequency or maximum of 0 turns one off. */
typedef struct mfjolt_pull
{
	mfjolt_place target;
	float angular_frequency, angular_damping, max_torque;
	float linear_frequency, linear_damping, max_force;
} mfjolt_pull;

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
/* The shape with its centre of mass at its origin, so that a body turns about its position. */
MFJOLT_API mfjolt_shape *mfjolt_shape_centred(const mfjolt_shape *shape);
/* Nothing: for a body that has no shape yet. */
MFJOLT_API mfjolt_shape *mfjolt_shape_empty(void);
/* 1 for shapes that only static and kinematic bodies can have (meshes, height fields and what is made of them). */
MFJOLT_API int32_t mfjolt_shape_is_concave(const mfjolt_shape *shape);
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

/*
 * Changes to one body. All of them ignore a body that is not in the world, and none wakes a body unless it says so.
 */
MFJOLT_API void mfjolt_body_set(mfjolt_world *world, uint32_t body, const mfjolt_body_settings *settings);
/* Needs MFJOLT_BODY_CHANGES_MOTION. Follow it with mfjolt_body_set, which gives the body its mass. */
MFJOLT_API void mfjolt_body_set_motion(mfjolt_world *world, uint32_t body, uint32_t motion);
/* Follow it with mfjolt_body_set for a dynamic body. Returns an MFJOLT_* code. */
MFJOLT_API int32_t mfjolt_body_set_shape(mfjolt_world *world, uint32_t body, const mfjolt_shape *shape);
MFJOLT_API void mfjolt_body_set_filter(mfjolt_world *world, uint32_t body, uint32_t layer, uint32_t mask, uint32_t group);
/* The bodies that `body` never collides with; each of them must be told of `body` as well. */
MFJOLT_API void mfjolt_body_set_excluded(mfjolt_world *world, uint32_t body, const uint32_t *others, uint32_t count);
MFJOLT_API void mfjolt_body_set_place(mfjolt_world *world, uint32_t body, const mfjolt_place *place);
/* Wakes the body when a velocity is not zero, as the next four do. */
MFJOLT_API void mfjolt_body_set_velocity(mfjolt_world *world, uint32_t body, const mfjolt_float3 *linear, const mfjolt_float3 *angular);
/* Newtons, for the next step, at a point in the world or (NULL) the centre of mass. */
MFJOLT_API void mfjolt_body_add_force(mfjolt_world *world, uint32_t body, const mfjolt_float3 *force, const mfjolt_real3 *at);
MFJOLT_API void mfjolt_body_add_torque(mfjolt_world *world, uint32_t body, const mfjolt_float3 *torque);
MFJOLT_API void mfjolt_body_add_impulse(mfjolt_world *world, uint32_t body, const mfjolt_float3 *impulse, const mfjolt_real3 *at);
MFJOLT_API void mfjolt_body_wake(mfjolt_world *world, uint32_t body);
/* Wakes the bodies whose bounds are within 5 cm of this one's: what rests on it, before it goes or changes. */
MFJOLT_API void mfjolt_body_wake_neighbours(mfjolt_world *world, uint32_t body);

/*
 * Joints. A joint goes before its bodies do. None of these wakes a body, except that a body that is awake wakes the ones it is joined to.
 * NULL from the first two: see mfjolt_last_error.
 */
MFJOLT_API mfjolt_joint *mfjolt_joint_add(mfjolt_world *world, const mfjolt_joint_desc *desc);
/* A pull does nothing until it is set. The calls for joints take pulls too, except mfjolt_joint_set. */
MFJOLT_API mfjolt_joint *mfjolt_pull_add(mfjolt_world *world, uint32_t body1, uint32_t body2);
/* The axes of a joint, three each. Ignored when a value is not a number. */
MFJOLT_API void mfjolt_joint_set(mfjolt_joint *joint, const mfjolt_joint_axis *linear, const mfjolt_joint_axis *angular);
MFJOLT_API void mfjolt_pulls_set(mfjolt_joint *const *pulls, const mfjolt_pull *settings, uint32_t count);
MFJOLT_API void mfjolt_joint_set_enabled(mfjolt_joint *joint, int32_t enabled);
MFJOLT_API void mfjolt_joint_remove(mfjolt_world *world, mfjolt_joint *joint);
MFJOLT_API void mfjolt_joints_read(const mfjolt_joint *const *joints, mfjolt_joint_load *loads, uint32_t count);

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

/* The bodies that touch a body with MFJOLT_BODY_REPORTS_TOUCH after the last step: returns how many, writes at most `capacity`. */
MFJOLT_API uint32_t mfjolt_read_touching(const mfjolt_world *world, uint32_t body, mfjolt_touch *touches, uint32_t capacity);

/* mfjolt_cast_shape and mfjolt_collide_shape take a convex shape or a compound of them; two concave shapes never overlap. `exclude` is a body or MFJOLT_NO_BODY. */

/* Moves a shape from a place along `motion`; 1 when it meets a body, and the first one. */
MFJOLT_API int32_t mfjolt_cast_shape(const mfjolt_world *world, const mfjolt_shape *shape, const mfjolt_place *place, const mfjolt_float3 *motion,
	uint32_t mask, uint32_t exclude, mfjolt_shape_hit *hit);
/* Everything that is closer than `distance`, the deepest first: returns how many hits there are, writes at most `capacity`. */
MFJOLT_API uint32_t mfjolt_collide_shape(const mfjolt_world *world, const mfjolt_shape *shape, const mfjolt_place *place, float distance,
	uint32_t mask, uint32_t exclude, mfjolt_shape_hit *hits, uint32_t capacity);
/* The user data of each body that overlaps the shape, once: returns how many there are, writes at most `capacity`. */
MFJOLT_API uint32_t mfjolt_overlap_shape(const mfjolt_world *world, const mfjolt_shape *shape, const mfjolt_place *place, uint32_t mask,
	uint32_t exclude, uint64_t *user_data, uint32_t capacity);
MFJOLT_API uint32_t mfjolt_overlap_point(const mfjolt_world *world, const mfjolt_real3 *point, uint32_t mask, uint32_t exclude,
	uint64_t *user_data, uint32_t capacity);
/* 1 when two shapes at two places overlap; needs no world. */
MFJOLT_API int32_t mfjolt_shapes_overlap(const mfjolt_shape *first, const mfjolt_place *first_place, const mfjolt_shape *second,
	const mfjolt_place *second_place);

/* A hash of everything that the next step depends on: equal for equal simulations. */
MFJOLT_API uint64_t mfjolt_state_hash(const mfjolt_world *world);

#ifdef __cplusplus
}
#endif

#endif /* MFJOLT_H */
