// Constants and GLSL-style helpers game shaders share (ADR 0237), re-exported by mainframe.spatial and mainframe.canvas.
module mainframe_math;

/// pi.
public static const float PI = 3.1415926535897932384626433833;

/// 2 pi.
public static const float TAU = 6.2831853071795864769252867666;

/// Euler's number.
public static const float E = 2.7182818284590452353602874714;

/// The depth of the near plane in the depth buffer (ADR 0288: reversed depth, the far plane is DEPTH_FAR).
public static const float DEPTH_NEAR = 1.0;

/// The depth of the far plane, and what a pixel nothing was drawn on holds.
public static const float DEPTH_FAR = 0.0;

/// Linear view depth (positive, in metres) of a depth-buffer value such as fragCoord.z, through the camera's projection
/// (projectionMatrix): compare distances with this rather than raw depth values.
public float linearDepth(float depth, float4x4 projection)
{
    return -(projection[3][2] - depth * projection[3][3]) / (depth * projection[2][3] - projection[2][2]);
}

/// A tangent-space normal from a normal-map texel: x and y from red and green, z rebuilt as sqrt(1 - x² - y²), so
/// block-compressed (BC5, red and green only) and RGBA8 normal maps read the same.
public float3 unpackNormal(float4 t)
{
    float2 xy = t.rg * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

/// GLSL's mod: x - y * floor(x / y) (Slang's fmod rounds towards zero instead).
public T mod<T : __BuiltinFloatingPointType>(T x, T y)
{
    return x - y * floor(x / y);
}

/// GLSL's mod, per component.
public vector<T, N> mod<T : __BuiltinFloatingPointType, let N : int>(vector<T, N> x, vector<T, N> y)
{
    return x - y * floor(x / y);
}

/// GLSL's mod by a scalar, per component.
public vector<T, N> mod<T : __BuiltinFloatingPointType, let N : int>(vector<T, N> x, T y)
{
    return x - y * floor(x / y);
}
