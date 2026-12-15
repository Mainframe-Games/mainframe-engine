// mfbcn: the C ABI in include/mfbcn.h over bc7enc_rdo's portable encoders and decoders (external/bc7enc_rdo, compiled
// into this library).
#include "mfbcn.h"

#include "bc7decomp.h"
#include "bc7enc.h"
#include "rgbcx.h"

#include <cstring>
#include <mutex>

namespace
{
std::once_flag g_init;

void Init()
{
	std::call_once(g_init, [] {
		bc7enc_compress_block_init();
		rgbcx::init(rgbcx::bc1_approx_mode::cBC1Ideal);
	});
}

uint32_t BlocksAcross(uint32_t width) { return (width + 3u) / 4u; }
uint32_t BlocksDown(uint32_t height) { return (height + 3u) / 4u; }

// Copies the 4x4 texels at block (bx, by), repeating the last column and row past the image's edge.
void Gather(const uint8_t *rgba, uint32_t width, uint32_t height, uint32_t bx, uint32_t by, uint8_t out[64])
{
	for (uint32_t y = 0; y < 4; ++y)
	{
		uint32_t sy = by * 4u + y;
		if (sy >= height)
			sy = height - 1u;
		for (uint32_t x = 0; x < 4; ++x)
		{
			uint32_t sx = bx * 4u + x;
			if (sx >= width)
				sx = width - 1u;
			std::memcpy(out + (y * 4u + x) * 4u, rgba + (static_cast<size_t>(sy) * width + sx) * 4u, 4);
		}
	}
}

void Scatter(const uint8_t texels[64], uint32_t width, uint32_t height, uint32_t bx, uint32_t by, uint8_t *rgba)
{
	for (uint32_t y = 0; y < 4; ++y)
	{
		const uint32_t dy = by * 4u + y;
		if (dy >= height)
			break;
		for (uint32_t x = 0; x < 4; ++x)
		{
			const uint32_t dx = bx * 4u + x;
			if (dx >= width)
				break;
			std::memcpy(rgba + (static_cast<size_t>(dy) * width + dx) * 4u, texels + (y * 4u + x) * 4u, 4);
		}
	}
}

bool CheckRange(uint32_t format, const void *a, const void *b, uint32_t width, uint32_t height,
	uint32_t first_block_row, uint32_t block_row_count)
{
	const uint32_t bytes = mfbcn_block_bytes(format);
	if (bytes == 0 || a == nullptr || b == nullptr || width == 0 || height == 0 || width > 65536u || height > 65536u)
		return false;
	const uint32_t rows = BlocksDown(height);
	return first_block_row <= rows && block_row_count <= rows - first_block_row;
}

bool BlocksFit(uint32_t format, uint32_t width, uint32_t height, size_t blocks_size)
{
	return blocks_size >= static_cast<size_t>(BlocksAcross(width)) * BlocksDown(height) * mfbcn_block_bytes(format);
}
} // namespace

extern "C" {

MFBCN_API uint32_t mfbcn_abi_version(void)
{
	return MFBCN_ABI_VERSION;
}

MFBCN_API uint32_t mfbcn_block_bytes(uint32_t format)
{
	switch (format)
	{
	case MFBCN_BC1:
	case MFBCN_BC4:
		return 8;
	case MFBCN_BC3:
	case MFBCN_BC5:
	case MFBCN_BC7:
		return 16;
	default:
		return 0;
	}
}

MFBCN_API int32_t mfbcn_encode(uint32_t format, const uint8_t *rgba, uint32_t width, uint32_t height,
	uint8_t *blocks, size_t blocks_size, uint32_t first_block_row, uint32_t block_row_count, uint32_t quality,
	uint32_t flags)
{
	if (!CheckRange(format, rgba, blocks, width, height, first_block_row, block_row_count))
		return MFBCN_ERROR_ARGUMENT;
	if (!BlocksFit(format, width, height, blocks_size))
		return MFBCN_ERROR_SIZE;
	Init();

	if (quality > 4u)
		quality = 4u;
	bc7enc_compress_block_params bc7;
	bc7enc_compress_block_params_init(&bc7);
	bc7.m_uber_level = quality;
	if ((flags & MFBCN_PERCEPTUAL) == 0u)
		bc7enc_compress_block_params_init_linear_weights(&bc7);
	if ((flags & MFBCN_ALPHA_TEST) != 0u)
		bc7.m_weights[3] *= 64u; // otherwise colour noise wins mode 6's shared indices and alphas cross the cutoff
	const uint32_t bc1Level = quality * 4u + 2u; // 2..18 of rgbcx's 0..18

	const uint32_t bytes = mfbcn_block_bytes(format);
	const uint32_t across = BlocksAcross(width);
	uint8_t texels[64];
	for (uint32_t by = first_block_row; by < first_block_row + block_row_count; ++by)
	{
		for (uint32_t bx = 0; bx < across; ++bx)
		{
			Gather(rgba, width, height, bx, by, texels);
			uint8_t *dst = blocks + (static_cast<size_t>(by) * across + bx) * bytes;
			switch (format)
			{
			case MFBCN_BC1:
				rgbcx::encode_bc1(bc1Level, dst, texels, false, false);
				break;
			case MFBCN_BC3:
				rgbcx::encode_bc3_hq(bc1Level, dst, texels);
				break;
			case MFBCN_BC4: // the _hq search costs ~10x for ~0.5 dB: only at the top qualities
				if (quality >= 3u)
					rgbcx::encode_bc4_hq(dst, texels, 4);
				else
					rgbcx::encode_bc4(dst, texels, 4);
				break;
			case MFBCN_BC5:
				if (quality >= 3u)
					rgbcx::encode_bc5_hq(dst, texels, 0, 1, 4);
				else
					rgbcx::encode_bc5(dst, texels, 0, 1, 4);
				break;
			default:
				bc7enc_compress_block(dst, texels, &bc7);
				break;
			}
		}
	}
	return MFBCN_OK;
}

MFBCN_API int32_t mfbcn_decode(uint32_t format, const uint8_t *blocks, size_t blocks_size, uint32_t width,
	uint32_t height, uint8_t *rgba, uint32_t first_block_row, uint32_t block_row_count)
{
	if (!CheckRange(format, blocks, rgba, width, height, first_block_row, block_row_count))
		return MFBCN_ERROR_ARGUMENT;
	if (!BlocksFit(format, width, height, blocks_size))
		return MFBCN_ERROR_SIZE;
	Init();

	const uint32_t bytes = mfbcn_block_bytes(format);
	const uint32_t across = BlocksAcross(width);
	uint8_t texels[64];
	for (uint32_t by = first_block_row; by < first_block_row + block_row_count; ++by)
	{
		for (uint32_t bx = 0; bx < across; ++bx)
		{
			const uint8_t *src = blocks + (static_cast<size_t>(by) * across + bx) * bytes;
			switch (format)
			{
			case MFBCN_BC1:
				rgbcx::unpack_bc1(src, texels, true);
				break;
			case MFBCN_BC3:
				rgbcx::unpack_bc3(src, texels);
				break;
			case MFBCN_BC4:
				for (uint32_t i = 0; i < 16; ++i)
				{
					texels[i * 4u + 1u] = 0;
					texels[i * 4u + 2u] = 0;
					texels[i * 4u + 3u] = 255;
				}
				rgbcx::unpack_bc4(src, texels, 4);
				break;
			case MFBCN_BC5:
				for (uint32_t i = 0; i < 16; ++i)
				{
					texels[i * 4u + 2u] = 0;
					texels[i * 4u + 3u] = 255;
				}
				rgbcx::unpack_bc5(src, texels, 0, 1, 4);
				break;
			default:
				bc7decomp::unpack_bc7(src, reinterpret_cast<bc7decomp::color_rgba *>(texels));
				break;
			}
			Scatter(texels, width, height, bx, by, rgba);
		}
	}
	return MFBCN_OK;
}

} // extern "C"
