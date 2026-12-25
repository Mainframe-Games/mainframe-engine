// The C ABI from outside: a pile falls on a mesh, on the caller alone and with workers, and both end in the same state.
#include "mfjolt.h"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <thread>
#include <vector>

#define CHECK(condition) \
	do \
	{ \
		if (!(condition)) \
		{ \
			std::fprintf(stderr, "%s:%d: %s (%s)\n", __FILE__, __LINE__, #condition, mfjolt_last_error()); \
			std::exit(1); \
		} \
	} while (false)

namespace
{
const mfjolt_quat cIdentity = { 0.0f, 0.0f, 0.0f, 1.0f };

mfjolt_shape *Box(float x, float y, float z, float convex_radius)
{
	const mfjolt_float3 half = { x, y, z };
	return mfjolt_shape_box(&half, convex_radius);
}

mfjolt_body_desc Body(const mfjolt_shape *shape, mfjolt_real3 position, uint32_t motion)
{
	mfjolt_body_desc desc = {};
	desc.shape = shape;
	desc.position = position;
	desc.rotation = cIdentity;
	desc.layer = 1;
	desc.mask = 1;
	desc.motion = motion;
	desc.flags = MFJOLT_BODY_CAN_SLEEP;
	desc.friction = 0.5f;
	desc.gravity_factor = 1.0f;
	return desc;
}

mfjolt_world *World()
{
	mfjolt_world_desc desc = {};
	desc.max_bodies = 4096;
	desc.max_body_pairs = 16384;
	desc.max_contacts = 16384;
	desc.temp_bytes = 16u << 20;
	desc.velocity_steps = 10;
	desc.position_steps = 2;
	desc.gravity = { 0.0f, -9.81f, 0.0f };
	mfjolt_world *world = mfjolt_world_create(&desc);
	CHECK(world != nullptr);
	return world;
}

void Step(mfjolt_world *world, uint32_t workers)
{
	mfjolt_step_begin(world, workers);
	std::vector<std::thread> threads;
	for (uint32_t i = 0; i < workers; ++i)
		threads.emplace_back([world] { mfjolt_work(world); });
	CHECK(mfjolt_step(world, 1.0f / 60.0f, 1) == 0);
	for (std::thread &thread : threads)
		thread.join();
}

uint64_t Pile(uint32_t workers)
{
	mfjolt_world *world = World();
	const mfjolt_float3 corners[] = { { -50, 0, -50 }, { 50, 0, -50 }, { 50, 0, 50 }, { -50, 0, 50 } };
	const uint32_t triangles[] = { 0, 2, 1, 0, 3, 2 };
	mfjolt_shape *shapes[] = { mfjolt_shape_mesh(corners, 4, triangles, 6), Box(0.5f, 0.5f, 0.5f, 0.05f), mfjolt_shape_sphere(0.5f),
		mfjolt_shape_capsule(0.3f, 0.3f), mfjolt_shape_cylinder(0.5f, 0.4f, 0.05f) };
	std::vector<mfjolt_body_desc> descs = { Body(shapes[0], { 0, 0, 0 }, MFJOLT_STATIC) };
	for (int i = 0; i < 400; ++i)
	{
		descs.push_back(Body(shapes[1 + i % 4], { float(i % 5) * 1.1f, 1.0f + float(i / 25) * 1.2f, float(i / 5 % 5) * 1.1f }, MFJOLT_DYNAMIC));
		descs.back().user_data = uint64_t(i);
	}

	std::vector<uint32_t> ids(descs.size());
	CHECK(mfjolt_bodies_add(world, descs.data(), uint32_t(descs.size()), ids.data()) == MFJOLT_OK);
	for (mfjolt_shape *shape : shapes)
	{
		CHECK(shape != nullptr);
		mfjolt_shape_release(shape); // the bodies hold them
	}

	CHECK(mfjolt_body_count(world) == 401 && mfjolt_active_count(world) == 400);
	for (int i = 0; i < 120; ++i)
		Step(world, workers);
	std::vector<mfjolt_pose> poses(ids.size());
	mfjolt_read_poses(world, ids.data(), poses.data(), uint32_t(ids.size()));
	for (size_t i = 1; i < poses.size(); ++i)
		CHECK(poses[i].user_data == i - 1 && poses[i].position.y > 0.1f && poses[i].position.y < 25.0f);
	const uint64_t hash = mfjolt_state_hash(world);
	mfjolt_bodies_remove(world, ids.data(), uint32_t(ids.size()));
	mfjolt_bodies_remove(world, ids.data(), 1); // gone already
	CHECK(mfjolt_body_count(world) == 0);
	mfjolt_world_destroy(world);
	return hash;
}

void Layers()
{
	mfjolt_world *world = World();
	mfjolt_shape *box = Box(5, 0.5f, 5, 0.0f);
	mfjolt_shape *ball = mfjolt_shape_sphere(0.5f);
	mfjolt_body_desc floor = Body(box, { 0, 0, 0 }, MFJOLT_STATIC);
	floor.layer = 2;
	floor.mask = 0;
	mfjolt_body_desc lands = Body(ball, { -2, 2, 0 }, MFJOLT_DYNAMIC); // its mask alone names the floor
	lands.mask = 2;
	mfjolt_body_desc falls = Body(ball, { 2, 2, 0 }, MFJOLT_DYNAMIC);
	const mfjolt_body_desc all[] = { floor, lands, falls };
	uint32_t ids[3];
	CHECK(mfjolt_bodies_add(world, all, 3, ids) == MFJOLT_OK);
	for (int i = 0; i < 120; ++i)
		Step(world, 0);
	mfjolt_pose poses[3];
	mfjolt_read_poses(world, ids, poses, 3);
	CHECK(std::fabs(poses[1].position.y - 1.0f) < 0.05f);
	CHECK(poses[2].position.y < -2.0f);

	const mfjolt_ray rays[] = { { { 3, 5, 0 }, { 0, -10, 0 }, 2, MFJOLT_NO_BODY, 0 }, { { 3, 5, 0 }, { 0, -10, 0 }, 4, MFJOLT_NO_BODY, 0 },
		{ { -2, 5, 0 }, { 0, -10, 0 }, 3, MFJOLT_NO_BODY, 0 }, { { -2, 5, 0 }, { 0, -10, 0 }, 3, ids[1], 0 } };
	mfjolt_ray_hit hits[4];
	mfjolt_cast_rays(world, rays, hits, 4);
	CHECK(hits[0].body == ids[0] && std::fabs(hits[0].fraction - 0.45f) < 1e-3f && std::fabs(hits[0].normal.y - 1.0f) < 1e-4f);
	CHECK(hits[1].body == MFJOLT_NO_BODY);
	CHECK(hits[2].body == ids[1]);
	CHECK(hits[3].body == ids[0]);
	mfjolt_shape_release(box);
	mfjolt_shape_release(ball);
	mfjolt_world_destroy(world);
}

bool Near(float a, float b) { return std::fabs(a - b) < 2e-3f; }

void Queries()
{
	mfjolt_world *world = World();
	mfjolt_shape *box = Box(0.5f, 0.5f, 0.5f, 0.0f);
	mfjolt_shape *ball = mfjolt_shape_sphere(0.5f);
	const mfjolt_part parts[] = { { box, { -2, 0, 0 }, cIdentity }, { ball, { 2, 0, 0 }, cIdentity } };
	mfjolt_shape *pair = mfjolt_shape_compound(parts, 2);
	mfjolt_body_desc desc = Body(pair, { 0, 0, 0 }, MFJOLT_STATIC);
	desc.user_data = 7;
	uint32_t id;
	CHECK(mfjolt_bodies_add(world, &desc, 1, &id) == MFJOLT_OK);

	const mfjolt_ray rays[] = { { { 2, 5, 0 }, { 0, -10, 0 }, 1, MFJOLT_NO_BODY, 0 }, { { -2, 0, 0 }, { 0, -10, 0 }, 1, MFJOLT_NO_BODY, 0 },
		{ { -2, 0, 0 }, { 0, -10, 0 }, 1, MFJOLT_NO_BODY, MFJOLT_RAY_SKIPS_INSIDE } };
	mfjolt_ray_hit at[3];
	mfjolt_cast_rays(world, rays, at, 3);
	CHECK(at[0].part == 1 && Near(at[0].position.y, 0.5f) && Near(at[0].normal.y, 1.0f));
	CHECK(at[1].part == 0 && at[1].body == id && at[1].fraction == 0.0f && at[1].normal.y == 0.0f);
	CHECK(at[2].body == MFJOLT_NO_BODY);

	mfjolt_shape_hit hit;
	mfjolt_place place = { { 2, 3, 0 }, cIdentity };
	const mfjolt_float3 down = { 0, -4, 0 };
	CHECK(mfjolt_cast_shape(world, ball, &place, &down, 1, MFJOLT_NO_BODY, &hit) == 1);
	CHECK(hit.user_data == 7 && hit.part == 1 && Near(hit.fraction, 0.5f) && Near(hit.normal.y, 1.0f) && Near(hit.position.y, 0.5f));
	CHECK(mfjolt_cast_shape(world, ball, &place, &down, 1, id, &hit) == 0 && hit.body == MFJOLT_NO_BODY);
	CHECK(mfjolt_cast_shape(world, ball, &place, &down, 2, MFJOLT_NO_BODY, &hit) == 0);

	place.position = { -2, 1.1f, 0 };
	CHECK(mfjolt_collide_shape(world, ball, &place, 0.05f, 1, MFJOLT_NO_BODY, &hit, 1) == 0);
	CHECK(mfjolt_collide_shape(world, ball, &place, 0.2f, 1, MFJOLT_NO_BODY, &hit, 1) == 1 && hit.part == 0 && Near(hit.depth, -0.1f) && Near(hit.normal.y, 1.0f));
	uint64_t found = 0;
	CHECK(mfjolt_overlap_shape(world, ball, &place, 1, MFJOLT_NO_BODY, &found, 1) == 0);
	place.position.y = 0.8f;
	CHECK(mfjolt_overlap_shape(world, ball, &place, 1, MFJOLT_NO_BODY, &found, 1) == 1 && found == 7);
	const mfjolt_real3 inside = { 2, 0.4f, 0 }, outside = { 2.4f, 0.4f, 0 };
	CHECK(mfjolt_overlap_point(world, &inside, 1, MFJOLT_NO_BODY, &found, 1) == 1);
	CHECK(mfjolt_overlap_point(world, &outside, 1, MFJOLT_NO_BODY, &found, 1) == 0);
	const mfjolt_place origin = { { 0, 0, 0 }, cIdentity };
	CHECK(mfjolt_shapes_overlap(pair, &origin, ball, &place) == 1);
	place.position.x = 0.0f;
	CHECK(mfjolt_shapes_overlap(pair, &origin, ball, &place) == 0);
	mfjolt_shape_release(pair);
	mfjolt_shape_release(box);
	mfjolt_shape_release(ball);
	mfjolt_world_destroy(world);
}

uint64_t Touching(const mfjolt_world *world, uint32_t body)
{
	mfjolt_touch found[4] = {};
	const uint32_t count = mfjolt_read_touching(world, body, found, 4);
	return count == 0 ? 0 : found[0].user_data * 10 + count;
}

// A ball falls on a floor, too fast to be seen within 2 mm of it.
void Hits()
{
	mfjolt_world *world = World();
	mfjolt_shape *box = Box(5.0f, 0.5f, 5.0f, 0.0f);
	mfjolt_shape *ball = mfjolt_shape_sphere(0.5f);
	mfjolt_body_desc floor = Body(box, { 0, -0.5f, 0 }, MFJOLT_STATIC);
	floor.user_data = 5;
	mfjolt_body_desc falls = Body(ball, { 1, 3.31f, 0 }, MFJOLT_DYNAMIC);
	falls.mass = 2.0f;
	falls.restitution = 0.5f;
	falls.flags |= MFJOLT_BODY_REPORTS_TOUCH;
	const mfjolt_body_desc all[] = { floor, falls };
	uint32_t ids[2];
	CHECK(mfjolt_bodies_add(world, all, 2, ids) == MFJOLT_OK);
	mfjolt_touch touch = {};
	for (int i = 0; i < 120 && mfjolt_read_touching(world, ids[1], &touch, 1) == 0; ++i)
		Step(world, 1);
	const float speed = -touch.velocity.y;
	CHECK(touch.user_data == 5 && std::fabs(speed - 7.4f) < 0.2f && std::fabs(touch.velocity.x) < 1e-3f);
	CHECK(Near(touch.normal.y, 1.0f) && std::fabs(touch.position.x - 1.0f) < 0.01f && std::fabs(touch.position.y) < 0.1f);
	CHECK(std::fabs(touch.impulse - 2.0f * 1.5f * speed) < 0.1f);
	for (int i = 0; i < 400; ++i)
		Step(world, 1);
	CHECK(mfjolt_read_touching(world, ids[1], &touch, 1) == 1 && touch.impulse < 0.5f);
	mfjolt_shape_release(box);
	mfjolt_shape_release(ball);
	mfjolt_world_destroy(world);
}

void Changes()
{
	mfjolt_world *world = World();
	mfjolt_shape *box = Box(0.5f, 0.5f, 0.5f, 0.05f);
	mfjolt_shape *slab = Box(20, 0.5f, 20, 0.0f);
	mfjolt_body_desc descs[] = { Body(slab, { 0, -0.5f, 0 }, MFJOLT_STATIC), Body(box, { 0, 0.6f, 0 }, MFJOLT_DYNAMIC), Body(box, { 0, 1.7f, 0 }, MFJOLT_DYNAMIC) };
	for (uint64_t i = 0; i < 3; ++i)
		descs[i].user_data = i + 1;
	descs[1].flags |= MFJOLT_BODY_CHANGES_MOTION;
	descs[2].flags |= MFJOLT_BODY_REPORTS_TOUCH;
	uint32_t ids[3];
	CHECK(mfjolt_bodies_add(world, descs, 3, ids) == MFJOLT_OK);
	CHECK(Touching(world, ids[2]) == 0);
	for (int i = 0; i < 180; ++i)
		Step(world, 1);
	CHECK(mfjolt_active_count(world) == 0);
	CHECK(Touching(world, ids[2]) == 21); // they sleep, and still touch

	// The two stop colliding: the upper box falls into the lower one's place.
	mfjolt_body_set_excluded(world, ids[1], &ids[2], 1);
	mfjolt_body_set_excluded(world, ids[2], &ids[1], 1);
	mfjolt_body_wake(world, ids[2]);
	for (int i = 0; i < 180; ++i)
		Step(world, 0);
	mfjolt_pose poses[3];
	mfjolt_read_poses(world, ids, poses, 3);
	CHECK(poses[2].position.y < 0.6f && Touching(world, ids[2]) == 11);

	// Heavier, pushed, then stopped as a static body.
	mfjolt_body_set_excluded(world, ids[1], nullptr, 0);
	mfjolt_body_set_excluded(world, ids[2], nullptr, 0);
	mfjolt_body_set_filter(world, ids[2], 4, 0, 0);
	mfjolt_body_settings settings = { MFJOLT_BODY_CAN_SLEEP, MFJOLT_LOCK_Y | MFJOLT_LOCK_TURN_X | MFJOLT_LOCK_TURN_Y | MFJOLT_LOCK_TURN_Z, 10.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f };
	mfjolt_body_set(world, ids[1], &settings);
	const mfjolt_float3 push = { 20, 20, 0 }, still = { 0, 0, 0 };
	mfjolt_body_set_velocity(world, ids[1], &still, &still);
	mfjolt_body_add_impulse(world, ids[1], &push, nullptr);
	Step(world, 0);
	mfjolt_read_poses(world, ids, poses, 3);
	CHECK(Near(poses[1].linear_velocity.x, 2.0f) && poses[1].linear_velocity.y == 0.0f);
	mfjolt_body_set_motion(world, ids[1], MFJOLT_STATIC);
	const mfjolt_place there = { { 0, 5, 0 }, cIdentity };
	mfjolt_body_set_place(world, ids[1], &there);
	Step(world, 0);
	mfjolt_read_poses(world, ids, poses, 3);
	CHECK(poses[1].position.y == 5.0f);
	mfjolt_body_set_motion(world, ids[1], MFJOLT_DYNAMIC);
	settings.locked_axes = 0;
	settings.gravity_factor = 1.0f;
	mfjolt_body_set(world, ids[1], &settings);
	Step(world, 0);
	mfjolt_read_poses(world, ids, poses, 3);
	CHECK(poses[1].position.y < 5.0f);

	// Taking the ground away wakes what lies on it, when it is asked for.
	for (int i = 0; i < 240; ++i)
		Step(world, 0);
	CHECK(mfjolt_active_count(world) == 0);
	mfjolt_body_wake_neighbours(world, ids[0]);
	CHECK(mfjolt_active_count(world) == 2);
	CHECK(mfjolt_body_set_shape(world, ids[1], slab) == MFJOLT_OK);
	mfjolt_shape_release(box);
	mfjolt_shape_release(slab);
	mfjolt_world_destroy(world);
}

mfjolt_joint_axis Axis(uint32_t flags, float lower = 0.0f, float upper = 0.0f)
{
	mfjolt_joint_axis axis = {};
	axis.flags = flags;
	axis.lower = lower;
	axis.upper = upper;
	return axis;
}

// Box `body` on `parent`: the joint is in the middle of the parent and `down` above the body.
mfjolt_joint_desc Hang(uint32_t parent, uint32_t body, mfjolt_real3 at, float down)
{
	mfjolt_joint_desc desc = {};
	desc.body1 = parent;
	desc.body2 = body;
	desc.frame1 = { at, cIdentity };
	desc.frame2 = { { 0, down, 0 }, cIdentity };
	for (int i = 0; i < 3; ++i)
		desc.linear[i] = Axis(MFJOLT_AXIS_LOCKED);
	return desc;
}

// Eight things that hang from the world, one kind of joint each; then the state of all of them.
uint64_t Joints(uint32_t workers)
{
	enum { cPin, cHinge, cSlider, cRope, cCone, cWeld, cSix, cPull, cCount };
	mfjolt_world *world = World();
	mfjolt_shape *box = Box(0.1f, 0.1f, 0.1f, 0.0f);
	mfjolt_body_desc descs[cCount];
	for (int i = 0; i < cCount; ++i)
	{
		descs[i] = Body(box, { 3.0f * float(i), -1, 0 }, MFJOLT_DYNAMIC);
		descs[i].flags = 0;
		descs[i].mass = 2.0f;
		descs[i].linear_velocity = { 0, 0, 1 };
	}

	uint32_t ids[cCount];
	CHECK(mfjolt_bodies_add(world, descs, cCount, ids) == MFJOLT_OK);
	mfjolt_joint *joints[cCount];
	mfjolt_joint_desc joint[cCount];
	for (int i = 0; i < cCount; ++i)
		joint[i] = Hang(MFJOLT_NO_BODY, ids[i], { 3.0f * float(i), 0, 0 }, 1.0f);

	// About X, which the push swings it: stops 0.2 radians out, on its motor.
	joint[cHinge].angular[0] = Axis(MFJOLT_AXIS_LIMITED | MFJOLT_AXIS_MOTOR, -0.2f, 0.3f);
	joint[cHinge].angular[0].motor_velocity = -1.0f;
	joint[cHinge].angular[0].motor_max = 100.0f;
	joint[cHinge].angular[1] = joint[cHinge].angular[2] = Axis(MFJOLT_AXIS_LOCKED);
	for (mfjolt_joint_axis &axis : joint[cSlider].angular)
		axis = Axis(MFJOLT_AXIS_LOCKED);
	joint[cSlider].linear[1] = Axis(MFJOLT_AXIS_LIMITED, -0.5f, 0.0f);
	joint[cRope].flags = MFJOLT_JOINT_LENGTH;
	joint[cRope].frame2.position = { 0, 0, 0 };
	joint[cRope].linear[0] = Axis(MFJOLT_AXIS_LIMITED, 0.0f, 1.5f);
	joint[cCone].flags = MFJOLT_JOINT_CONE;
	joint[cCone].frame1.rotation = joint[cCone].frame2.rotation = { 0, 0, 0.70710678f, 0.70710678f }; // X points up
	joint[cCone].angular[0] = Axis(MFJOLT_AXIS_LIMITED, -0.1f, 0.1f);
	joint[cCone].angular[1] = Axis(MFJOLT_AXIS_LIMITED, 0.0f, 0.1f);
	for (mfjolt_joint_axis &axis : joint[cWeld].angular)
		axis = Axis(MFJOLT_AXIS_LOCKED);
	joint[cSix].frame2.position = { 0, 0, 0 };
	joint[cSix].linear[0] = Axis(MFJOLT_AXIS_LIMITED, 0.0f, 0.4f);
	joint[cSix].linear[1] = Axis(MFJOLT_AXIS_SPRING);
	joint[cSix].linear[1].spring_frequency = 1.0f;
	joint[cSix].linear[1].spring_damping = 1.0f;
	joint[cSix].linear[0].flags |= MFJOLT_AXIS_MOTOR;
	joint[cSix].linear[0].motor_velocity = 1.0f;
	joint[cSix].linear[0].motor_max = 100.0f;
	for (int i = 0; i < 3; ++i)
		joint[cSix].angular[i] = Axis(i == 1 ? MFJOLT_AXIS_LIMITED : MFJOLT_AXIS_LOCKED, -0.1f, 0.1f);
	for (int i = 0; i < cPull; ++i)
	{
		joints[i] = mfjolt_joint_add(world, &joint[i]);
		CHECK(joints[i] != nullptr);
	}

	joints[cPull] = mfjolt_pull_add(world, MFJOLT_NO_BODY, ids[cPull]);
	CHECK(joints[cPull] != nullptr);
	mfjolt_pull pull = {};
	pull.target = { { 3.0f * float(cPull), 1, 0 }, { 0.70710678f, 0, 0, 0.70710678f } };
	pull.angular_frequency = pull.linear_frequency = 5.0f;
	pull.angular_damping = pull.linear_damping = 1.0f;
	pull.max_torque = 100.0f;
	pull.max_force = 1000.0f;
	mfjolt_pulls_set(&joints[cPull], &pull, 1);

	mfjolt_pose poses[cCount];
	float swing = 0.0f;
	for (int i = 0; i < 600; ++i)
	{
		Step(world, workers);
		mfjolt_read_poses(world, ids, poses, cCount);
		swing = std::max(swing, std::fabs(poses[cPin].position.z));
		const mfjolt_real3 &pin = poses[cPin].position;
		CHECK(std::fabs(std::sqrt(pin.x * pin.x + pin.y * pin.y + pin.z * pin.z) - 1.0f) < 0.01f);
		const mfjolt_real3 &rope = poses[cRope].position;
		CHECK(std::sqrt((rope.x - 3.0f * cRope) * (rope.x - 3.0f * cRope) + rope.y * rope.y + rope.z * rope.z) < 1.51f);
		CHECK(std::fabs(poses[cCone].position.z) < 0.101f);
	}

	CHECK(swing > 0.25f); // 1 m/s takes it 0.32 m out
	CHECK(std::fabs(2.0f * std::asin(poses[cHinge].rotation.x) + 0.2f) < 0.01f);
	CHECK(std::fabs(poses[cSlider].position.y + 1.5f) < 0.01f && std::fabs(poses[cSlider].rotation.w - 1.0f) < 1.0e-4f);
	CHECK(std::fabs(poses[cWeld].position.z) < 0.01f && std::fabs(poses[cWeld].position.y + 1.0f) < 0.01f);
	CHECK(std::fabs(poses[cSix].position.x - 3.0f * cSix - 0.4f) < 0.02f);
	CHECK(std::fabs(poses[cSix].position.y + 9.81f / 39.48f) < 0.02f); // g over omega squared
	CHECK(std::fabs(poses[cPull].position.y - 1.0f) < 0.02f && std::fabs(poses[cPull].rotation.x - 0.7071f) < 0.01f);
	mfjolt_joint_load loads[cCount];
	mfjolt_joints_read(joints, loads, cCount);
	CHECK(std::fabs(loads[cWeld].linear_impulse * 60.0f - 2.0f * 9.81f) < 0.2f);
	const uint64_t hash = mfjolt_state_hash(world);

	// Off, it falls; gone, it goes on falling.
	mfjolt_joint_set_enabled(joints[cWeld], 0);
	pull.max_force = 0.0f;
	mfjolt_pulls_set(&joints[cPull], &pull, 1);
	for (int i = 0; i < 30; ++i)
		Step(world, workers);
	mfjolt_read_poses(world, ids, poses, cCount);
	CHECK(poses[cWeld].position.y < -1.5f && poses[cPull].position.y < 0.5f);
	joint[cSlider].linear[1].lower = -1.0f;
	mfjolt_joint_set(joints[cSlider], joint[cSlider].linear, joint[cSlider].angular);
	for (int i = 0; i < 60; ++i)
		Step(world, workers);
	mfjolt_read_poses(world, ids, poses, cCount);
	CHECK(std::fabs(poses[cSlider].position.y + 2.0f) < 0.01f);

	joint[cPin].body2 = MFJOLT_NO_BODY;
	CHECK(mfjolt_joint_add(world, &joint[cPin]) == nullptr);
	joint[cPin].body2 = ids[0];
	joint[cPin].linear[0].motor_velocity = NAN;
	CHECK(mfjolt_joint_add(world, &joint[cPin]) == nullptr);
	for (mfjolt_joint *each : joints)
		mfjolt_joint_remove(world, each);
	mfjolt_bodies_remove(world, ids, cCount);
	Step(world, 0);
	mfjolt_shape_release(box);
	mfjolt_world_destroy(world);
	return hash;
}

void Mistakes()
{
	CHECK(Box(0, 1, 1, 0) == nullptr && std::strlen(mfjolt_last_error()) > 0);
	CHECK(mfjolt_shape_sphere(-1.0f) == nullptr);
	const mfjolt_float3 corner = { 0, 0, 0 };
	const uint32_t outside[] = { 0, 1, 2 };
	CHECK(mfjolt_shape_mesh(&corner, 1, outside, 3) == nullptr);
	mfjolt_world *world = World();
	mfjolt_body_desc none = Body(nullptr, { 0, 0, 0 }, MFJOLT_DYNAMIC);
	uint32_t id = 0;
	CHECK(mfjolt_bodies_add(world, &none, 1, &id) == MFJOLT_ERROR_ARGUMENT);
	mfjolt_shape *ball = mfjolt_shape_sphere(0.5f);
	std::vector<mfjolt_body_desc> many(5000, Body(ball, { 0, 0, 0 }, MFJOLT_DYNAMIC));
	std::vector<uint32_t> ids(many.size());
	CHECK(mfjolt_bodies_add(world, many.data(), uint32_t(many.size()), ids.data()) == MFJOLT_ERROR_FULL);
	CHECK(mfjolt_body_count(world) == 0);
	const mfjolt_float3 origin = { 0, 0, 0 }, one = { 1, 1, 1 };
	std::vector<float> flat(64 * 64, 1.0f);
	mfjolt_shape *field = mfjolt_shape_height_field(flat.data(), 64, &origin, &one);
	CHECK(field != nullptr);
	mfjolt_body_desc moving = Body(field, { 0, 0, 0 }, MFJOLT_DYNAMIC);
	CHECK(mfjolt_bodies_add(world, &moving, 1, &id) == MFJOLT_ERROR_ARGUMENT);
	moving.motion = MFJOLT_STATIC;
	CHECK(mfjolt_bodies_add(world, &moving, 1, &id) == MFJOLT_OK);
	mfjolt_shape_release(field);
	mfjolt_shape_release(ball);
	mfjolt_world_destroy(world);
}
} // namespace

int main()
{
	CHECK(mfjolt_abi_version() == MFJOLT_ABI_VERSION);
	CHECK(mfjolt_library_version() == (5u << 16 | 7u << 8));
	Mistakes();
	const uint64_t before = mfjolt_allocated_bytes();
	const uint64_t alone = Pile(0);
	CHECK(Pile(0) == alone);
	CHECK(Pile(3) == alone);
	Layers();
	Queries();
	Changes();
	Hits();
	const uint64_t joined = Joints(0);
	CHECK(Joints(3) == joined);
	CHECK(mfjolt_allocated_bytes() <= before + 65536); // nothing is left behind
	CHECK(alone == 0x871e538ed885068aull); // the same on every platform and compiler; another version of Jolt may change it
	CHECK(joined == 0xf79f029d2a7f205aull);
	std::printf("mfjolt %u.%u: %016llx %016llx\n", mfjolt_library_version() >> 16, mfjolt_library_version() >> 8 & 255u, static_cast<unsigned long long>(alone),
		static_cast<unsigned long long>(joined));
	return 0;
}
