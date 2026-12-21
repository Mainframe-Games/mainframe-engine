# mfbcn: GPU block compression (BC1/BC3/BC4/BC5/BC7 encode and decode) through bc7enc_rdo (external/bc7enc_rdo, MIT or
# Unlicense: the portable bc7enc, rgbcx and bc7decomp only; its Apache-2.0 bc7e.ispc is not built), compiled static and
# hidden, as ONE shared library:
#   Windows: mfbcn.dll   Linux: libmfbcn.so   macOS: libmfbcn.dylib
# Only `mfbcn_*` is exported. Public header: include/mfbcn.h. Design: docs/design/natives.md, ADR 0301.
cmake_minimum_required(VERSION 3.25)

project(mfbcn VERSION 1.0 LANGUAGES C CXX)

if(PROJECT_IS_TOP_LEVEL)
	include(CTest)
endif()

option(MF_NATIVES_WERROR "Treat warnings in our own (non third-party) native code as errors" ON)

set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_C_VISIBILITY_PRESET hidden)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>") # static CRT (/MT)

set(BC7ENC "${CMAKE_CURRENT_SOURCE_DIR}/external/bc7enc_rdo")
if(NOT EXISTS "${BC7ENC}/bc7enc.h")
	message(FATAL_ERROR "bc7enc_rdo is missing: git submodule update --init Native/Bcn/external/bc7enc_rdo")
endif()

add_library(mfbcn_bc7enc STATIC
	${BC7ENC}/bc7enc.cpp
	${BC7ENC}/bc7decomp.cpp
	${BC7ENC}/rgbcx.cpp
)
# SYSTEM: our -Werror flags do not apply to bc7enc_rdo's headers.
target_include_directories(mfbcn_bc7enc SYSTEM PUBLIC "${BC7ENC}")
target_compile_features(mfbcn_bc7enc PRIVATE cxx_std_11)
if(MSVC)
	target_compile_options(mfbcn_bc7enc PRIVATE /w)
else()
	target_compile_options(mfbcn_bc7enc PRIVATE -w)
endif()

add_library(mfbcn SHARED include/mfbcn.h shim/mfbcn.cpp)
target_include_directories(mfbcn PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include")
target_compile_definitions(mfbcn PRIVATE MFBCN_BUILDING)
target_compile_features(mfbcn PRIVATE cxx_std_17)
target_link_libraries(mfbcn PRIVATE mfbcn_bc7enc)
set_target_properties(mfbcn PROPERTIES OUTPUT_NAME mfbcn CXX_EXTENSIONS OFF INSTALL_NAME_DIR "@rpath")
if(MSVC)
	target_compile_options(mfbcn PRIVATE /W4 /permissive- $<$<BOOL:${MF_NATIVES_WERROR}>:/WX>)
else()
	target_compile_options(mfbcn PRIVATE -Wall -Wextra -Wpedantic -Wshadow -Wconversion -Wsign-conversion
		$<$<BOOL:${MF_NATIVES_WERROR}>:-Werror>)
endif()
if(APPLE)
	target_link_options(mfbcn PRIVATE "LINKER:-exported_symbols_list,${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.macos.txt")
	set_property(TARGET mfbcn APPEND PROPERTY LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.macos.txt")
elseif(UNIX)
	target_link_options(mfbcn PRIVATE "LINKER:--version-script=${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.linux.map"
		"LINKER:--exclude-libs,ALL" -static-libstdc++ -static-libgcc)
	set_property(TARGET mfbcn APPEND PROPERTY LINK_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/shim/exports.linux.map")
endif()

if(BUILD_TESTING)
	add_executable(mfbcn_smoke tests/smoke.c)
	target_link_libraries(mfbcn_smoke PRIVATE mfbcn)
	if(UNIX AND NOT APPLE)
		target_link_libraries(mfbcn_smoke PRIVATE m)
	endif()
	add_test(NAME mfbcn_smoke COMMAND mfbcn_smoke)
endif()
