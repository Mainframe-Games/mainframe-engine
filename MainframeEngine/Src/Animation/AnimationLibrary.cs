namespace MainframeEngine;

/// <summary>
/// A named set of <see cref="Animation"/>s (Godot's <c>AnimationLibrary</c>, ADR 0207). An animation's name is its
/// <see cref="Resource.ResourceName"/>; a library's own <see cref="Resource.ResourceName"/> is its prefix in an
/// <see cref="AnimationPlayer"/> (<c>""</c> for the default library, <c>"moves/roll"</c> for <c>roll</c> in the library
/// named <c>moves</c>). There is no dictionary codec, so it is a list.
/// </summary>
[EditorIcon("list")]
public sealed class AnimationLibrary : Resource
{
    [Export]
    public List<Animation> Animations { get; set; } = [];

    /// <summary>
    /// Libraries inside this one, by their <see cref="Resource.ResourceName"/>: <c>roll</c> of the one named <c>moves</c> is <c>moves/roll</c> here. For an
    /// <see cref="Ecs.Animator"/>, which has one library.
    /// </summary>
    [Export]
    public List<AnimationLibrary> Libraries { get; set; } = [];

    /// <summary>The animation named <paramref name="name"/>, or null.</summary>
    public Animation? Get(ReadOnlySpan<char> name)
    {
        var animations = Animations;
        for (var i = 0; i < animations.Count; i++)
            if (animations[i] is { } animation && name.SequenceEqual(animation.ResourceName))
                return animation;
        var slash = name.IndexOf('/');
        if (slash <= 0)
            return null;
        foreach (var library in Libraries)
            if (library is not null && name[..slash].SequenceEqual(library.ResourceName))
                return library.Get(name[(slash + 1)..]);
        return null;
    }

    /// <summary>Several libraries as one: the clips of those without a name are its own, the first of a name winning, and the others are <see cref="Libraries"/> of it.</summary>
    internal static AnimationLibrary Combine(IEnumerable<AnimationLibrary?> libraries)
    {
        var all = libraries.OfType<AnimationLibrary>().ToList();
        var unnamed = all.FindAll(static library => library.ResourceName.Length == 0);
        return all.Count == 1 && unnamed.Count == 1
            ? unnamed[0]
            : new AnimationLibrary { Animations = [.. unnamed.SelectMany(static library => library.Animations)], Libraries = [.. all.Except(unnamed)] };
    }

    public bool Has(ReadOnlySpan<char> name) => Get(name) is not null;

    /// <summary>Adds <paramref name="animation"/> under <paramref name="name"/> (its <see cref="Resource.ResourceName"/>), replacing one of that name.</summary>
    public void Add(string name, Animation animation)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(animation);
        animation.ResourceName = name;
        var index = Animations.FindIndex(a => a?.ResourceName == name);
        if (index >= 0)
            Animations[index] = animation;
        else
            Animations.Add(animation);
    }

    public bool Remove(string name) => Animations.RemoveAll(a => a?.ResourceName == name) > 0;
}
