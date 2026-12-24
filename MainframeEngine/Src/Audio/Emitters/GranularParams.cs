namespace MainframeEngine.Ecs;

/// <summary>
/// The parameters of a <see cref="GranularSound"/>, beside the <see cref="AudioEmitter"/>, <see cref="AudioEmitter3D"/> or <see cref="AudioEmitter2D"/>
/// that plays it (docs/audio/granular.md#parameters). One that is not set has its default.
/// </summary>
[Component]
public struct GranularParams
{
    /// <summary>One each; which is which makes no difference.</summary>
    public GranularParam First, Second, Third, Fourth;

    /// <summary>With one parameter.</summary>
    /// <param name="name">Its <see cref="GranularParameter.Name"/>.</param>
    /// <param name="value">Its value.</param>
    public GranularParams(StringName name, float value) => First = new GranularParam(name, value);

    /// <summary>Sets a parameter.</summary>
    /// <param name="name">Its <see cref="GranularParameter.Name"/>.</param>
    /// <param name="value">Its value.</param>
    /// <exception cref="InvalidOperationException">Four others are set.</exception>
    public void Set(StringName name, float value)
    {
        if (IsFor(First, name))
            First = new GranularParam(name, value);
        else if (IsFor(Second, name))
            Second = new GranularParam(name, value);
        else if (IsFor(Third, name))
            Third = new GranularParam(name, value);
        else if (IsFor(Fourth, name))
            Fourth = new GranularParam(name, value);
        else
            throw new InvalidOperationException($"GranularParams has no room for '{name}': it holds four parameters.");

        static bool IsFor(in GranularParam param, StringName name) => param.Name == name || param.Name.IsEmpty;
    }

    internal readonly void SendTo(AudioServer server, AudioVoiceHandle voice)
    {
        Send(First);
        Send(Second);
        Send(Third);
        Send(Fourth);

        void Send(in GranularParam param)
        {
            if (!param.Name.IsEmpty)
                server.SetParameter(voice, param.Name.Value, param.Value);
        }
    }
}

/// <summary>A parameter of a <see cref="GranularSound"/> and its value.</summary>
/// <param name="name">Its <see cref="GranularParameter.Name"/>.</param>
/// <param name="value">Its value.</param>
public struct GranularParam(StringName name, float value)
{
    /// <summary>Its <see cref="GranularParameter.Name"/>; empty for none.</summary>
    public StringName Name = name;

    /// <summary>Its value, which the sound keeps within its range.</summary>
    public float Value = value;
}
