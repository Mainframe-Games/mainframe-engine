/* mfbcn_smoke: the ABI version, BC1/BC3/BC4/BC5/BC7 encode then decode of a gradient within a PSNR floor, edge blocks of
 * sizes that are not multiples of 4, row ranges, and argument errors. */
#include "mfbcn.h"

#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int failures = 0;

#define CHECK(cond, ...)                                                                                              \
	do                                                                                                                 \
	{                                                                                                                  \
		if (!(cond))                                                                                                   \
		{                                                                                                              \
			printf("FAIL %s:%d: ", __FILE__, __LINE__);                                                                \
			printf(__VA_ARGS__);                                                                                       \
			printf("\n");                                                                                              \
			failures++;                                                                                                \
		}                                                                                                              \
	} while (0)

static double Psnr(const unsigned char *a, const unsigned char *b, size_t texels, unsigned channels)
{
	double sum = 0.0;
	for (size_t i = 0; i < texels; ++i)
		for (unsigned c = 0; c < channels; ++c)
		{
			const double d = (double)a[i * 4 + c] - (double)b[i * 4 + c];
			sum += d * d;
		}
	const double mse = sum / (double)(texels * channels);
	return mse <= 0.0 ? 99.0 : 10.0 * log10(255.0 * 255.0 / mse);
}

static size_t LevelBytes(unsigned format, unsigned w, unsigned h)
{
	return (size_t)((w + 3) / 4) * ((h + 3) / 4) * mfbcn_block_bytes(format);
}

static void RoundTrip(unsigned format, unsigned channels, double floor, unsigned w, unsigned h)
{
	unsigned char *src = malloc((size_t)w * h * 4);
	unsigned char *out = malloc((size_t)w * h * 4);
	const size_t size = LevelBytes(format, w, h);
	unsigned char *blocks = malloc(size);
	/* Ramps over the image; a 1-texel side divides by 1 (x86 traps on integer division by zero, ARM returns 0). */
	const unsigned dx = w > 1 ? w - 1 : 1, dy = h > 1 ? h - 1 : 1, dxy = w + h > 2 ? w + h - 2 : 1;
	for (unsigned y = 0; y < h; ++y)
		for (unsigned x = 0; x < w; ++x)
		{
			unsigned char *p = src + ((size_t)y * w + x) * 4;
			p[0] = (unsigned char)(x * 255 / dx);
			p[1] = (unsigned char)(y * 255 / dy);
			p[2] = (unsigned char)((x + y) * 255 / dxy);
			p[3] = format == MFBCN_BC3 || format == MFBCN_BC7 ? (unsigned char)(255 - x * 255 / dx) : 255;
		}

	const unsigned rows = (h + 3) / 4;
	/* Two row ranges, as two threads would. */
	CHECK(mfbcn_encode(format, src, w, h, blocks, size, 0, rows / 2, 1, MFBCN_PERCEPTUAL) == MFBCN_OK, "encode BC%u (first half)", format);
	CHECK(mfbcn_encode(format, src, w, h, blocks, size, rows / 2, rows - rows / 2, 1, MFBCN_PERCEPTUAL) == MFBCN_OK, "encode BC%u (second half)", format);
	memset(out, 0x5a, (size_t)w * h * 4);
	CHECK(mfbcn_decode(format, blocks, size, w, h, out, 0, rows) == MFBCN_OK, "decode BC%u", format);
	const double psnr = Psnr(src, out, (size_t)w * h, channels);
	printf("BC%u %ux%u: %.2f dB\n", format, w, h, psnr);
	CHECK(psnr >= floor, "BC%u %ux%u PSNR %.2f below %.2f", format, w, h, psnr, floor);
	if (format == MFBCN_BC4)
		CHECK(out[1] == 0 && out[2] == 0 && out[3] == 255, "BC4 decodes as (r, 0, 0, 255)");
	if (format == MFBCN_BC5)
		CHECK(out[2] == 0 && out[3] == 255, "BC5 decodes as (r, g, 0, 255)");
	free(src);
	free(out);
	free(blocks);
}

int main(void)
{
	CHECK(mfbcn_abi_version() == MFBCN_ABI_VERSION, "abi version %u", mfbcn_abi_version());
	CHECK(mfbcn_block_bytes(MFBCN_BC1) == 8 && mfbcn_block_bytes(MFBCN_BC4) == 8, "8-byte blocks");
	CHECK(mfbcn_block_bytes(MFBCN_BC3) == 16 && mfbcn_block_bytes(MFBCN_BC5) == 16 && mfbcn_block_bytes(MFBCN_BC7) == 16,
		"16-byte blocks");
	CHECK(mfbcn_block_bytes(2) == 0 && mfbcn_block_bytes(6) == 0, "unknown formats");

	RoundTrip(MFBCN_BC7, 4, 38.0, 64, 64);
	RoundTrip(MFBCN_BC7, 4, 34.0, 30, 18); /* edge blocks: a steeper gradient */
	RoundTrip(MFBCN_BC5, 2, 40.0, 64, 64);
	RoundTrip(MFBCN_BC4, 1, 40.0, 64, 64);
	RoundTrip(MFBCN_BC1, 3, 30.0, 64, 64);
	RoundTrip(MFBCN_BC3, 4, 30.0, 64, 64);
	RoundTrip(MFBCN_BC7, 4, 40.0, 1, 1);

	unsigned char px[16 * 4] = {0};
	unsigned char block[16];
	CHECK(mfbcn_encode(MFBCN_BC7, NULL, 4, 4, block, 16, 0, 1, 0, 0) == MFBCN_ERROR_ARGUMENT, "null pixels");
	CHECK(mfbcn_encode(MFBCN_BC7, px, 4, 4, NULL, 16, 0, 1, 0, 0) == MFBCN_ERROR_ARGUMENT, "null blocks");
	CHECK(mfbcn_encode(MFBCN_BC7, px, 0, 4, block, 16, 0, 1, 0, 0) == MFBCN_ERROR_ARGUMENT, "zero width");
	CHECK(mfbcn_encode(6, px, 4, 4, block, 16, 0, 1, 0, 0) == MFBCN_ERROR_ARGUMENT, "unknown format");
	CHECK(mfbcn_encode(MFBCN_BC7, px, 4, 4, block, 16, 1, 1, 0, 0) == MFBCN_ERROR_ARGUMENT, "rows past the image");
	CHECK(mfbcn_encode(MFBCN_BC7, px, 4, 4, block, 15, 0, 1, 0, 0) == MFBCN_ERROR_SIZE, "short block buffer");
	CHECK(mfbcn_decode(MFBCN_BC7, block, 15, 4, 4, px, 0, 1) == MFBCN_ERROR_SIZE, "short decode buffer");

	if (failures == 0)
		printf("mfbcn_smoke: ok\n");
	return failures == 0 ? 0 : 1;
}
