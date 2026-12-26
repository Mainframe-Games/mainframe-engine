module shallow_water;
// Shallow water on a staggered grid: the depth is a cell's, the speeds are those through its edges. A column of the state is
//   x  depth in metres, never below 0
//   y  speed in m/s through the edge towards x + 1
//   z  speed in m/s through the edge towards z + 1
//   w  foam, 0 to 1
// The outer edge of the grid is a wall; at the sea's side a band before it is steered to the waves of the open sea. A step is water_flow (new speeds), then water_depth (new depths from them).
// The scheme follows Stelling and Duinmeijer, "A staggered conservative scheme for every Froude number in rapidly varied
// shallow water flows" (2003), with the speeds solved for implicitly, so that no speed can grow by the advection or the friction.

public static const float GRAVITY = 9.81;

/// Water shallower than this stays where it is, in metres.
public static const float MIN_FLOW_DEPTH = 1e-4;

public struct WaterPush
{
    public int cells;      // along each side
    public float cellSize; // metres
    public float step;     // seconds
    public float manning;  // the roughness of the bed, s/m^(1/3); 0 for none
    public float seaBand;  // metres from the edge at -x in which the water is steered to the waves; 0 for a wall there
    public float seaDepth; // metres
    public float foamLife; // seconds until a third of it is left
    public float soaking;  // metres of water a second that sand above the still sea takes in
    public float4 waves[4];
};

/// A wave of the open sea is its wave vector (xy), its amplitude in metres (z) and its phase (w). Returns the height of all of
/// them above the still sea at `place`, metres from the middle of the patch (x), and the speed of the water under them (yz).
public float3 seaWaves(float4 waves[4], float seaDepth, float2 place)
{
    float3 sum = 0.0;
    for (int i = 0; i < 4; i++)
    {
        float number = length(waves[i].xy);
        if (number == 0.0)
            continue;
        float height = waves[i].z * sin(dot(waves[i].xy, place) + waves[i].w);
        float turns = sqrt(GRAVITY * number * tanh(number * seaDepth)); // radians a second
        sum += float3(height, waves[i].xy / number * (height * turns / (number * seaDepth)));
    }

    return sum;
}

public struct WaterGrid
{
    public StructuredBuffer<float4> water;
    public StructuredBuffer<float> bed;
    public int cells;

    public int index(int2 cell) { return cell.y * cells + cell.x; }

    public bool contains(int2 cell) { return all(cell >= 0) && all(cell < cells); }

    /// The depth of the water that flows over the edge from `cell` to `cell + along` at `speed`: what stands above the higher
    /// bed on the side it comes from.
    float flowDepth(int2 cell, int2 along, float speed)
    {
        int from = index(cell);
        int to = index(cell + along);
        int source = speed > 0.0 ? from : to;
        float depth = water[source].x;
        return clamp(depth + bed[source] - max(bed[from], bed[to]), 0.0, depth);
    }

    /// Square metres of water a second through each metre of the edge from `cell` to `cell + along`; 0 for the outer edge.
    public float flux(int2 cell, int2 along)
    {
        if (!contains(cell) || !contains(cell + along))
            return 0.0;
        float4 column = water[index(cell)];
        float speed = along.x != 0 ? column.y : column.z;
        return speed * flowDepth(cell, along, speed);
    }
};
