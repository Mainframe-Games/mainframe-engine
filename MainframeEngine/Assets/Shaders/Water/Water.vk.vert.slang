// WaterMaterial3D without scene textures, and WaterfallMaterial3D (include/water_vertex.slang).
#include "water_vertex.slang"

[shader("vertex")]
VsOut main(VsIn input)
{
    return waterVertex(input);
}
