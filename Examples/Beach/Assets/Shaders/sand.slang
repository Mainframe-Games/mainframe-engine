module sand;
// The sand that moves. The bed under the water is coarse, one height a cell, and waves carry it. On the piece of it where one walks lies a
// finer layer of tracks: millimetres to centimetres that are added to the bed when it is drawn (Sand.cs).

public struct SandPush
{
    public int cells;           // of the bed, along each side
    public float cellSize;      // metres
    public float elapsed;       // seconds since the last frame
    public float transport;     // how many times faster than in nature the water carries sand
    public float2 tracksCorner; // metres: the corner of the tracks at -x and -z
    public float trackSize;     // metres of a cell of the tracks
    public int tracks;          // cells of the tracks along each side
    public int pressers;        // bodies that press on the sand
    public float seaBand;       // metres at the side of the sea in which the bed stays as it is
};

/// Height that slides from the higher of two places to the lower in one pass, where the slope between them is steeper than `steepest`.
public float slide(float higher, float lower, float apart, float steepest)
{
    float over = higher - lower;
    return 0.2 * sign(over) * max(abs(over) - steepest * apart, 0.0);
}
