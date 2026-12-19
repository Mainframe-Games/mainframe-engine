namespace MainframeEngine.Cli.Sfx;

/// <summary>The placeholder recipes <c>mfe sfx</c> renders, in the order <c>mfe sfx list</c> shows them.</summary>
internal static class SfxRecipes
{
    public static readonly IReadOnlyList<SfxRecipe> All =
    [
        new("blip", "A short UI blip", SfxWave.Square, 880f, 880f, 0f,
            Attack: 0.002f, Decay: 0.04f, Sustain: 0f, Hold: 0f, Release: 0.01f, CutoffStartHz: 5000f, CutoffEndHz: 2500f),
        new("coin", "A pickup: two rising notes", SfxWave.Square, 988f, 988f, 0f,
            Attack: 0.002f, Decay: 0.3f, Sustain: 0f, Hold: 0f, Release: 0.02f, CutoffStartHz: 6000f, CutoffEndHz: 3000f,
            JumpAt: 0.07f, JumpRatio: 4f / 3f),
        new("hit", "A dull impact", SfxWave.Noise, 1f, 1f, 0f,
            Attack: 0.001f, Decay: 0.14f, Sustain: 0f, Hold: 0f, Release: 0.02f, CutoffStartHz: 2500f, CutoffEndHz: 300f,
            Volume: 1.8f), // filtered noise peaks far below its input
        new("jump", "A rising jump", SfxWave.Square, 280f, 720f, 0.18f,
            Attack: 0.004f, Decay: 0.2f, Sustain: 0f, Hold: 0f, Release: 0.02f, CutoffStartHz: 3000f, CutoffEndHz: 1800f),
        new("laser", "A falling zap", SfxWave.Sawtooth, 1500f, 180f, 0.2f,
            Attack: 0.002f, Decay: 0.2f, Sustain: 0f, Hold: 0f, Release: 0.03f, CutoffStartHz: 4000f, CutoffEndHz: 900f),
        new("explosion", "A rumbling blast", SfxWave.Noise, 1f, 1f, 0f,
            Attack: 0.005f, Decay: 0.8f, Sustain: 0f, Hold: 0f, Release: 0.1f, CutoffStartHz: 1400f, CutoffEndHz: 120f,
            Volume: 1.8f),
        new("power-up", "A long rising sweep", SfxWave.Triangle, 300f, 1200f, 0.5f,
            Attack: 0.01f, Decay: 0.1f, Sustain: 0.7f, Hold: 0.35f, Release: 0.1f, CutoffStartHz: 4000f, CutoffEndHz: 6000f),
    ];

    public static SfxRecipe? Find(string name) => All.FirstOrDefault(r => r.Name == name);
}
