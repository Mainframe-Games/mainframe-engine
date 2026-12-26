namespace MainframeEngine;

/// <summary>
/// The square grid of heights that the steps of a <see cref="TerrainRecipe"/> work on, one after another. It is a little larger than the terrain it is for
/// (<see cref="TerrainStep.Apron"/>), so that a step that looks at its neighbours finds them there too.
/// </summary>
public sealed class TerrainField
{
    private readonly CancellationToken _cancel;

    internal TerrainField(int side, float spacing, float originX, float originZ, uint seed, CancellationToken cancel)
    {
        (Side, Spacing, OriginX, OriginZ, Seed, _cancel) = (side, spacing, originX, originZ, seed, cancel);
        Heights = new float[side * side];
        Ridges = new float[side * side];
    }

    /// <summary>Points along each side.</summary>
    public int Side { get; }

    /// <summary>Metres between two points.</summary>
    public float Spacing { get; }

    /// <summary>Where the first point is in the world of the recipe, in metres.</summary>
    public float OriginX { get; }

    /// <inheritdoc cref="OriginX"/>
    public float OriginZ { get; }

    /// <summary>A seed of its own for the step that runs: the recipe's, mixed with the step's place in the list.</summary>
    public uint Seed { get; internal set; }

    /// <summary>The heights in metres, row by row: the point (x, z) is at <c>z * Side + x</c>.</summary>
    public float[] Heights { get; internal set; }

    /// <summary>From −1 in the bottom of a gully to 1 on the crest between two, written by <see cref="GullyErosion"/>.</summary>
    public float[] Ridges { get; }

    /// <summary>How much soil was laid down, in metres, written by <see cref="HydraulicErosion"/> and <see cref="ThermalErosion"/>.</summary>
    public float[] Deposit => DepositOrNull ??= new float[Side * Side];

    /// <summary>How much land drains through each point, in square metres, written by <see cref="HydraulicErosion"/>.</summary>
    public float[] Flow => FlowOrNull ??= new float[Side * Side];

    /// <summary>How deep the water of the lakes is, in metres, written by <see cref="RiversAndLakes"/>. <see cref="Heights"/> is the ground under it.</summary>
    public float[] Water => WaterOrNull ??= new float[Side * Side];

    /// <summary>The courses of the rivers, from the first point of the field (not of the terrain), written by <see cref="RiversAndLakes"/>.</summary>
    public List<Curve3D> Rivers { get; } = [];

    /// <summary>The points that a river's channel was cut into.</summary>
    internal bool[] InRiver => InRiverOrNull ??= new bool[Side * Side];

    /// <inheritdoc cref="InRiver"/>
    internal bool[]? InRiverOrNull { get; private set; }

    /// <inheritdoc cref="DepositOrNull"/>
    internal float[]? WaterOrNull { get; private set; }

    /// <summary>Null until a step asks for the map: most recipes have no use for it.</summary>
    internal float[]? DepositOrNull { get; private set; }

    /// <inheritdoc cref="DepositOrNull"/>
    internal float[]? FlowOrNull { get; private set; }

    /// <summary>The place in the world of a column or row.</summary>
    public float X(int column) => OriginX + column * Spacing;

    /// <inheritdoc cref="X"/>
    public float Z(int row) => OriginZ + row * Spacing;

    /// <summary>The field is the coarse map of a <see cref="TerrainWorld"/>: the channels of the rivers are cut into its tiles, where there are points enough for them.</summary>
    internal bool IsMap { get; init; }

    /// <summary>Rows one after another on the calling thread: the tests compare that with the workers.</summary>
    internal bool OneThread { get; init; }

    /// <summary>
    /// Runs <paramref name="row"/> for every row, on the job workers. A row may write only itself, and may read others only from a copy, or the result depends on who was first.
    /// </summary>
    /// <exception cref="OperationCanceledException">The generation was cancelled.</exception>
    public void ForRows(Action<int> row) => For(Side, row);

    /// <summary>Stops the generation.</summary>
    internal CancellationToken Cancel => _cancel;

    /// <summary><see cref="ForRows"/> for something else than rows.</summary>
    internal void For(int count, Action<int> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _cancel.ThrowIfCancellationRequested();
        if (OneThread)
        {
            for (var z = 0; z < count; z++)
                row(z);
            return;
        }

        Jobs.Schedule(count, z =>
        {
            if (!_cancel.IsCancellationRequested)
                row(z);
        }, JobLane.Background).Complete();
        _cancel.ThrowIfCancellationRequested();
    }
}
