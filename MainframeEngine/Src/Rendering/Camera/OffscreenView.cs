using MainframeEngine.Ecs;

namespace MainframeEngine
{
    /// <summary>
    /// A picture that the engine draws beside the window's: a minimap, the screen of a security camera, a mirror, an item for the inventory
    /// (docs/rendering/camera-and-environment-of-entities.md#views-into-a-texture). It is drawn while an entity of the game has a
    /// <see cref="RendersTo"/> with it, and shows either the game's world through the camera of that entity, or the <see cref="World"/> of its own through the camera in there.
    /// </summary>
    public sealed class OffscreenView : Resource
    {
        private World? _world;

        /// <summary>A view of 512 by 512 pixels.</summary>
        public OffscreenView()
        {
        }

        /// <summary>A view of a size.</summary>
        /// <param name="width">See <see cref="Width"/>.</param>
        /// <param name="height">See <see cref="Height"/>.</param>
        public OffscreenView(int width, int height) => (Width, Height) = (width, height);

        /// <summary>Pixels.</summary>
        [Export(Range = "1,8192,1")]
        public int Width
        {
            get => Viewport.Width;
            set => Viewport.Width = value;
        }

        /// <summary>Pixels.</summary>
        [Export(Range = "1,8192,1")]
        public int Height
        {
            get => Viewport.Height;
            set => Viewport.Height = value;
        }

        /// <summary>What is where nothing else is (sRGB). A sky is drawn over it.</summary>
        [Export]
        public Color ClearColor { get; set; } = new(0.18f, 0.18f, 0.2f);

        /// <summary>Nothing is there instead of the <see cref="ClearColor"/>: for an item in front of whatever shows the picture. Such a view has no <see cref="PostProcessing"/>.</summary>
        [Export]
        public bool TransparentBackground
        {
            get => Viewport.TransparentBg;
            set => Viewport.TransparentBg = value;
        }

        /// <summary>When it is drawn. <see cref="SubViewportUpdateMode.Once"/> becomes <see cref="SubViewportUpdateMode.Disabled"/> once it is, and the picture stays.</summary>
        [Export]
        public SubViewportUpdateMode UpdateMode
        {
            get => Viewport.UpdateMode;
            set => Viewport.UpdateMode = value;
        }

        /// <summary>With the effects that the environment of its world has, and with <see cref="AntiAliasing"/>. Off, it has the engine's tonemap alone. Not in 2D.</summary>
        [Export]
        public bool PostProcessing
        {
            get => Viewport.PostProcessing;
            set => Viewport.PostProcessing = value;
        }

        /// <summary>With <see cref="PostProcessing"/>.</summary>
        [Export]
        public AntiAliasing AntiAliasing
        {
            get => Viewport.AntiAliasing;
            set => Viewport.AntiAliasing = value;
        }

        /// <summary>The picture, for a <see cref="Sprite"/>, a material or anything else that takes a texture. In the UI it is an image after <see cref="UiServer.RegisterTexture(string, OffscreenView)"/>.</summary>
        public Texture2D Texture => Viewport.GetTexture();

        /// <summary>
        /// A world of the view's own, which only it shows: for an item or a character without what is around it in the game. The first use makes it; from then on the view does not
        /// show the game's world. Spawn a scene in it, with a <see cref="CameraView"/> or a <see cref="CameraView2D"/> and lights. Clips, particles and transforms go on by
        /// themselves while the view is shown and the game is not paused. The systems of the game do not run in it, nor does physics.
        /// </summary>
        public World World => _world ??= NewWorld();

        /// <summary>Whether it shows a <see cref="World"/> of its own.</summary>
        public bool HasWorld => _world is not null;

        /// <summary>
        /// Copies the picture to the CPU after it is drawn next, and gives it to <paramref name="onCaptured"/> on the main thread a frame or two later: to keep the picture of an item in a
        /// texture of its own (<see cref="Texture2D.FromPixels"/>). Not in 2D, and nothing comes without a renderer or when the entity goes before that.
        /// </summary>
        /// <param name="onCaptured">Gets RGBA8 pixels, sRGB.</param>
        public void Capture(Action<FrameCapture> onCaptured) => Viewport.CaptureImage(onCaptured);

        /// <summary>
        /// What is seen at a pixel of the picture: <see cref="PickResult.Entity"/>, of the <see cref="World"/> that it shows. It is read back from the GPU, and there a couple of frames
        /// later on the main thread. Not in 2D; a miss while the view is not shown.
        /// </summary>
        /// <param name="x">From the left.</param>
        /// <param name="y">From the top.</param>
        public Task<PickResult> PickAsync(int x, int y) => Viewport.PickAsync(x, y);

        /// <summary>Everything that is seen in a rectangle of the picture, once each and in no order, without what is hidden behind it. Otherwise as <see cref="PickAsync"/>.</summary>
        /// <param name="x">Its left side.</param>
        /// <param name="y">Its top.</param>
        /// <param name="width">Pixels.</param>
        /// <param name="height">Pixels.</param>
        public Task<PickResult[]> PickRegionAsync(int x, int y, int width, int height) => Viewport.PickRegionAsync(x, y, width, height);

        /// <summary>Whether it is on a 2D canvas, as of the last frame.</summary>
        internal bool Is2D => Viewport.Disable3D;

        /// <summary>How often it was drawn since it is shown.</summary>
        internal long RenderCount => Viewport.RenderCount;

        /// <summary>What the renderers know it as; never in a tree.</summary>
        internal SubViewport Viewport
        {
            get
            {
                RenderLane.Join(); // drawing it reads its settings
                return field ??= new SubViewport { Name = "Offscreen view" };
            }
        }

        /// <summary>The entity it is drawn for.</summary>
        internal Entity Shown { get; set; }

        private static World NewWorld()
        {
            var world = new World();
            world.SetResource(world.Skeletons);
            world.SetResource(world.LabelTexts);
            world.SetResource(world.SpineFigures);
            world.SetResource<SceneEnvironment>(null!); // none, as in the game's
            return world;
        }
    }
}

namespace MainframeEngine.Ecs
{
    /// <summary>
    /// Has an <see cref="OffscreenView"/> drawn for as long as the entity lives. With a <see cref="CameraView"/>, or in 2D a <see cref="CameraView2D"/>, on the same entity the view
    /// shows the game's world through that, which then is no camera for the window. A view that has a world of its own needs neither.
    /// </summary>
    /// <param name="view">The view, from <see cref="ResourceHandle.Of{T}"/>. It can be drawn for one entity at a time.</param>
    [Component]
    public struct RendersTo(ResourceHandle<OffscreenView> view)
    {
        /// <summary>The view.</summary>
        public ResourceHandle<OffscreenView> View = view;

        internal int Slot; // in OffscreenViews, from 1
    }
}
