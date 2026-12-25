using System.Diagnostics;
using System.Text;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.Studio.Daw;

/// <summary>A knob for a value of a sound, or of how it is tried.</summary>
/// <param name="Param">Its name, range and unit.</param>
/// <param name="Get">The value now.</param>
/// <param name="Set">Changes it.</param>
/// <param name="IsEdit">It is in the file, and one step to undo.</param>
/// <param name="Tip">What else its tooltip says.</param>
internal sealed record SoundKnob(BuiltinParam Param, Func<float> Get, Action<float> Set, bool IsEdit = true, string? Tip = null);

/// <summary>The knobs of a sound, in boxes by their group. Turning one is one step to undo.</summary>
internal sealed class SoundKnobs(DawWindow daw, string prefix)
{
    private const float DragDp = 200f; // for the whole range
    private const double WheelMergeSeconds = 0.6;

    private float[] _shown = [];
    private string?[] _shownText = [];
    private int _turned = -1;
    private float _turnedFrom;
    private float _startY;
    private int _turns; // one key each
    private long _wheelAt;

    public List<SoundKnob> All { get; } = [];

    /// <summary>Writes the boxes of <see cref="All"/>.</summary>
    public string Build()
    {
        _shown = new float[All.Count];
        Array.Fill(_shown, float.NaN);
        _shownText = new string?[All.Count];
        _turned = -1;
        var sb = new StringBuilder();
        string? group = null;
        for (var i = 0; i < All.Count; i++)
        {
            var param = All[i].Param;
            if (param.Group != group)
            {
                if (group is not null)
                    sb.Append("</div></div>");
                group = param.Group;
                sb.Append("<div class=\"pw-section\"><div class=\"pw-section-title\">").Append(RmlText.Escape(group)).Append("</div><div class=\"pw-knobs\">");
            }

            KnobMarkup.Append(sb, param, i, prefix, All[i].Tip is { } tip ? " — " + RmlText.Escape(tip) : null);
        }

        if (group is not null)
            sb.Append("</div></div>");
        return sb.ToString();
    }

    /// <summary>Shows those that changed.</summary>
    public void Tick(RmlDocument document)
    {
        if (_wheelAt != 0 && Stopwatch.GetElapsedTime(_wheelAt).TotalSeconds > WheelMergeSeconds)
            EndMerge();
        for (var i = 0; i < _shown.Length; i++)
        {
            var value = All[i].Get();
            if (value == _shown[i])
                continue;
            _shown[i] = value;
            KnobMarkup.Show(document, prefix, i, All[i].Param, value, _shownText);
        }
    }

    public int Find(RmlElement element) => KnobMarkup.IndexOf(element, prefix, dialOnly: true) is var i && i < All.Count ? i : -1;

    public bool IsTurning => _turned >= 0;

    public bool Begin(RmlEvent e)
    {
        if (Find(e.Target) is not (>= 0 and var index))
            return false;
        (_turned, _startY, _turnedFrom) = (index, daw.MouseOf(e).Y, All[index].Param.ToNormalized(All[index].Get()));
        _turns++;
        return true;
    }

    public void Turn(RmlEvent e)
    {
        if (_turned < 0)
            return;
        var y = daw.MouseOf(e).Y;
        var slow = (daw.Modifiers & ToolModifiers.Shift) != 0 ? 0.1f : 1f;
        Set(_turned, _turnedFrom + (_startY - y) / DragDp * slow, $"{prefix}-{_turns}");
    }

    /// <summary>True when a knob was turned.</summary>
    public bool End()
    {
        if (_turned < 0)
            return false;
        _turned = -1;
        EndMerge();
        return true;
    }

    /// <summary>The wheel turns the knob under the mouse by a hundredth.</summary>
    public bool Wheel(RmlEvent e)
    {
        if (Find(e.Target) is not (>= 0 and var index))
            return false;
        var by = -(float)e.GetParameter("wheel_delta_y", 0.0);
        if (by != 0f)
            Set(index, All[index].Param.ToNormalized(All[index].Get()) + MathF.Sign(by) * 0.01f, $"{prefix}-wheel-{index}");
        _wheelAt = Stopwatch.GetTimestamp();
        return true;
    }

    /// <summary>Back to what a new sound has.</summary>
    public bool Reset(RmlEvent e)
    {
        if (Find(e.Target) is not (>= 0 and var index))
            return false;
        Change(All[index], All[index].Param.Default, null);
        return true;
    }

    /// <summary>Turns a knob to a place from 0 to 1.</summary>
    internal void Set(int index, float normalized, string? mergeKey) => Change(All[index], All[index].Param.FromNormalized(normalized), mergeKey);

    private void Change(SoundKnob knob, float value, string? mergeKey)
    {
        if (knob.IsEdit && daw.Sound is { } sound)
            sound.Edit("Set " + knob.Param.Name, () => knob.Set(value), mergeKey);
        else
            knob.Set(value);
    }

    private void EndMerge()
    {
        _wheelAt = 0;
        daw.Sound?.History.EndMerge();
    }
}
