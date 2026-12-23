// The C ABI from outside: a pile falls on a mesh, on the caller alone and with workers, and both end in the same state.
#include "mfjolt.h"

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

	const mfjolt_ray rays[] = { { { 3, 5, 0 }, { 0, -10, 0 }, 2 }, { { 3, 5, 0 }, { 0, -10, 0 }, 4 }, { { -2, 5, 0 }, { 0, -10, 0 }, 3 } };
	mfjolt_ray_hit hits[3];
	mfjolt_cast_rays(world, rays, hits, 3);
	CHECK(hits[0].body == ids[0] && std::fabs(hits[0].fraction - 0.45f) < 1e-3f && std::fabs(hits[0].normal.y - 1.0f) < 1e-4f);
	CHECK(hits[1].body == MFJOLT_NO_BODY);
	CHECK(hits[2].body == ids[1]);
	mfjolt_shape_release(box);
	mfjolt_shape_release(ball);
	mfjolt_world_destroy(world);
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
	CHECK(mfjolt_allocated_bytes() <= before + 65536); // nothing is left behind
	CHECK(alone == 0x871e538ed885068aull); // the same on every platform and compiler; another version of Jolt may change it
	std::printf("mfjolt %u.%u: %016llx\n", mfjolt_library_version() >> 16, mfjolt_library_version() >> 8 & 255u, static_cast<unsigned long long>(alone));
	return 0;
}
