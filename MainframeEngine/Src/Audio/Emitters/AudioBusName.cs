namespace MainframeEngine.Ecs;

/// <summary>
/// The name of an <see cref="AudioBus"/> in a component, which cannot hold a string. A string converts to one. <c>default</c> is the master bus.
/// It is the same in every world, but not from one run to the next.
/// </summary>
public readonly struct AudioBusName : IEquatable<AudioBusName>
{
    private static readonly Lock s_lock = new();
    private static string[] s_names = [AudioBusLayout.MasterBus]; // replaced when it grows; there are as many as a game has buses

    private readonly int _index;

    private AudioBusName(int index) => _index = index;

    /// <summary>The name.</summary>
    public string Value => Volatile.Read(ref s_names)[_index];

    /// <summary>The bus called <paramref name="name"/>, whether the layout has it or not.</summary>
    /// <param name="name">The name.</param>
    public static AudioBusName Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (s_lock)
        {
            var index = Array.IndexOf(s_names, name);
            if (index < 0)
            {
                index = s_names.Length;
                Volatile.Write(ref s_names, [.. s_names, name]);
            }

            return new AudioBusName(index);
        }
    }

    /// <inheritdoc cref="Of"/>
    public static implicit operator AudioBusName(string name) => Of(name);

    /// <inheritdoc/>
    public bool Equals(AudioBusName other) => _index == other._index;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is AudioBusName other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _index;

    /// <inheritdoc/>
    public override string ToString() => Value;

    /// <summary>The same bus.</summary>
    public static bool operator ==(AudioBusName left, AudioBusName right) => left.Equals(right);

    /// <summary>Another bus.</summary>
    public static bool operator !=(AudioBusName left, AudioBusName right) => !left.Equals(right);
}
