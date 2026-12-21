// Depth and velocity of batched Label3D glyphs (Text3DRenderer, before TAA resolves): Text3D.vk.vert with the same clip
// position, writing this frame's unjittered and last frame's clip positions instead of the world position
// (Text3DVelocity.vk.frag reads them).
#define TEXT3D_VELOCITY 1
#include "Text3D.vk.vert.slang"
