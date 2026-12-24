# mfjolt: Jolt Physics 5.7 (external/JoltPhysics, MIT) for the engine's 3D physics, compiled static and hidden, as ONE shared library:
#   Windows: mfjolt.dll   Linux: libmfjolt.so   macOS: libmfjolt.dylib
# Only `mfjolt_*` is exported. Public header: include/mfjolt.h. Design: docs/proposals/jolt-physics.md, ADR 0341.
#
# The build is deterministic across platforms (JPH_CROSS_PLATFORM_DETERMINISTIC): the same steps give the same bits on macOS, Windows and Linux.
# x64 needs SSE4.2 and no more. -DMF_JOLT_ASSERTS=ON turns Jolt's asserts on, for finding a bug.
cmake_minimum_required(VERSION 3.25)

project(mfjolt VERSION 0.3 LANGUAGES C CXX)

if(PROJECT_IS_TOP_LEVEL)
	include(CTest)
endif()

option(MF_NATIVES_WERROR "Treat warnings in our own (non third-party) native code as errors" ON)
option(MF_JOLT_ASSERTS "Build Jolt with its asserts" OFF)

set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_C_VISIBILITY_PRESET hidden)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>") # static CRT (/MT)

set(PHYSICS_REPO_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/external/JoltPhysics")
if(NOT EXISTS "${PHYSICS_REPO_ROOT}/Jolt/Jolt.h")
	message(FATAL_ERROR "Jolt is missing: git submodule update --init Native/Jolt/external/JoltPhysics")
endif()

# Jolt's own list of sources, not its Build/CMakeLists.txt, which sets flags for the whole tree.
file(GLOB_RECURSE JOLT_SOURCES CONFIGURE_DEPENDS "${PHYSICS_REPO_ROOT}/Jolt/*.cpp")
list(FILTER JOLT_SOURCES EXCLUDE REGEX "/Jolt/(Compute/(DX12|VK|MTL|CPU)|Shaders|Renderer|ObjectStream/ObjectStream(Text|Binary))")

# One change to Jolt, in a copy: the solver takes small islands in batches (shim/island_batch.h, ADR 0404). The build stops when a new version of Jolt
# no longer has the lines that it replaces.
set(PHYSICS_SYSTEM "${PHYSICS_REPO_ROOT}/Jolt/Physics/PhysicsSystem.cpp")
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${PHYSICS_SYSTEM}")
file(READ "${PHYSICS_SYSTEM}" PHYSICS_SYSTEM_TEXT)
function(replace_in_physics_system OLD NEW COUNT)
	string(REPLACE "${OLD}" "" WITHOUT "${PHYSICS_SYSTEM_TEXT}")
	string(LENGTH "${PHYSICS_SYSTEM_TEXT}" LENGTH_BEFORE)
	string(LENGTH "${WITHOUT}" LENGTH_WITHOUT)
	string(LENGTH "${OLD}" LENGTH_OLD)
	math(EXPR FOUND "(${LENGTH_BEFORE} - ${LENGTH_WITHOUT}) / ${LENGTH_OLD}")
	if(NOT FOUND EQUAL COUNT)
		message(FATAL_ERROR "Jolt's PhysicsSystem.cpp has '${OLD}' ${FOUND} times, not ${COUNT}: see shim/island_batch.h")
	endif()
	string(REPLACE "${OLD}" "${NEW}" CHANGED "${PHYSICS_SYSTEM_TEXT}")
	set(PHYSICS_SYSTEM_TEXT "${CHANGED}" PARENT_SCOPE)
endfunction()
replace_in_physics_system("#include <Jolt/Physics/PhysicsSystem.h>" "#include <Jolt/Physics/PhysicsSystem.h>\n#include \"island_batch.h\"" 1)
replace_in_physics_system("bool check_islands = true, check_split_islands" "mfjolt::IslandBatch islands;\n\tbool check_islands = true, check_split_islands" 2)
foreach(KIND Velocity Position)
	replace_in_physics_system("ioStep->mSolve${KIND}ConstraintsNextIsland++" "islands.Next(ioStep->mSolve${KIND}ConstraintsNextIsland, mIslandBuilder)" 1)
endforeach()
set(PHYSICS_SYSTEM_CHANGED "${CMAKE_CURRENT_BINARY_DIR}/PhysicsSystem.cpp")
file(CONFIGURE OUTPUT "${PHYSICS_SYSTEM_CHANGED}" CONTENT "${PHYSICS_SYSTEM_TEXT}" @ONLY)
list(REMOVE_ITEM JOLT_SOURCES "${PHYSICS_SYSTEM}")

add_library(mfjolt_jolt STATIC ${JOLT_SOURCES} "${PHYSICS_SYSTEM_CHANGED}")
target_include_directories(mfjolt_jolt SYSTEM PUBLIC "${PHYSICS_REPO_ROOT}") # SYSTEM: our -Werror flags do not apply to its headers
target_include_directories(mfjolt_jolt PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/shim")
target_compile_features(mfjolt_jolt PUBLIC cxx_std_17)
set_target_properties(mfjolt_jolt PROPERTIES CXX_EXTENSIONS OFF)
target_compile_definitions(mfjolt_jolt PUBLIC JPH_CROSS_PLATFORM_DETERMINISTIC JPH_OBJECT_LAYER_BITS=32 $<$<BOOL:${MF_JOLT_ASSERTS}>:JPH_ENABLE_ASSERTS>)
if(MSVC)
	target_compile_options(mfjolt_jolt PUBLIC /fp:precise /GR- PRIVATE /w /Gy /Oi)
	target_compile_definitions(mfjolt_jolt PUBLIC JPH_USE_SSE4_1 JPH_USE_SSE4_2) # MSVC has no switch for them
else()
	target_compile_options(mfjolt_jolt PUBLIC -ffp-contract=off -fno-rtti -fno-exceptions PRIVATE -w)
	if(APPLE)
		target_compile_options(mfjolt_jolt PUBLIC "SHELL:-Xarch_x86_64 -msse4.2" "SHELL:-Xarch_x86_64 -mpopcnt" -faligned-allocation)
	elseif(CMAKE_SYSTEM_PROCESSOR MATCHES "^(x86_64|AMD64)$")
		target_compile_options(mfjolt_jolt PUBLIC -msse4.2 -mpopcnt)
	endif()
	find_package(Threads REQUIRED)
	target_link_libraries(mfjolt_jolt PUBLIC Threads::Threads)
endif()

add_library(mfjolt SHARED include/mfjolt.h shim/job_system.h shim/job_system.cpp shim/joints.h shim/joints.cpp shim/mfjolt.cpp shim/queries.cpp shim/world.h shim/world.cpp)
target_include_directories(mfjolt PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include")
target_compile_definitions(mfjolt PRIVATE MFJOLT_BUILDING)
target_link_libraries(mfjolt PRIVATE mfjolt_jolt)
set_target_properties(mfjolt PROPERTIES OUTPUT_NAME mfjolt CXX_EXTENSIONS OFF INSTALL_NAME_DIR "@rpath")
if(MSVC)
	target_compile_options(mfjolt PRIVATE /W4 /permissive- /wd4324 $<$<BOOL:${MF_NATIVES_WERROR}>:/WX>) # 4324: padded for a cache line, as asked
else()
	target_compile_options(mfjolt PRIVATE $<$<COMPILE_LANGUAGE:CXX>:-Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wsign-conversion>
		$<$<BOOL:${MF_NATIVES_WERROR}>:-Werror>)
endif()
if(APPLE)
	target_link_options(mfjolt PRIVATE "LINKER:-exported_symbols_list,${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.macos.txt")
	set_property(TARGET mfjolt APPEND PROPERTY LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.macos.txt")
elseif(UNIX)
	target_link_options(mfjolt PRIVATE "LINKER:--version-script=${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.linux.map"
		"LINKER:--exclude-libs,ALL" "LINKER:--gc-sections" -static-libstdc++ -static-libgcc)
	set_property(TARGET mfjolt APPEND PROPERTY LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.linux.map")
endif()

if(BUILD_TESTING)
	add_executable(mfjolt_smoke tests/smoke.cpp)
	target_compile_features(mfjolt_smoke PRIVATE cxx_std_17)
	target_link_libraries(mfjolt_smoke PRIVATE mfjolt)
	if(UNIX)
		target_link_libraries(mfjolt_smoke PRIVATE Threads::Threads)
	endif()
	add_test(NAME mfjolt_smoke COMMAND mfjolt_smoke)
endif()
