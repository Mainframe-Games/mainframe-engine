namespace MainframeEngine.Ecs
{
    /// <summary>
    /// Plays an animation of a <see cref="SpriteFrames"/> on the entity's <see cref="Sprite"/>, whose texture and region it sets: what <see cref="AnimatedSprite2D"/> is for a node
    /// (docs/2d/sprites-of-entities.md#animation). A system that writes another name to <see cref="Animation"/> has that one start.
    /// </summary>
    /// <param name="frames">The animations, from <see cref="ResourceHandle.Of{T}"/>.</param>
    /// <param name="animation">The one to play from the start.</param>
    [Component]
    public struct SpriteAnimator(ResourceHandle<SpriteFrames> frames, StringName animation = default)
    {
        /// <summary>The animations.</summary>
        public ResourceHandle<SpriteFrames> Frames = frames;

        /// <summary>The one that plays, or has come to its end.</summary>
        public StringName Animation = animation;

        /// <summary>How fast it plays; a negative one plays backwards, from the end.</summary>
        public float Speed = 1f;

        /// <summary>Stands still, and shows <see cref="Frame"/>.</summary>
        public bool Paused;

        /// <summary>The frame it shows. Writing it goes there.</summary>
        public int Frame;

        /// <summary>How much of the frame is over, from 0 to 1.</summary>
        public float Progress;

        internal StringName Shown; // what plays since the last step
        internal int ShownFrame = -1;
        internal ResourceHandle<SpriteFrames> ShownFrames;

        /// <summary>No animations yet.</summary>
        public SpriteAnimator()
            : this(default)
        {
        }

        /// <summary>Whether an animation that does not loop has come to its end, where it stays.</summary>
        public bool Finished { readonly get; internal set; }

        /// <summary>Plays <paramref name="animation"/>. The one that plays already goes on; one at its end starts again.</summary>
        /// <param name="animation">Its name.</param>
        /// <param name="speed">The <see cref="Speed"/>.</param>
        public void Play(StringName animation, float speed = 1f)
        {
            if (Finished && animation == Animation)
                Shown = default; // so that it starts
            (Animation, Speed, Paused) = (animation, speed, false);
        }
    }

    /// <summary>An animation of a <see cref="SpriteAnimator"/> that does not loop came to its end.</summary>
    /// <param name="Entity">The entity.</param>
    /// <param name="Animation">The animation.</param>
    public readonly record struct SpriteAnimationFinished(Entity Entity, StringName Animation);

    /// <summary>An animation of a <see cref="SpriteAnimator"/> went on from its start again.</summary>
    /// <param name="Entity">The entity.</param>
    /// <param name="Animation">The animation.</param>
    public readonly record struct SpriteAnimationLooped(Entity Entity, StringName Animation);
}

namespace MainframeEngine
{
    using MainframeEngine.Ecs;

    /// <summary>Plays the <see cref="SpriteAnimator"/>s of a world.</summary>
    internal sealed class SpriteAnimators(World world)
    {
        private static readonly ProfilerMarker s_marker = new("Sprite animators");

        private readonly Query _query = world.Query<SpriteAnimator, Sprite>();
        private readonly HashSet<(ResourceHandle<SpriteFrames>, StringName)> _reported = [];

        /// <summary>Plays on by <paramref name="delta"/> seconds.</summary>
        public void Advance(float delta)
        {
            if (_query.IsEmpty)
                return;
            using var scope = s_marker.Auto();
            var frames = default(ResourceHandle<SpriteFrames>);
            var name = default(StringName);
            var animation = default(SpriteAnimation);
            foreach (var chunk in _query)
            {
                var animators = chunk.Column<SpriteAnimator>();
                for (var i = 0; i < animators.Length; i++)
                {
                    ref var animator = ref animators[i];
                    if (animator.Animation.IsEmpty)
                        continue;
                    if (animator.Frames != frames || animator.Animation != name) // neighbours often play the same
                    {
                        (frames, name) = (animator.Frames, animator.Animation);
                        animation = frames.Value?.GetAnimation(name.Value);
                        if (animation is null && _reported.Add((frames, name)))
                            Log.Error($"[SpriteAnimator] there is no animation '{name}'.");
                    }

                    if (animation is not { FrameCount: > 0 })
                        continue;
                    var last = animation.FrameCount - 1;
                    if (animator.Shown != name || animator.ShownFrames != frames)
                    {
                        // One that a scene has standing still starts at the frame it says.
                        if (!animator.Paused || !animator.Shown.IsEmpty)
                            (animator.Frame, animator.Progress) = animator.Speed < 0f ? (last, 1f) : (0, 0f);
                        (animator.Shown, animator.ShownFrames, animator.ShownFrame, animator.Finished) = (name, frames, -1, false);
                    }

                    if (animator.Frame != animator.ShownFrame && animator.ShownFrame >= 0)
                        (animator.Progress, animator.Finished) = (animator.Speed < 0f ? 1f : 0f, false); // a system went there
                    animator.Frame = Math.Clamp(animator.Frame, 0, last);
                    if (!animator.Paused && !animator.Finished)
                        Play(ref animator, animation, chunk.Entities[i], delta);
                    if (animator.Frame == animator.ShownFrame)
                        continue;
                    animator.ShownFrame = animator.Frame;
                    if (!animation.TryGetFrame(animator.Frame, out var texture, out var region))
                        continue;
                    ref var sprite = ref chunk.Column<Sprite>()[i];
                    (sprite.Texture, sprite.Region) = (ResourceHandle.Of(texture), region);
                }
            }
        }

        private void Play(ref SpriteAnimator animator, SpriteAnimation animation, Entity entity, double seconds)
        {
            for (var turns = 0; seconds > 0 && turns <= animation.FrameCount; turns++) // a very fast one must not spin
            {
                var speed = SpriteClock.SpeedOf(animation, animator.Frame, animator.Speed);
                if (speed == 0)
                    return;
                switch (SpriteClock.Turn(animation, ref animator.Frame, ref animator.Progress, double.IsNegative(speed)))
                {
                    case SpriteTurn.Finished:
                        animator.Finished = true;
                        world.SendEvent(new SpriteAnimationFinished(entity, animator.Animation));
                        return;
                    case SpriteTurn.Looped:
                        world.SendEvent(new SpriteAnimationLooped(entity, animator.Animation));
                        break;
                }

                SpriteClock.Pass(ref animator.Progress, ref seconds, speed);
            }
        }
    }
}
