using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>
/// The <see cref="Character3D"/>s: all move together before the simulation steps, on the job workers. Each sees the others where they were after
/// the last step, so the result does not depend on their order.
/// </content>
internal sealed unsafe partial class EntityBodies3D
{
    private const int CharactersPerSlice = 16;
    private const int CharactersForJobs = 48;

    private static readonly ProfilerMarker CharactersMarker = new("Entity characters", ProfilerCategory.Physics);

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

        // Their bodies follow within the step. Waking a body is for one thread.
        foreach (var slice in _slices)
        {
            var bodies = slice.ReadColumn<Body3D>();
            for (var row = 0; row < bodies.Length; row++)
            {
                var slot = bodies[row].Slot - 1;
                if (!IsCharacter(slot))
                    continue;
                _given[slot].DrivenAt = _step;
                _backend.Read(slot, out var position, out var rotation, out _, out _);
                var place = PlaceOf(slice, row, attached: false);
                _backend.SetVelocity(slot, (place.Position - position) / _delta, PhysicsSpace3D.AngularVelocityBetween(rotation, place.Rotation) / _delta);
            }
        }

        _slices.Clear();
    }

    private bool IsCharacter(int slot) => slot >= 0 && _given[slot] is { Character: true, Shape: not null, Body.Mode: not BodyMode.Static };

    private void MoveSlice(in ChunkView slice)
    {
        var bodies = slice.ReadColumn<Body3D>();
        var characters = slice.Column<Character3D>();
        var velocities = slice.Column<BodyVelocity3D>();
        var locals = slice.ReadColumn<LocalTransform>();
        for (var row = 0; row < bodies.Length; row++)
        {
            var slot = bodies[row].Slot - 1;
            if (!IsCharacter(slot))
                continue;
            ref var character = ref characters[row];
            ref var velocity = ref velocities[row];
            _backend.Read(slot, out var from, out var turned, out _, out _);
            var mover = new CharacterMover3D
            {
                Backend = _backend,
                Shape = new MovingShape3D(_given[slot].Shape!, _backend.BodyOf(slot), bodies[row].Mask),
                Settings = new CharacterSettings3D
                {
                    Up = character.Up,
                    FloorMaxAngle = character.FloorMaxAngle,
                    FloorSnapLength = character.FloorSnapLength,
                    MaxStepHeight = character.MaxStepHeight,
                    SafeMargin = character.SafeMargin,
                    MaxSlides = character.MaxSlides,
                    PlatformFloorLayers = character.PlatformFloorLayers,
                    PlatformOnLeave = character.PlatformOnLeave,
                    FloorStopOnSlope = character.FloorStopOnSlope,
                },
                Rotation = Quaternion.Normalize(locals[row].Rotation),
                Delta = _delta,
                InStep = true,
                Position = from,
                Velocity = velocity.Linear,
                State = character.State,
            };
            mover.Move();
            character.State = mover.State;
            character.Floor = mover.State.OnFloor ? _backend.EntityOf(mover.State.Floor.Slot) : Entity.Null;
            velocity.Linear = mover.Velocity;
            velocity.Back = from - mover.Position;
            velocity.BackTurn = turned;
            velocity.Moved = mover.Position != from || turned != locals[row].Rotation;
            if (mover.Position != from)
                slice.Column<LocalTransform>()[row].Translation = mover.Position - EntityPlace.CellOffset(slice, row, Origin);
        }
    }

    private sealed class CharacterJob(EntityBodies3D owner) : IJobChunk
    {
        public void Execute(int chunk, int thread) => owner.MoveSlice(owner._slices[chunk]);
    }
}
