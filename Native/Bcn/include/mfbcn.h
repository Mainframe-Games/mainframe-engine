/*
 * mfbcn: a flat C ABI over bc7enc_rdo (https://github.com/richgel999/bc7enc_rdo, MIT or Unlicense; the portable
 * bc7enc, rgbcx and bc7decomp only, not the Apache-2.0 bc7e.ispc) for the engine's GPU block compression. Part of
 * Mainframe Engine (docs/export/natives.md, docs/assets/texture-compression.md, ADR 0301).
 *
 * Images are tightly packed RGBA8, `width` x `height` texels, rows top to bottom. Blocks are 4x4 texels, stored row of
 * blocks after row of blocks: ceil(width / 4) blocks per row, ceil(height / 4) rows. BC1 and BC4 blocks are 8 bytes,
 * BC3, BC5 and BC7 blocks 16. Edge blocks of a size that is not a multiple of 4 repeat the edge texels.
 *
 * Encode and decode work on a range of block rows so callers can split one image across threads; every function is
 * thread-safe (the encoders' tables are built once, on first use, under a lock).
 */
#ifndef MFBCN_H
#define MFBCN_H

#include <stddef.h>
#include <stdint.h>

#ifdef _WIN32
#  ifdef MFBCN_BUILDING
#    define MFBCN_API __declspec(dllexport)
#  else
#    define MFBCN_API __declspec(dllimport)
#  endif
#else
#  define MFBCN_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* ABI version: major << 16 | minor. */
#define MFBCN_ABI_VERSION ((1 << 16) | 0)

MFBCN_API uint32_t mfbcn_abi_version(void);

/* Block formats (the BCn number). */
#define MFBCN_BC1 1u /* RGB, 1-bit alpha ignored: 8 bytes */
#define MFBCN_BC3 3u /* RGBA: 16 bytes */
#define MFBCN_BC4 4u /* R: 8 bytes */
#define MFBCN_BC5 5u /* RG: 16 bytes */
#define MFBCN_BC7 7u /* RGBA: 16 bytes */

/* Encode flags. */
#define MFBCN_PERCEPTUAL (1u << 0) /* BC7: weigh the error in YCbCr (colour); off for data (normals, masks) */
#define MFBCN_ALPHA_TEST (1u << 1) /* BC7: weigh alpha 64x, for cut-out textures whose alpha decides coverage */

/* Results. */
#define MFBCN_OK 0
#define MFBCN_ERROR_ARGUMENT (-1) /* null pointer, zero size, unknown format or a block range outside the image */
#define MFBCN_ERROR_SIZE (-2)     /* a buffer too small for the image */

/* Bytes of one block of `format` (8 or 16), 0 for an unknown format. */
MFBCN_API uint32_t mfbcn_block_bytes(uint32_t format);

/*
 * Encodes block rows [first_block_row, first_block_row + block_row_count) of a `width` x `height` RGBA8 image into
 * `blocks` (the whole level: `blocks_size` must hold every block of the image; only the rows asked for are written).
 * `quality` 0 (fastest) to 4 (best): BC7's uber level, BC1/BC3's level 0..18 scaled. BC4 reads red, BC5 red and green.
 */
MFBCN_API int32_t mfbcn_encode(uint32_t format, const uint8_t *rgba, uint32_t width, uint32_t height,
	uint8_t *blocks, size_t blocks_size, uint32_t first_block_row, uint32_t block_row_count, uint32_t quality,
	uint32_t flags);

/*
 * Decodes block rows of `blocks` (a whole `width` x `height` level of `format`) into `rgba` (width * height * 4 bytes),
 * as a GPU samples them: BC4 gives (r, 0, 0, 255), BC5 (r, g, 0, 255), BC1 alpha 255.
 */
MFBCN_API int32_t mfbcn_decode(uint32_t format, const uint8_t *blocks, size_t blocks_size, uint32_t width,
	uint32_t height, uint8_t *rgba, uint32_t first_block_row, uint32_t block_row_count);

#ifdef __cplusplus
}
#endif

#endif
