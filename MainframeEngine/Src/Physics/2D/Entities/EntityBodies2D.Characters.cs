using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>
/// The <see cref="Character2D"/>s: all move together before the simulation steps, on the job workers. Each sees the others where they were after
/// the last step, so the result does not depend on their order.
/// </content>
internal sealed unsafe partial class EntityBodies2D
{
    private const int CharactersPerSlice = 16;
    private const int CharactersForJobs = 48;

    private static readonly ProfilerMarker CharactersMarker = new("Entity characters 2D", ProfilerCategory.Physics);

    private readonly Query _characters;
    private readonly List<ChunkView> _slices = [];
    private readonly CharacterJob _characterJob;

    private void MoveCharacters()
    {
        var count = 0;
        foreach (var chunk in _characters)
        {
            count += chunk.Count;
            for (var start = 0; start < chunk.Count; start += CharactersPerSlice)
                _slices.Add(chunk.Slice(start, Math.Min(CharactersPerSlice, chunk.Count - start)));
        }

        if (count == 0)
            return;
        using var scope = CharactersMarker.Auto();
        if (count >= CharactersForJobs)
        {
            Jobs.Shared.Schedule(_slices.Count, _characterJob, default, CharactersMarker).Complete();
        }
        else
        {
            for (var i = 0; i < _slices.Count; i++)
                MoveSlice(_slices[i]);
        }

        // Their bodies follow within the step.
        foreach (var slice in _slices)
        {
            var bodies = slice.ReadColumn<Body2D>();
            var locals = slice.ReadColumn<LocalTransform2D>();
            for (var row = 0; row < bodies.Length; row++)
                if (IsCharacter(bodies[row].Slot - 1))
                    Aim(bodies[row].Slot - 1, locals[row].Translation, locals[row].Rotation);
        }

        _slices.Clear();
    }

    private bool IsCharacter(int slot) => slot >= 0 && _given[slot] is { Character: true, Shapes: not null, Body.Mode: not BodyMode.Static };

    private void MoveSlice(in ChunkView slice)
    {
        var bodies = slice.ReadColumn<Body2D>();
        var characters = slice.Column<Character2D>();
        var velocities = slice.Column<BodyVelocity2D>();
        var locals = slice.ReadColumn<LocalTransform2D>();
        for (var row = 0; row < bodies.Length; row++)
        {
            var slot = bodies[row].Slot - 1;
            if (!IsCharacter(slot))
                continue;
            ref readonly var given = ref _given[slot];
            ref var character = ref characters[row];
            ref var velocity = ref velocities[row];
            var from = given.Position;
            var mover = new CharacterMover2D
            {
                Space = _space,
                Shape = new MovingShape2D(given.Shapes, given.Id, bodies[row].Mask),
                Settings = new CharacterSettings2D
                {
                    Up = character.Up,
                    FloorMaxAngle = character.FloorMaxAngle,
                    FloorSnapLength = character.FloorSnapLength,
                    SafeMargin = character.SafeMargin,
                    WallMinSlideAngle = character.WallMinSlideAngle,
                    MaxSlides = character.MaxSlides,
                    PlatformFloorLayers = character.PlatformFloorLayers,
                    PlatformOnLeave = character.PlatformOnLeave,
                    MotionMode = character.MotionMode,
                    FloorStopOnSlope = character.FloorStopOnSlope,
                },
                Rotation = locals[row].Rotation,
                Delta = _delta,
                InStep = true,
                Position = from,
                Velocity = velocity.Linear,
                State = character.State,
            };
            mover.Move();
            character.State = mover.State;
            character.Floor = mover.State.OnFloor ? _space.EntityOf(mover.State.Floor) : Entity.Null;
            velocity.Linear = mover.Velocity;
            velocity.Back = from - mover.Position;
            velocity.BackTurn = BodyRecord2D.AngleBetween(locals[row].Rotation, given.Rotation);
            velocity.Moved = mover.Position != from || velocity.BackTurn != 0f;
            if (mover.Position != from)
                slice.Column<LocalTransform2D>()[row].Translation = mover.Position;
        }
    }

    private sealed class CharacterJob(EntityBodies2D owner) : IJobChunk
    {
        public void Execute(int chunk, int thread) => owner.MoveSlice(owner._slices[chunk]);
    }
}
