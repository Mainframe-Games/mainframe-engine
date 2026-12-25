namespace MainframeEngine.Audio;

/// <summary>An <see cref="ImpactSound"/> as its voices play it: checked, for an object of 1 m. Never changes, so that the audio thread reads it without a lock.</summary>
internal sealed class ImpactProgram : AudioSource
{
    private ImpactProgram(ImpactSound sound, Mode[] modes, float click, float clickSeconds, float brightnessHz)
        : base(string.IsNullOrEmpty(sound.ResourceName) ? "Impact" : sound.ResourceName, 1, 48000, -1) // the rate is only what positions are counted in
    {
        (Modes, Click, ClickSeconds, BrightnessHz) = (modes, click, clickSeconds, brightnessHz);
        Size = Finite(sound.Size, 0.01f, 100f, 1f);
        FullImpulse = Finite(sound.FullImpulse, 1e-6f, 1e9f, 10f);
        Seed = unchecked((uint)sound.Seed);
        Slide = new SlideProgram(this);
    }

    /// <summary>A tone of an object of 1 m.</summary>
    /// <param name="Frequency">In Hz.</param>
    /// <param name="Decay">In seconds to -60 dB.</param>
    /// <param name="Gain">All of them add up to 1.</param>
    public readonly record struct Mode(float Frequency, float Decay, float Gain);

    public Mode[] Modes { get; }

    public float Click { get; }

    public float ClickSeconds { get; }

    public float BrightnessHz { get; }

    public float Size { get; }

    public float FullImpulse { get; }

    /// <summary>0: another one for each hit.</summary>
    public uint Seed { get; }

    /// <summary>The same object when it scrapes and rolls.</summary>
    public SlideProgram Slide { get; }

    /// <summary>How loud it is under this many N at this many m/s.</summary>
    public float SlideGainOf(float load, float speed) => GainOf(load * speed * SlideProgram.Contact);

    /// <summary>How loud a hit is: 1 at <see cref="FullImpulse"/>.</summary>
    public float GainOf(float impulse) => Math.Min(2f, MathF.Pow(HardnessOf(impulse), 0.75f));

    /// <summary>The impulse in <see cref="FullImpulse"/>s.</summary>
    public float HardnessOf(float impulse) => Finite(impulse / FullImpulse, 0f, 100f, 1f);

    /// <summary>Null when there is nothing to hear.</summary>
    public static ImpactProgram? Compile(ImpactSound sound)
    {
        if (sound.Modes.Count == 0)
        {
            var (hz, loss, damping, click, clickSeconds, brightness, ratios) = PresetOf(sound.Material);
            var preset = new Mode[ratios.Length];
            for (var i = 0; i < preset.Length; i++)
            {
                // A material loses a share of the energy in each swing, so high tones are gone first; the air takes more from them.
                var frequency = hz * ratios[i];
                preset[i] = new Mode(frequency, 2.2f / (loss * frequency * (1f + damping * frequency)), 1f / (1f + 0.35f * i));
            }

            return new ImpactProgram(sound, Even(preset), click, clickSeconds, brightness);
        }

        var size = Finite(sound.ModesSize, 0.01f, 100f, 1f);
        var modes = new List<Mode>();
        foreach (var mode in sound.Modes)
        {
            if (mode is null || !(mode.Frequency > 0f) || !(mode.Decay > 0f) || !(mode.Gain > 0f))
                continue;
            if (modes.Count == ImpactSound.MaxModes)
            {
                Log.Warning($"[Audio] Impact sound '{sound.ResourcePath ?? sound.ResourceName}' has more than {ImpactSound.MaxModes} modes; the rest are ignored.");
                break;
            }

            modes.Add(new Mode(Math.Min(mode.Frequency, 96000f) * size, Math.Min(mode.Decay, 60f) / size, Math.Min(mode.Gain, 1f)));
        }

        return modes.Count == 0 ? null : new ImpactProgram(sound, Even([.. modes]), Finite(sound.Click, 0f, 1f, 0f), 0.004f, Finite(sound.BrightnessHz, 20f, 96000f, 4000f));
    }

    private static Mode[] Even(Mode[] modes)
    {
        var sum = 0f;
        foreach (var mode in modes)
            sum += mode.Gain;
        for (var i = 0; i < modes.Length; i++)
            modes[i] = modes[i] with { Gain = modes[i].Gain / sum };
        return modes;
    }

    // Hz is the lowest tone of an object of 1 m, and Loss the share of its energy that a material loses (its loss factor, with what a real object loses to what holds it).
    private static (float Hz, float Loss, float Damping, float Click, float ClickSeconds, float Brightness, float[] Ratios) PresetOf(ImpactMaterial material) => material switch
    {
        ImpactMaterial.Metal => (190f, 0.003f, 0.00015f, 0.25f, 0.002f, 6000f, [1f, 1.41f, 2.76f, 3.2f, 4.13f, 5.4f, 6.71f, 8.93f, 11.2f, 13.34f, 15.8f, 18.64f]),
        ImpactMaterial.Glass => (420f, 0.004f, 0.0001f, 0.3f, 0.0015f, 9000f, [1f, 2.32f, 3.1f, 4.25f, 5.35f, 6.63f, 9.38f, 12.2f]),
        ImpactMaterial.Stone => (520f, 0.03f, 0.0002f, 0.6f, 0.003f, 5000f, [1f, 1.72f, 2.6f, 3.35f, 3.9f, 5.1f, 7.3f]),
        ImpactMaterial.Plastic => (130f, 0.06f, 0.0003f, 0.35f, 0.004f, 2500f, [1f, 1.6f, 2.3f, 3.1f, 4.4f, 5.9f]),
        ImpactMaterial.Ceramic => (460f, 0.009f, 0.0001f, 0.4f, 0.002f, 8000f, [1f, 1.5f, 2.1f, 3.3f, 4.9f, 7.1f, 9.6f]),
        ImpactMaterial.Flesh => (55f, 0.35f, 0.002f, 0.35f, 0.02f, 400f, [1f, 1.5f, 2.2f, 3.1f]),
        _ => (105f, 0.035f, 0.0004f, 0.45f, 0.005f, 2200f, [1f, 1.47f, 2.09f, 2.56f, 3.39f, 4.08f, 5.2f, 6.3f, 7.9f]),
    };

    private static float Finite(float value, float min, float max, float otherwise) => float.IsFinite(value) ? Math.Clamp(value, min, max) : otherwise;
}

/// <summary>An <see cref="ImpactProgram"/> for the voices that play it as something that scrapes or rolls (<see cref="SlideSource"/>).</summary>
internal sealed class SlideProgram(ImpactProgram of) : AudioSource(of.Path, 1, 48000, -1)
{
    /// <summary>Seconds. A scrape at 1 m/s is as loud as a hit with what presses it down for this long: a crate of 20 kg as one of 0.5 kg m/s.</summary>
    public const float Contact = 0.0025f;

    public ImpactProgram Of { get; } = of;

    /// <summary>A value from the game.</summary>
    public static float Limit(float value, float max) => value > 0f ? Math.Min(value, max) : 0f;
}
