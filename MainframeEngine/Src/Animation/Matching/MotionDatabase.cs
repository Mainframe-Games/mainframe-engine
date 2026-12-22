using System.Text;

namespace MainframeEngine;

/// <summary>A clip in a <see cref="MotionDatabase"/>: its frames <c>[Start, Start + Count)</c>.</summary>
public readonly record struct MotionClip(string Name, string Tag, int Start, int Count, bool Mirrored);

/// <summary>
/// Motion for motion matching (G1g.4): frames of canonical humanoid poses (<see cref="HumanoidPose"/>: the hips and the
/// body's joint angles, fingers left out), each foot's contact, and a <see cref="MotionFeatures"/> vector per frame,
/// normalised (<see cref="FeatureMean"/>, <see cref="FeatureScale"/>) so a search compares like with like. Built by
/// <see cref="MotionDatabaseBuilder"/> (<c>mfe anim motiondb build</c>). As <see cref="LightProbeData"/>, the <c>.mfres</c>
/// holds the settings and a binary <c>.mfmotiondb</c> file next to it (<see cref="DataFile"/>) the frames, read on first use.
/// Poses are canonical, so one database drives any mapped humanoid, skeleton or rig of nodes.
/// </summary>
public sealed class MotionDatabase : Resource
{
    /// <summary>The bones a frame stores (after the hips): the body, fingers left out.</summary>
    public const int FirstBone = (int)HumanoidBone.Spine;

    /// <summary>The bones a frame stores: <see cref="FirstBone"/> to <see cref="HumanoidBone.RightHand"/>.</summary>
    public const int BoneCount = (int)HumanoidBone.RightHand - FirstBone + 1;

    /// <summary>Floats per stored pose: the hips (offset, yaw, pitch, roll) and three angles per bone.</summary>
    public const int PoseStride = 6 + BoneCount * 3;

    private const ulong FileMagic = 0x313042444D464D; // "MFMDB01" little-endian
    private const int FileVersion = 1;

    /// <summary>The most <see cref="StepAsymmetry"/> is (the built-in limp's at full <see cref="GaitStyle.Asymmetry"/> is 0.25).</summary>
    private const float MaxStepAsymmetry = 0.2f;
    private const float MaxStepLengthAsymmetry = 0.6f;

    private MotionClip[] _clips = [];
    private float[]? _poses;
    private float[] _features = [];
    private byte[] _contacts = [];
    private MotionSearchBounds? _bounds;
    private float[] _phase = []; // per frame: the gait's phase from the contacts (left touch-down = 0), NaN without a cycle
    private float[] _stepAsymmetry = []; // per clip: how much later than half a cycle after the left the right foot touches down
    private float[] _stepLengthAsymmetry = []; // per clip: (right step − left step) / (right step + left step)
    private float[] _rootYaw = []; // per frame: the root's yaw (degrees, the hips' smoothed over ±0.5 s, unwrapped per clip)
    private readonly float[] _mean = new float[MotionFeatures.Count];
    private readonly float[] _scale = new float[MotionFeatures.Count];
    private MotionFeatureWeights _weights = MotionFeatureWeights.Default;
    private float _frameRate = 60f;
    private readonly Lock _loadLock = new();
    private volatile bool _loadDone; // the frames are in, or the one try to read them is over: set last, so a reader never sees half of them

    /// <summary>Who to credit for the motion (a dataset's licence line), shown by <c>mfe anim motiondb describe</c>; empty for the project's own.</summary>
    [Export] public string Credit { get; set; } = string.Empty;

    /// <summary>The frames' file name next to the <c>.mfres</c> (empty: in memory only).</summary>
    [Export] public string DataFile { get; set; } = string.Empty;

    /// <summary>Frames per second.</summary>
    public float FrameRate
    {
        get
        {
            EnsureLoaded();
            return _frameRate;
        }
    }

    /// <summary>The frames.</summary>
    public int FrameCount
    {
        get
        {
            EnsureLoaded();
            return _contacts.Length;
        }
    }

    /// <summary>The clips, in frame order.</summary>
    public IReadOnlyList<MotionClip> Clips
    {
        get
        {
            EnsureLoaded();
            return _clips;
        }
    }

    /// <summary>Every frame's normalised features, <see cref="MotionFeatures.Count"/> per frame.</summary>
    public ReadOnlySpan<float> Features
    {
        get
        {
            EnsureLoaded();
            return _features;
        }
    }

    /// <summary>Each feature's mean over the database.</summary>
    public ReadOnlySpan<float> FeatureMean
    {
        get
        {
            EnsureLoaded();
            return _mean;
        }
    }

    /// <summary>Each feature's scale: its group's spread divided by the group's weight.</summary>
    public ReadOnlySpan<float> FeatureScale
    {
        get
        {
            EnsureLoaded();
            return _scale;
        }
    }

    /// <summary>The weights the features were normalised with.</summary>
    public MotionFeatureWeights Weights
    {
        get
        {
            EnsureLoaded();
            return _weights;
        }
    }

    /// <summary>The normalised features of <paramref name="frame"/>.</summary>
    public ReadOnlySpan<float> FeaturesOf(int frame) => Features.Slice(frame * MotionFeatures.Count, MotionFeatures.Count);

    /// <summary>
    /// The frame nearest <paramref name="query"/> (normalised features, <see cref="MotionSearch"/> over block bounds), or −1 when the database
    /// is empty or nothing matches <paramref name="tag"/>. With a tag, only its clips are searched (case ignored); frames in
    /// <c>[skipFrom, skipTo)</c> are left out (the frames around the one playing). Only a frame cheaper than
    /// <paramref name="maxCost"/> is returned: pass the cost of carrying on with the frame playing, which also lets the search
    /// skip most of the database. Allocates nothing.
    /// </summary>
    public int Search(ReadOnlySpan<float> query, out float cost, string? tag = null, int skipFrom = 0, int skipTo = 0, float maxCost = float.MaxValue)
    {
        EnsureLoaded();
        var best = maxCost;
        var found = -1;
        foreach (var clip in _clips)
        {
            if (tag is not null && !string.Equals(clip.Tag, tag, StringComparison.OrdinalIgnoreCase))
                continue;
            int start = clip.Start, end = clip.Start + clip.Count;
            if (skipTo > skipFrom && skipFrom < end && skipTo > start)
            {
                found = Better(MotionSearch.Best(_features, _bounds!, query, start, Math.Clamp(skipFrom - start, 0, clip.Count), ref best), found);
                var after = Math.Min(Math.Max(skipTo, start), end);
                found = Better(MotionSearch.Best(_features, _bounds!, query, after, Math.Max(end - after, 0), ref best), found);
            }
            else
            {
                found = Better(MotionSearch.Best(_features, _bounds!, query, start, clip.Count, ref best), found);
            }
        }

        cost = found >= 0 ? best : float.MaxValue;
        return found;

        static int Better(int candidate, int found) => candidate >= 0 ? candidate : found;
    }

    /// <summary>Normalises raw features (a query) as the database's are.</summary>
    public void Normalise(ReadOnlySpan<float> raw, Span<float> into)
    {
        EnsureLoaded();
        for (var i = 0; i < MotionFeatures.Count; i++)
            into[i] = (raw[i] - _mean[i]) / _scale[i];
    }

    /// <summary>Writes frame <paramref name="frame"/>'s pose into <paramref name="into"/> (fingers and the hips' parent bones untouched). Allocates nothing.</summary>
    public void GetPose(int frame, HumanoidPose into)
    {
        ArgumentNullException.ThrowIfNull(into);
        EnsureLoaded();
        var p = _poses.AsSpan(frame * PoseStride, PoseStride);
        into.Hips = new HipsPose(new System.Numerics.Vector3(p[0], p[1], p[2]), p[3], p[4], p[5]);
        for (var b = 0; b < BoneCount; b++)
            into[(HumanoidBone)(FirstBone + b)] = new JointAngles(p[6 + b * 3], p[7 + b * 3], p[8 + b * 3]);
    }

    /// <summary>Whether <paramref name="foot"/> is on the ground at <paramref name="frame"/>.</summary>
    public bool IsPlanted(int frame, Foot foot)
    {
        EnsureLoaded();
        return (_contacts[frame] & (foot == Foot.Left ? 1 : 2)) != 0;
    }

    /// <summary>
    /// The gait's phase at <paramref name="frame"/> (0–1; the left foot touches down at 0, as <see cref="GaitCore.Phase"/>),
    /// from the stored contacts: linear between the left foot's touch-downs, carried on a cycle's length before the first
    /// and after the last. NaN in a clip with fewer than two left touch-downs (standing, a single step).
    /// </summary>
    public float GaitPhase(int frame)
    {
        EnsureLoaded();
        return _phase[frame];
    }

    /// <summary>
    /// How uneven the steps of <paramref name="frame"/>'s clip are (a limp), from its stored contacts: how much later than
    /// half a cycle after the left foot the right one touches down (a share of the cycle; the median over the clip's
    /// cycles). Positive when the right leg is the favoured one (its stance the shorter), negative for the left; as
    /// <see cref="GaitParameters.StrikeShift"/>, which <see cref="ProceduralLocomotion3D.MatchLegs"/> gives it to. 0 for
    /// even steps, and for a clip too short or too unsteady to say (fewer than 8 clean cycles).
    /// </summary>
    public float StepAsymmetry(int frame)
    {
        EnsureLoaded();
        return _stepAsymmetry[ClipAt(frame)];
    }

    /// <summary>
    /// How uneven the step lengths of <paramref name="frame"/>'s clip are: (right step − left step) over their sum, a
    /// step being how far ahead of the other foot a foot touches down (the median over the clip's cycles; −0.6 to 0.6).
    /// 0 for even steps, and for a clip too short or too unsteady to say, as <see cref="StepAsymmetry"/>.
    /// </summary>
    public float StepLengthAsymmetry(int frame)
    {
        EnsureLoaded();
        return _stepLengthAsymmetry[ClipAt(frame)];
    }

    /// <summary>The root's yaw at <paramref name="frame"/> (degrees, positive turns left): the hips' yaw smoothed over ±0.5 s, as the features' root.</summary>
    public float RootYaw(int frame)
    {
        EnsureLoaded();
        return _rootYaw[frame];
    }

    /// <summary>How fast the root travels over the second after <paramref name="frame"/> (m/s, from its trajectory feature).</summary>
    public float RootSpeed(int frame)
    {
        EnsureLoaded();
        var f = frame * MotionFeatures.Count;
        var x = _features[f + 4] * _scale[4] + _mean[4];
        var z = _features[f + 5] * _scale[5] + _mean[5];
        return MathF.Sqrt(x * x + z * z) * _frameRate / MotionFeatures.TrajectoryFrames[2];
    }

    // The per-frame tables the stored frames imply: the gait's phase from the contacts and the root's yaw.
    private void Derive()
    {
        var frames = _contacts.Length;
        _phase = new float[frames];
        _rootYaw = new float[frames];
        var radius = (int)MathF.Round(0.5f * _frameRate);
        _stepAsymmetry = new float[_clips.Length];
        _stepLengthAsymmetry = new float[_clips.Length];
        var touchDowns = new List<int>();
        var shifts = new List<float>();
        var lengths = new List<float>();
        for (var c = 0; c < _clips.Length; c++)
        {
            var clip = _clips[c];
            var end = clip.Start + clip.Count;
            touchDowns.Clear();
            for (var f = clip.Start + 1; f < end; f++)
                if ((_contacts[f] & 1) != 0 && (_contacts[f - 1] & 1) == 0)
                    touchDowns.Add(f);
            for (var f = clip.Start; f < end; f++)
            {
                if (touchDowns.Count < 2)
                {
                    _phase[f] = float.NaN;
                    continue;
                }

                var k = 0;
                while (k < touchDowns.Count - 2 && touchDowns[k + 1] <= f)
                    k++;
                float a = touchDowns[k], b = touchDowns[k + 1];
                var phase = (f - a) / (b - a);
                _phase[f] = phase - MathF.Floor(phase);
            }

            (_stepAsymmetry[c], _stepLengthAsymmetry[c]) = StepAsymmetryOf(touchDowns, clip.Start, end, shifts, lengths);

            // The hips' yaw, unwrapped and smoothed as the builder smoothed the root.
            var unwrapped = new float[clip.Count];
            for (var i = 0; i < clip.Count; i++)
            {
                var yaw = _poses![(clip.Start + i) * PoseStride + 3];
                unwrapped[i] = i == 0 ? yaw : unwrapped[i - 1] + Mathf.Wrap(yaw - unwrapped[i - 1], -180f, 180f);
            }

            for (var i = 0; i < clip.Count; i++)
            {
                int a = Math.Max(i - radius, 0), b = Math.Min(i + radius, clip.Count - 1);
                var sum = 0f;
                for (var j = a; j <= b; j++)
                    sum += unwrapped[j];
                _rootYaw[clip.Start + i] = sum / (b - a + 1);
            }
        }
    }

    // How much later than half a cycle after the left the right foot touches down: the median over the cycles (left
    // touch-down to left touch-down) with exactly one right touch-down, so a contact that flickers costs a cycle, not the
    // measure. 0 unless the clip says so clearly: at least 8 such cycles, half of all its cycles, and three in four of
    // them uneven the same way (turns on the spot and runs with poor contacts say nothing). The step lengths likewise, over
    // the same cycles: each foot's ankle ahead of the other's at its touch-down (root space, from the features).
    private (float Timing, float Length) StepAsymmetryOf(List<int> leftTouchDowns, int start, int end, List<float> shifts, List<float> lengths)
    {
        shifts.Clear();
        lengths.Clear();
        var right = start + 1;
        for (var k = 0; k + 1 < leftTouchDowns.Count; k++)
        {
            var (a, b) = (leftTouchDowns[k], leftTouchDowns[k + 1]);
            var (count, at) = (0, 0);
            for (right = Math.Max(right, a + 1); right < b; right++)
                if ((_contacts[right] & 2) != 0 && (_contacts[right - 1] & 2) == 0)
                    (count, at) = (count + 1, right);
            if (count != 1)
                continue;
            shifts.Add((at - a) / (float)(b - a) - 0.5f);
            var (rightStep, leftStep) = (AnkleAhead(at, 1) - AnkleAhead(at, 0), AnkleAhead(b, 0) - AnkleAhead(b, 1));
            if (rightStep + leftStep > 0.05f)
                lengths.Add((rightStep - leftStep) / (rightStep + leftStep));
        }

        if (shifts.Count < 8 || shifts.Count * 2 < leftTouchDowns.Count - 1)
            return (0f, 0f);
        return (Clear(shifts, MaxStepAsymmetry), lengths.Count * 2 >= shifts.Count ? Clear(lengths, MaxStepLengthAsymmetry) : 0f);

        static float Clear(List<float> values, float most)
        {
            values.Sort();
            var (low, median, high) = (values[values.Count / 4], values[values.Count / 2], values[values.Count * 3 / 4]);
            return low * high > 0f ? Math.Clamp(median, -most, most) : 0f;
        }
    }

    // A foot's ankle ahead of the root at a frame (metres: its feature un-normalised).
    private float AnkleAhead(int frame, int foot)
    {
        var i = 14 + foot * 3;
        return _features[frame * MotionFeatures.Count + i] * _scale[i] + _mean[i];
    }

    /// <summary>The clip holding <paramref name="frame"/> (its index in <see cref="Clips"/>).</summary>
    public int ClipAt(int frame)
    {
        EnsureLoaded();
        int lo = 0, hi = _clips.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_clips[mid].Start <= frame)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo;
    }

    /// <summary>Whether a clip has the tag.</summary>
    public bool HasTag(string tag)
    {
        EnsureLoaded();
        foreach (var clip in _clips)
            if (string.Equals(clip.Tag, tag, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Stores a build's results (copies them).</summary>
    public void SetData(float frameRate, IReadOnlyList<MotionClip> clips, ReadOnlySpan<float> poses, ReadOnlySpan<float> features, ReadOnlySpan<byte> contacts,
        ReadOnlySpan<float> mean, ReadOnlySpan<float> scale, MotionFeatureWeights weights)
    {
        ArgumentNullException.ThrowIfNull(clips);
        var frames = contacts.Length;
        if (poses.Length != frames * PoseStride || features.Length != frames * MotionFeatures.Count)
            throw new ArgumentException($"{frames} frames need {frames * PoseStride} pose and {frames * MotionFeatures.Count} feature floats.");
        if (mean.Length != MotionFeatures.Count || scale.Length != MotionFeatures.Count)
            throw new ArgumentException($"The mean and scale need {MotionFeatures.Count} floats.");
        var next = 0;
        foreach (var clip in clips)
        {
            if (clip.Start != next || clip.Count <= 0)
                throw new ArgumentException($"Clip '{clip.Name}' does not follow the previous one.", nameof(clips));
            next += clip.Count;
        }

        if (next != frames)
            throw new ArgumentException($"The clips hold {next} frames, the data {frames}.", nameof(clips));
        lock (_loadLock)
        {
            _frameRate = frameRate;
            _clips = [.. clips];
            _poses = poses.ToArray();
            _features = features.ToArray();
            _contacts = contacts.ToArray();
            _bounds = new MotionSearchBounds(_features);
            mean.CopyTo(_mean);
            scale.CopyTo(_scale);
            Derive(); // after the mean and scale: the step lengths read the features in metres
            _weights = weights;
            _loadDone = true;
        }

        EmitChanged();
    }

    /// <summary>
    /// Writes the frames to <paramref name="mresPath"/>'s <c>.mfmotiondb</c> file (same name) and the resource to
    /// <paramref name="mresPath"/>; returns the resource's UID.
    /// </summary>
    public string Save(string mresPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(mresPath);
        EnsureLoaded();
        if (_poses is null || _contacts.Length == 0)
            throw new InvalidOperationException("Nothing to save: the database has no frames.");
        var full = AssetDatabase.Current.ToAbsolutePath(mresPath);
        DataFile = Path.GetFileNameWithoutExtension(full) + FileExtensions.MotionDatabase;
        WriteDataFile(Path.Combine(Path.GetDirectoryName(full)!, DataFile));
        return ResourceSaver.Save(this, mresPath);
    }

    /// <summary>The bytes of the frames file (poses and features as half floats).</summary>
    public byte[] ToBytes()
    {
        EnsureLoaded();
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(FileMagic);
            w.Write(FileVersion);
            w.Write(_contacts.Length);
            w.Write(_clips.Length);
            w.Write(PoseStride);
            w.Write(MotionFeatures.Count);
            w.Write(_frameRate);
            w.Write(_weights.Trajectory);
            w.Write(_weights.Facing);
            w.Write(_weights.FootPosition);
            w.Write(_weights.FootVelocity);
            w.Write(_weights.HipVelocity);
            foreach (var m in _mean)
                w.Write(m);
            foreach (var s in _scale)
                w.Write(s);
            foreach (var clip in _clips)
            {
                w.Write(clip.Name);
                w.Write(clip.Tag);
                w.Write(clip.Start);
                w.Write(clip.Count);
                w.Write(clip.Mirrored);
            }

            foreach (var v in _poses ?? [])
                w.Write((Half)v);
            foreach (var v in _features)
                w.Write((Half)v);
            w.Write(_contacts);
        }

        return stream.ToArray();
    }

    /// <summary>Writes the frames file.</summary>
    public void WriteDataFile(string path) => ResourceSaver.WriteAtomically(path, ToBytes());

    /// <summary>Reads a frames file (throws <see cref="InvalidDataException"/> on one it cannot read).</summary>
    public void ReadDataFile(string path) => FromBytes(ContentFiles.ReadAllBytes(path), path);

    /// <summary>Reads frames from <paramref name="bytes"/> (throws <see cref="InvalidDataException"/> on bytes it cannot read).</summary>
    public void FromBytes(byte[] bytes, string what = "the data")
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            if (r.ReadUInt64() != FileMagic)
                throw new InvalidDataException($"'{what}' is not a motion database.");
            var version = r.ReadInt32();
            if (version != FileVersion)
                throw new InvalidDataException($"'{what}' is version {version}; this engine reads {FileVersion}.");
            var frames = r.ReadInt32();
            var clipCount = r.ReadInt32();
            var stride = r.ReadInt32();
            var featureCount = r.ReadInt32();
            if (stride != PoseStride || featureCount != MotionFeatures.Count || frames < 0 || clipCount < 0)
                throw new InvalidDataException($"'{what}' has {stride} pose and {featureCount} feature floats a frame; this engine uses {PoseStride} and {MotionFeatures.Count}.");
            var frameRate = r.ReadSingle();
            var weights = new MotionFeatureWeights(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var mean = new float[MotionFeatures.Count];
            var scale = new float[MotionFeatures.Count];
            for (var i = 0; i < mean.Length; i++)
                mean[i] = r.ReadSingle();
            for (var i = 0; i < scale.Length; i++)
                scale[i] = r.ReadSingle();
            var clips = new MotionClip[clipCount];
            for (var i = 0; i < clipCount; i++)
                clips[i] = new MotionClip(r.ReadString(), r.ReadString(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean());
            var poses = new float[frames * PoseStride];
            for (var i = 0; i < poses.Length; i++)
                poses[i] = (float)r.ReadHalf();
            var features = new float[frames * MotionFeatures.Count];
            for (var i = 0; i < features.Length; i++)
                features[i] = (float)r.ReadHalf();
            var contacts = r.ReadBytes(frames);
            if (contacts.Length != frames || r.BaseStream.Position != bytes.Length)
                throw new InvalidDataException($"'{what}' is not {frames} frames long.");
            SetData(frameRate, clips, poses, features, contacts, mean, scale, weights);
        }
        catch (Exception e) when (e is EndOfStreamException or ArgumentException)
        {
            throw new InvalidDataException($"'{what}' is damaged: {e.Message}", e);
        }
    }

    // Reads DataFile next to the resource the first time the data is needed (once: a missing file is logged once). The
    // cached resource is shared, so two threads can get here together (two scene trees, walkers on job workers): the
    // first one reads under the lock and the others wait for it. Afterwards this is one volatile read.
    private void EnsureLoaded()
    {
        if (_loadDone)
            return;
        lock (_loadLock)
        {
            if (_loadDone)
                return;
            try
            {
                if (string.IsNullOrEmpty(DataFile) || ResourcePath is not { } resourcePath)
                    return;
                var folder = Path.GetDirectoryName(AssetDatabase.Current.ToAbsolutePath(resourcePath));
                var path = folder is null ? DataFile : Path.Combine(folder, DataFile);
                try
                {
                    ReadDataFile(path);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Log.Warning($"[Motion] '{resourcePath}': cannot read '{DataFile}' ({e.Message}); the database is empty.");
                }
            }
            finally
            {
                _loadDone = true;
            }
        }
    }
}
