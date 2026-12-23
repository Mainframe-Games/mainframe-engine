using System.Globalization;
using System.Numerics;
using System.Text;

namespace MainframeEngine;

/// <summary>A channel of a <see cref="BvhJoint"/>: a position (in the file's units) or a rotation (degrees) about an axis.</summary>
public enum BvhChannel : byte
{
    XPosition,
    YPosition,
    ZPosition,
    XRotation,
    YRotation,
    ZRotation,
}

/// <summary>A joint of a <see cref="BvhFile"/>: its parent (−1 for a root), offset from it, channels and End Site.</summary>
public sealed record BvhJoint(string Name, int Parent, Vector3 Offset, BvhChannel[] Channels, int FirstChannel, Vector3? EndSite);

/// <summary>
/// A Biovision Hierarchy motion capture file (G1g.4d; 100STYLE ships as BVH): the joint hierarchy with each joint's offset
/// and channels, and the frames' channel values. A joint's rotation is its rotation channels in the order listed, each
/// about its own axis (<c>Zrotation Xrotation Yrotation</c> is Rz·Rx·Ry); position channels replace its offset. Read
/// with <see cref="Parse"/> or <see cref="Read"/>; damaged text throws <see cref="InvalidDataException"/>. Engine code
/// with no dependency: it is for tools and tests, and allocates.
/// </summary>
public sealed class BvhFile
{
    private readonly float[] _values;

    private BvhFile(BvhJoint[] joints, int channelCount, int frameCount, float frameTime, float[] values)
    {
        Joints = joints;
        ChannelCount = channelCount;
        FrameCount = frameCount;
        FrameTime = frameTime;
        _values = values;
    }

    /// <summary>The joints, each after its parent.</summary>
    public IReadOnlyList<BvhJoint> Joints { get; }

    /// <summary>Channel values per frame.</summary>
    public int ChannelCount { get; }

    public int FrameCount { get; }

    /// <summary>Seconds per frame.</summary>
    public float FrameTime { get; }

    /// <summary>Frames per second.</summary>
    public float FrameRate => FrameTime > 0f ? 1f / FrameTime : 0f;

    /// <summary>The joint named <paramref name="name"/> (its index), or −1.</summary>
    public int IndexOf(string name)
    {
        for (var i = 0; i < Joints.Count; i++)
            if (Joints[i].Name == name)
                return i;
        return -1;
    }

    /// <summary>A channel's value at a frame.</summary>
    public float Value(int frame, int channel) => _values[frame * ChannelCount + channel];

    /// <summary>The joint's position relative to its parent at <paramref name="frame"/> (the file's units).</summary>
    public Vector3 LocalPosition(int frame, int joint)
    {
        var j = Joints[joint];
        var position = j.Offset;
        for (var c = 0; c < j.Channels.Length; c++)
        {
            var value = Value(frame, j.FirstChannel + c);
            switch (j.Channels[c])
            {
                case BvhChannel.XPosition: position.X = value; break;
                case BvhChannel.YPosition: position.Y = value; break;
                case BvhChannel.ZPosition: position.Z = value; break;
            }
        }

        return position;
    }

    /// <summary>The joint's rotation relative to its parent at <paramref name="frame"/>.</summary>
    public Quaternion LocalRotation(int frame, int joint)
    {
        var j = Joints[joint];
        var rotation = Quaternion.Identity;
        for (var c = 0; c < j.Channels.Length; c++)
        {
            var axis = j.Channels[c] switch
            {
                BvhChannel.XRotation => Vector3.UnitX,
                BvhChannel.YRotation => Vector3.UnitY,
                BvhChannel.ZRotation => Vector3.UnitZ,
                _ => Vector3.Zero,
            };
            if (axis != Vector3.Zero)
                rotation *= Quaternion.CreateFromAxisAngle(axis, Value(frame, j.FirstChannel + c) * (MathF.PI / 180f));
        }

        return Quaternion.Normalize(rotation);
    }

    /// <summary>Metres per file unit, guessed from the rest skeleton's height: centimetres when it is over 10 units tall.</summary>
    public float GuessScale()
    {
        var global = new Vector3[Joints.Count];
        float low = float.MaxValue, high = float.MinValue;
        for (var i = 0; i < Joints.Count; i++)
        {
            var j = Joints[i];
            global[i] = (j.Parent >= 0 ? global[j.Parent] : Vector3.Zero) + j.Offset;
            low = MathF.Min(low, global[i].Y);
            high = MathF.Max(high, global[i].Y);
        }

        return high - low > 10f ? 0.01f : 1f;
    }

    /// <summary>Reads a BVH file (through <see cref="ContentFiles"/>).</summary>
    public static BvhFile Read(string path) => Parse(Encoding.UTF8.GetString(ContentFiles.ReadAllBytes(path)), path);

    /// <summary>Parses BVH text; <paramref name="what"/> names it in errors.</summary>
    public static BvhFile Parse(string text, string what = "the BVH")
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new Tokens(text, what);
        tokens.Expect("HIERARCHY");
        var joints = new List<BvhJoint>();
        var channels = 0;
        while (tokens.Peek() is "ROOT")
        {
            tokens.Next();
            ReadJoint(tokens, joints, -1, ref channels);
        }

        if (joints.Count == 0)
            throw new InvalidDataException($"'{what}' has no ROOT joint.");
        tokens.Expect("MOTION");
        tokens.Expect("Frames:");
        var frames = tokens.Int();
        tokens.Expect("Frame");
        tokens.Expect("Time:");
        var frameTime = tokens.Float();
        if (frames < 0 || frameTime <= 0f)
            throw new InvalidDataException($"'{what}' has {frames} frames of {frameTime} s.");
        var values = new float[(long)frames * channels];
        for (var i = 0; i < values.Length; i++)
            values[i] = tokens.Float();
        return new BvhFile([.. joints], channels, frames, frameTime, values);
    }

    private static void ReadJoint(Tokens tokens, List<BvhJoint> joints, int parent, ref int channelCount)
    {
        var name = tokens.Next();
        tokens.Expect("{");
        tokens.Expect("OFFSET");
        var offset = new Vector3(tokens.Float(), tokens.Float(), tokens.Float());
        var channels = Array.Empty<BvhChannel>();
        if (tokens.Peek() is "CHANNELS")
        {
            tokens.Next();
            channels = new BvhChannel[tokens.Int()];
            for (var c = 0; c < channels.Length; c++)
            {
                var token = tokens.Next();
                channels[c] = token.ToLowerInvariant() switch
                {
                    "xposition" => BvhChannel.XPosition,
                    "yposition" => BvhChannel.YPosition,
                    "zposition" => BvhChannel.ZPosition,
                    "xrotation" => BvhChannel.XRotation,
                    "yrotation" => BvhChannel.YRotation,
                    "zrotation" => BvhChannel.ZRotation,
                    _ => throw tokens.Error($"unknown channel '{token}'"),
                };
            }
        }

        var index = joints.Count;
        joints.Add(new BvhJoint(name, parent, offset, channels, channelCount, null));
        channelCount += channels.Length;
        while (true)
        {
            switch (tokens.Next())
            {
                case "JOINT":
                    ReadJoint(tokens, joints, index, ref channelCount);
                    break;
                case "End":
                    tokens.Expect("Site");
                    tokens.Expect("{");
                    tokens.Expect("OFFSET");
                    var end = new Vector3(tokens.Float(), tokens.Float(), tokens.Float());
                    tokens.Expect("}");
                    joints[index] = joints[index] with { EndSite = end };
                    break;
                case "}":
                    return;
                case var other:
                    throw tokens.Error($"unexpected '{other}' in joint '{name}'");
            }
        }
    }

    // Whitespace-separated tokens.
    private sealed class Tokens(string text, string what)
    {
        private int _at;

        public string? Peek()
        {
            var at = _at;
            var token = Read(ref at);
            return token;
        }

        public string Next() => Read(ref _at) ?? throw Error("it ends early");

        public void Expect(string token)
        {
            var got = Next();
            if (got != token)
                throw Error($"expected '{token}', found '{got}'");
        }

        public int Int() => int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : throw Error("expected an integer");

        public float Float() => float.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw Error("expected a number");

        public InvalidDataException Error(string message)
        {
            var line = 1;
            for (var i = 0; i < Math.Min(_at, text.Length); i++)
                if (text[i] == '\n')
                    line++;
            return new InvalidDataException($"'{what}' line {line}: {message}.");
        }

        private string? Read(ref int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
                at++;
            if (at >= text.Length)
                return null;
            var start = at;
            while (at < text.Length && !char.IsWhiteSpace(text[at]))
                at++;
            return text[start..at];
        }
    }
}
