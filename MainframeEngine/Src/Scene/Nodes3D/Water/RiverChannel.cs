using System.Numerics;

namespace MainframeEngine;

/// <summary>What a carve or its removal did: enough to undo it (<see cref="RiverCarveChange"/>).</summary>
internal readonly record struct CarveResult(TerrainEditRecord? Edit, string Id, TerrainCarveRecord? Before, TerrainCarveRecord? After);

/// <summary>Cuts a river's channel into the ground as one edit, and gives the ground back (docs/worlds/water.md#carving). The terrain keeps the original heights by id.</summary>
internal static class RiverChannel
{
    /// <summary>Carves, after it has restored what an earlier carve with <paramref name="id"/> replaced. False when the river is not over the ground.</summary>
    /// <param name="id">Of the last carve; anything that is no id gets a new one.</param>
    public static bool Carve(RiverWater river, TerrainGround ground, string? id, float bankWidth, float shoreLift, out CarveResult result)
    {
        result = default;
        river.EnsureBuilt();
        var sections = river.Sections;
        var count = sections.SectionCount;
        if (count < 2)
            return false;

        // The sections in the terrain's space: the river's place (moved, turned), then the terrain's corner.
        var data = ground.Data;
        var centres = new Vector3[count];
        for (var k = 0; k < count; k++)
            centres[k] = river.Place.TransformPoint(sections.SectionCentres[k]) - ground.Position;
        if (!RiverCarver.ComputeRect(data, centres, sections.SectionHalfWidths, bankWidth, out var rect))
            return false;

        var name = TerrainCarveRecord.IsValidId(id) ? id! : Guid.NewGuid().ToString("N")[..12];
        var before = data.GetCarveRecord(name);
        var edit = Record(ground, () =>
        {
            if (before is not null)
                data.SetHeights(before.Rect, before.Heights); // back to the uncarved ground first
            var original = new float[rect.Area];
            data.GetHeights(rect, original);
            var carved = new float[rect.Area];
            RiverCarver.Carve(data.VertexSpacing, rect, original, carved, centres, sections.SectionHalfWidths, sections.SectionDepths, bankWidth, shoreLift);
            data.SetHeights(rect, carved);
            data.SetCarveRecord(name, new TerrainCarveRecord(rect, original));
        });
        result = new CarveResult(edit, name, before, data.GetCarveRecord(name));
        return true;
    }

    /// <summary>Restores the heights that the carve replaced, and forgets it. False when there was none.</summary>
    public static bool Uncarve(TerrainGround ground, string? id, out CarveResult result)
    {
        result = default;
        var data = ground.Data;
        if (id is null || data.GetCarveRecord(id) is not { } record)
            return false;
        var edit = Record(ground, () =>
        {
            data.SetHeights(record.Rect, record.Heights);
            data.SetCarveRecord(id, null);
        });
        result = new CarveResult(edit, id, record, null);
        return true;
    }

    // One undoable edit, or part of the caller's when one is already recording: null then.
    private static TerrainEditRecord? Record(TerrainGround ground, Action write)
    {
        var edit = ground.Edit;
        if (edit.IsActive)
        {
            write();
            return null;
        }

        edit.Begin(TerrainLayers.Height);
        TerrainEditRecord? record = null;
        try
        {
            write();
        }
        finally
        {
            record = edit.End();
        }

        return record;
    }
}
