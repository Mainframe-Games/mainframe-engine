# Node patterns in 2.0

What each 1.x node pattern becomes in 2.0, and one entry per `MF2xxx` diagnostic. The entries follow the
[entry format](README.md#entry-format); each anchor is its diagnostic id.

The node tree is gone since [#381](https://github.com/Mainframe-Games/mainframe-engine/issues/381): code under **After** is what the engine has now.

## Node patterns to ECS

| 1.x pattern | 2.0 replacement | Sameness pitfall | Entry |
|---|---|---|---|
| `Node` subclass with `[Export]` fields | Component struct(s) with the same fields, and systems | Defaults must match: files omit default values | [MF2002](#MF2002) |
| `OnReady`, `OnEnterTree` | The system or [setup](../../engine/project-and-gamehost.md#a-game-of-systems) that spawns the entity; a system over a tag that it takes off again | A spawned entity is there after the next sync point, not at once | |
| `OnExitTree`, `Free` | `Commands.Despawn`, and what the despawning system does beside it | There is no callback: a system that keeps something for an entity asks whether it is still alive | |
| `OnProcess(gameTime)` | A system in `Update`; [`Res<ScheduleTime>`](../../engine/ecs.md#in-a-scene-tree) has the delta | Order was tree order and `ProcessPriority`; now schedule order | [MF2003](#MF2003) |
| `OnPhysicsProcess(delta)` | A system in `FixedUpdate` | Same 60 Hz tick, same step cap | [MF2003](#MF2003) |
| `OnInput(event)`, `OnUnhandledInput(event)` | A system reading [`ActionInput`](../../engine/ecs.md#input) events | The UI still consumes events first; a button needs an action in the input map; read in the next `Update`, not at once | |
| `GetWorld3D().DirectSpaceState`, `Camera3D.ProjectRayOrigin` in a node | `ResMut<PhysicsDirectSpaceState3D>`, `Res<SceneView>` | The camera is the last frame's; bodies are where the last step left them, also those that the game has moved since | [MF2011](#MF2011) |
| `[Signal]` events, `Connect`, `[SignalHandler]`, `ConnectFlags` | [Events](../../engine/ecs.md#events) between systems, or change detection | Signals fired at once; events are read later in the frame | [MF2005](#MF2005) |
| Groups (`AddToGroup`, `GetNodesInGroup`, `CallGroup`) | Tag components | Query order differs from group order | [MF2006](#MF2006) |
| `GetNode<T>(path)`, `FindChild`, `Owner`, `NodePath` exports | `Entity` fields set by the converter | A path resolved at run time to a node added later needs a lookup system | [MF2004](#MF2004) |
| `Node3D` and `Node2D`, `AddChild`, `Reparent` | [`Parent`](../../engine/transforms.md), `World.Hierarchy.ChildrenOf`, `LocalTransform`/`GlobalTransform`, in 2D `LocalTransform2D`/`GlobalTransform2D` | Propagation happens once per frame at a fixed point | |
| `PackedScene.Instantiate()` | A prefab spawned through `Commands` | Spawned entities appear at the next sync point | [MF2007](#MF2007) |
| `PackedScene.Pack`, `SceneSaver.Save` | [`EntityScene.FromWorld(…).Save`](../../assets/entity-scenes.md#saving) | Every component is written; there is no `Owner` that leaves some out | [MF2007](#MF2007) |
| `ISceneLoadable` | [`SceneTree.AddToSceneAsync`](../../assets/scene-serialization.md#a-part-made-by-code) with a function that makes entities on a worker | Show a `LoadingScreen` with it for the game to wait | |
| `SceneTree.InstantiateSceneAsync`, `SceneLoad.Scene` | `ResourceLoader.LoadThreaded<EntityScene>`, then `Spawn` | Spawn on the main thread or through `Commands` | |
| `RemovedNodeTypes`, `MissingNode` | A `[SerializedMigration]` on the component | A component that no type has is an error, not kept as it was | |
| `QueueFree`, `CallDeferred` | `Commands.Despawn`, [commands](../../engine/ecs.md#commands) at the next sync point; `SceneTree.CallDeferred` stays for other code | Commands run between systems, not at the end of the frame | |
| `ProcessMode`, `SetProcess` | The [pause](../../ui/ui-of-entities.md#a-pause-menu) stops `FixedUpdate` and `Update`; what goes on is a system in `PostUpdate`. A tag and `[Without]` switch single entities off | `SceneTreeTimer`s and tweens say with an argument whether they go on | |
| `SceneTree.CurrentScene`, `ChangeScene(Node)`, `NodeAdded`, `NodeRemoved`, `Find`, `NodeCount` | `SceneEntities` (names and the scene's path), `ChangeScene(EntityScene)`, [queries](../../engine/ecs.md), `World.EntityCount` | None | |
| `[Tool]`, `SceneTree.EditMode`, `SceneViewport.Simulation`, `ExportAttribute.Handle` and `NodeType` | None: there is no edit mode ([Editor phase-out](../../proposals/editor-phase-out.md)) | `Update` never runs in a tool that does not tick the tree | |
| `Node.CreateTween`, `Tween.BindNode` | [`SceneTree.CreateTween`](../../engine/scene-graph-and-nodes.md#tweens) with a `TweenMethod` that writes the component | A tween does not end with an entity: `Kill` it, or check that the entity is alive | |
| `Node.Atr`, `AtrN`, `OnLocaleChanged`, `AutoTranslateMode` | Labels, markers and the UI [translate by themselves](../../localization/localization.md#scene-strings); `Tr` elsewhere, `SceneTree.LocaleChanged` | None | |
| `SubViewport`, `Texture2D.FromViewport` | [`OffscreenView`](../../rendering/camera-and-environment-of-entities.md#views-into-a-texture) and its `Texture` | Its own world is `OffscreenView.World` | |
| `AudioServer.PlayOneShot(…, processMode)` | `PlayOneShot(…, whilePaused)` | `WhenPaused` and `Disabled` have no counterpart | |
| `NodeTypeInfo`, `SignalInfo`, `TypeRegistry.CreateNode` | `ResourceTypeInfo`, for resources only; `ComponentSchema` for components | None | |
| `Session.Node`, `NodeType`, `Callback` of a `CrashReport` | `System` and `Schedule` ([Crash reporting](../../tools/crash-reporting.md#capture-points)) | A tool that reads `report.json` finds `system` and `schedule` | |
| `RequestTree` and `Tree` of the editor link | `RequestEntities` and `RequestEntity` | Protocol 9 | |
| Autoloads | What the game's [setup](../../engine/project-and-gamehost.md#a-game-of-systems) makes: resources, entities and systems | The setup runs after a start scene of entities is loaded, not before | [MF2014](#MF2014) |
| A `float` delta | A `double`: [`(float)`](../../engine/double-precision.md#time) where a float is needed, `ScheduleTime.Elapsed` for a clock | Last digits differ | [MF2015](#MF2015) |
| `Timer` | [`Countdown`](../../engine/ecs.md#countdowns) | `TimedOut` for one step instead of a signal | `mfe scene upgrade`, with `Autostart` |
| `StaticBody3D`, `RigidBody3D`, `AnimatableBody3D`, `CollisionShape3D` and their 2D twins | [`Body3D`, `Collider3D`, `BodyVelocity3D`](../../physics/physics.md#bodies-of-entities), `Body2D` and so on | One collider for a body: several shapes are a `CompoundShape3D`. `Freeze` is another `Mode`; `Teleport` is a written `LocalTransform`; `ApplyImpulse` is on the space, or a changed velocity; the drawn place is in `GlobalTransform` | `mfe scene upgrade` |
| `CharacterBody3D`, `CharacterBody2D`, `MoveAndSlide` | [`Character3D`, `Character2D`](../../physics/physics.md#characters-of-entities) on a kinematic body; a system writes its velocity in `FixedUpdate` | The step after the system moves it, so `OnFloor` and the others are of the step before. `Velocity` has gravity added by the system, as before | `mfe scene upgrade`; the system is the game's |
| `GetSlideCollision`, `KinematicCollision3D`, `KinematicCollision2D` | `Floor`, `FloorNormal`, `WallNormal` of the character, or [`ContactBegan`](../../physics/physics.md#contacts-and-triggers-of-entities) events | Hits are not listed one by one | By hand |
| `Area3D`, `Area2D` | [`Trigger3D`, `Trigger2D`](../../physics/physics.md#contacts-and-triggers-of-entities) with a collider; `TriggerEntered` and `TriggerExited` events | Read later in the frame; a trigger does not notice other triggers | `mfe scene upgrade` |
| `BodyEntered` and `BodyExited` of a `RigidBody3D` or `RigidBody2D`, `ContactMonitor` | `ReportsContacts` on the body, [`ContactBegan` and `ContactEnded`](../../physics/physics.md#contacts-and-triggers-of-entities) | Read later in the frame | `mfe scene upgrade` |
| `PhysicsServer3D.Spaces`, `FindSpace`, a world of physics for each viewport | `PhysicsServer3D.Space`, `PhysicsServer2D.Space` | There is one space; `ObjectCount` counts entities | |
| `IFixedStepServer.BeforeFixedSteps`, `AfterFixedSteps` | A system in `PreUpdate`, or `FixedStep` alone | The time left over is `SceneTree.PhysicsInterpolationFraction` | |
| `PhysicsSettings3D.SolverIterations`, `RelaxationIterations`, `MultiThreaded`, `Deterministic` | `VelocitySteps`, `PositionSteps`; the last two are gone | 3D physics is Jolt: bodies rest, stack and spring a little differently | [MF2010](#MF2010) |
| `Collider` and `Shape` of `RayHit3D`, `ShapeCastHit3D` and their 2D twins; `IntersectShape` with a list of nodes | `Entity`; a list of entities | The part of a compound shape is not named | [MF2011](#MF2011) |
| `AnimationPlayer` | [`Animator`](../../animation/entities.md#clips) | A system writes the clip's name. Property tracks set [fields of components](../../animation/entities.md#values), audio tracks play the target's emitter, method tracks are `ClipEvent`s for a system to read | `mfe scene upgrade` |
| `Skeleton3D`, `MeshInstance3D.Skeleton` and `Skin`, `BoneAttachment3D` | [`Skeleton`](../../animation/entities.md#a-skeleton) of a `Rig`, `Skinned`, `BoneAttachment` | Poses are read and written on the `SkeletonPose` of `Skeletons.PoseOf`, not on a node; `SkeletonUpdated` is gone: bones are worked out after `PostUpdate` | `mfe scene upgrade` |
| `RootMotionTrack`, `CharacterBody3D.ApplyRootMotion` | `Animator.RootBone` with `FixedStep`, and a [system](../../animation/entities.md#clips) that moves the body | The game's system adds gravity, as the game's node did | `mfe scene upgrade`; the system is the game's |
| `[AnimationMethod]` and `MethodTrack` | A system that reads [`ClipEvent`](../../animation/entities.md#values) | Read later in the frame, not called while the clip moves; arguments come as JSON | |
| `AnimationPlayer.BlendTimes`, `Queue`, `GetSyncState` | `Animator.Blend` set with the clip, `Next`, `Clip` with `Position` and `Seek` | One clip waits, not a list | |
| `HumanoidRig(Skeleton3D, …)`, `HumanoidMap.Detect(Skeleton3D, …)`, `ClipSampler`, `TwoBoneIk`, `BvhImport.ToSkeleton` | The same with a `SkeletonPose`, from `Rig.CreatePose()`; `BvhImport.ToRig` | Metres per unit is an argument, not the node's scale | |
| `TwoBoneIk3D` | [`BoneIk`](../../animation/entities.md#ik), an entity per limb | Solved after `PostUpdate`; chains of nodes are gone | `mfe scene upgrade` |
| `ProceduralLocomotion3D` | [`Walker`](../../animation/entities.md#walking) on the body, `WalkerSettings` | The same steps; signals are events; `JointsRoot` and its joint paths are `WalkerJoint`s; it falls with the `Ragdoll` of its skeleton, which nothing has to link | `mfe scene upgrade` |
| `UiLayer`, `UiDocument`, data models | [`UiPage`](../../ui/ui-of-entities.md), values that systems set, `UiAction` events | Elements get an `action` attribute instead of a handler; the data model is called `page` | `mfe scene upgrade` |
| `PhysicalBoneSimulator3D`, `PhysicalBone3D` | [`Ragdoll`](../../animation/entities.md#ragdolls) on the skeleton, a body entity with a `RagdollBone` per bone | `Simulated` in place of start and stop; joint limits are measured from the rest pose | `mfe scene upgrade` |
| `Ragdoll3D` | A `Rig` with a bone per part, a `Skeleton` and a [`Ragdoll`](../../animation/entities.md#ragdolls), each part a body with a `RagdollBone` | For a body without drives, plain bodies with a `BodyJoint3D` between them are enough | By hand; the converter reports it |
| `SpineNode`, `SpineSprite` | [`SpineFigure`](../../2d/spine.md) with a `SpineModel`; `SkeletonOf` and `StateOf` of the resource `SpineFigures` | A system writes the clip's name; signals are `ClipEvent` and `ClipFinished`; drawn far to near, not in tree order | `mfe scene upgrade` |
| `Label3D` | [`TextLabel`](../../ui/labels-of-entities.md) with a `LabelStyle`; text made up at run time in `LabelTexts` | None for unshaded labels; no light and no shadow | `mfe scene upgrade` |
| `DirectionalLight3D`, `OmniLight3D`, `SpotLight3D` | [`DirectionalLightSource`, `OmniLightSource`, `SpotLightSource`](../../rendering/lights-of-entities.md#lights) | A light is off with `Energy` 0; it has no `Visible`. Shadow settings are in `Shadow` | `mfe scene upgrade` |
| `Decal` | [`DecalProjector`](../../rendering/lights-of-entities.md#decals) with a `DecalSettings` | None | `mfe scene upgrade` |
| `ReflectionProbe3D` | [`ReflectionProbe`](../../rendering/reflection-probes.md) | `UpdateMode` `SunStep` is `FollowsSun` | `mfe scene upgrade` |
| `WorldEnvironment` | The world's resource [`SceneEnvironment`](../../rendering/camera-and-environment-of-entities.md#environment), in a scene file its `environment` | One for a world, not the first of several | `mfe scene upgrade` |
| `GpuParticles3D` | [`ParticleEmitter3D`](../../rendering/particles-3d.md#particleemitter3d) with a `ParticleEffect3D`; `SceneTree.EmitParticle` and `GetParticles` | `Finished` is true for one frame instead of a signal; `DrawOrderEnum` is `ParticleDrawOrder`, `EmitFlags` is `ParticleEmitFlags` without `Custom` | `mfe scene upgrade` |
| `Path3D`, `PathFollow3D` | A `Curve3D` and a [`PathFollower3D`](../../navigation/paths.md#pathfollower3d) that is a child of the entity where the path was | Signals are its `Event`; `HOffset` and `VOffset` are `Offset` | `mfe scene upgrade` |
| `Grid3D` | [`ReferenceGrid`](../../rendering/scene-grid.md) | None | `mfe scene upgrade` |
| `Marker3D` | An entity with a `LocalTransform` | The editor's cross is not drawn | `mfe scene upgrade` |
| `RayCast3D` | A system that calls [`PhysicsDirectSpaceState3D.RayCast`](../../physics/physics.md#rays) | It answers at once, also outside a physics step | By hand |
| `InputRebinder` | The resource [`InputRebinding`](../../input/cameras-and-input.md) | `TryTake` instead of signals; `AxisThreshold` is fixed at 0.6 | By hand |
| `Joint3D`, `Joint2D` and their types | [`BodyJoint3D`, `BodyJoint2D`](../../physics/physics-joints.md#joints-of-entities) with a `Kind`; `JointAxes3D` for six axes, `JointPull2D` for a `MotorJoint2D` or a soft weld | Paths are entities, angles radians; `Broken` is a field and `JointBroke` an event, `Rebuild()` is `Broken = false`; measured values are in a `JointState` | `mfe scene upgrade` |
| `DayNightCycle` | [`DayCycle`](../../rendering/lights-of-entities.md#day-and-night) with the entities of its sun and moon | `DayAmbient` is a setting instead of read from the environment | `mfe scene upgrade` |
| `AudioPlayer`, `AudioPlayer2D`, `AudioPlayer3D` | [`AudioEmitter`, `AudioEmitter2D`, `AudioEmitter3D`](../../audio/audio.md#emitters) | `Autoplay` is `Playing`, which is false once the sound has ended (`Finished`); a sound that finds or keeps no voice plays on unheard instead of ending ([virtual voices](../../audio/audio.md#virtual-voices)); overlapping sounds (`MaxPolyphony`) are `AudioServer.PlayOneShot`; no `Custom` attenuation | `mfe scene upgrade` |
| `AudioListener3D` | [`AudioListener`](../../audio/audio.md#the-listener-as-an-entity) with a `Priority` | `MakeCurrent()` is `Enabled` or a higher `Priority` | `mfe scene upgrade` |
| `AdaptiveMusicPlayer` | [`MusicPlayer`](../../audio/adaptive-music.md#music-as-an-entity); parameters, sections and stingers through the resource `MusicPlayers` | `Autoplay` is `Playing`; signals are `MusicEvent`s | `mfe scene upgrade` |
| `MeshInstance3D`, `GeometryInstance3D` | [`MeshInstance`](../../rendering/render-world.md#entities) with handles to the mesh and one material; `VisibilityRangeBegin`, `End` and the margins are a `VisibilityRange` | `Visible` is not taken from a parent. `VisibilityRangeFadeMode` is gone: a margin fades. No `CustomAabb` and no `Draw` to override | `mfe scene upgrade` |
| `Sprite3D` | A `MeshInstance` with a `QuadMesh` and an unshaded material, and a [`FacesCamera`](../../rendering/render-world.md#billboards) for `Billboard` | None | `mfe scene upgrade` |
| `MultiMeshInstance3D` | [`MultiMeshInstance`](../../rendering/render-world.md#multimeshes); the `MultiMesh` stays | None | `mfe scene upgrade` |
| `Camera3D` | [`CameraView`](../../rendering/camera-and-environment-of-entities.md#camera); `ProjectRay`, `UnprojectPosition` and `Project` are on `CameraProjection` | `Current` is `Priority` and `Enabled`; `GetFrustum()` is `new Frustum(view * projection)` | `mfe scene upgrade` |
| `PickResult.Node`, `TryGetPickRegionResult(handle, nodes)` | [`PickResult.Entity`](../../rendering/materials-and-meshes.md#picking-object-ids), a list of entities | None | By hand |
| `Sprite2D`, `ZIndex`, `YSortEnabled` | [`Sprite`](../../2d/sprites-of-entities.md) with a `DrawOrder`; material, filter and light mask in a `CanvasLook` | Colour, visibility, z and material are not taken from a parent | `mfe scene upgrade` |
| `AnimatedSprite2D` | [`SpriteAnimator`](../../2d/sprites-of-entities.md#animation) beside the `Sprite` | A system writes the animation's name; signals are events | `mfe scene upgrade` |
| `Camera2D` | [`CameraView2D`](../../2d/sprites-of-entities.md#camera); the mouse on the canvas through `CanvasView` | Moves once a frame, after transforms; no `DragHorizontalOffset` | `mfe scene upgrade` |
| `CanvasLayer` | `DrawOrder.Layer`; an entity to move what is on it | None, but for `FollowViewportEnabled`, which has no counterpart | `mfe scene upgrade` |
| `OnDraw` of a `Node2D` | A [`CanvasDrawing`](../../2d/sprites-of-entities.md#drawings) class with the same `OnDraw`, shown by a `Drawing` | Its properties do not redraw it: call `QueueRedraw` | |
| `Polygon2D`, `Label2D` | `Drawing` with a `PolygonDrawing`; [`TextLabel`](../../2d/sprites-of-entities.md#text) with a `LabelStyle` | Centred text may be a pixel off | `mfe scene upgrade` |
| `TileMapLayer` | [`TileLayer`](../../2d/tile-maps.md#entities) with a `TileMap`, which has the methods for cells | Entities that share a map share what is painted; hits name the entity | `mfe scene upgrade` |
| `GpuParticles2D` | [`ParticleEmitter2D`](../../2d/sprites-of-entities.md#particles) with a `ParticleEffect2D` | With `Seed` 0 each one looks different; `Finished` is true for one frame instead of a signal | `mfe scene upgrade` |
| `NavigationRegion2D`, `NavigationRegion3D`, `NavigationLink2D` | [`WalkableArea2D`, `WalkableArea3D`, `PathLink2D`](../../navigation/navigation.md#ground-of-entities) | `Bake()` is [`GroundBaker.Bake`](../../navigation/navigation.md#baking-from-entities), with a query instead of a group; `LinkReached` is `PathAgent2D.Link` | `mfe scene upgrade` |
| `NavigationGrid2D`, `NavigationGrid3D` | [`WalkableGrid2D`, `WalkableGrid3D`, for a tile map `WalkableTiles2D`](../../navigation/navigation.md#ground-of-entities) | Doors are changed in the `NavigationGridData`, for all grids that share it; no `BakeOnReady`: bake when the level is there. A game's own `INavigationGridBaker` becomes code that fills a `NavigationGridData` | `mfe scene upgrade` |
| `NavigationAgent2D`, `NavigationAgent3D` | [`PathAgent2D`, `PathAgent3D`](../../navigation/navigation.md#paths-of-entities) on the body itself; `AvoidanceAgent2D` | `State` instead of signals. Paths are always searched on the job workers: `PathMode`, `AsyncAgentsByDefault` and `asyncAgents` in the project file are gone. Converted ones without a target start with `Active` off | `mfe scene upgrade` |
| `NavigationObstacle2D` | [`AvoidanceObstacle2D`](../../navigation/navigation.md#avoidance-of-entities), with an `Outline` for `Vertices` | `AffectNavigationMesh` is `CutsGround` | `mfe scene upgrade` |
| `PointLight2D`, `CanvasModulate`, `CanvasEnvironment` | [`CanvasLight`](../../2d/sprites-of-entities.md#lights); `SceneEnvironment.Canvas` | The tint is for layer 0 only | `mfe scene upgrade` |
| `CanvasGroup`, `ClipChildren` | [`SpriteGroup`](../../2d/sprites-of-entities.md#groups), with `Clips` for a clip | `FitMargin` is `Margin`, `SelfModulate` its `Color` | `mfe scene upgrade` |
| `Skeleton2D`, `Bone2D` | [`CanvasBone` on each bone, `CanvasSkin` on the drawing](../../2d/sprites-of-entities.md#bones) | Bones have a number instead of a path; no `Length` or `BoneAngle` | `mfe scene upgrade` |
| `Path2D`, `PathFollow2D` | A `Curve2D` and a [`PathFollower2D`](../../navigation/paths.md#pathfollower3d) that is a child of the entity where the path was | Signals are its `Event`; `HOffset` and `VOffset` are `Offset` | `mfe scene upgrade` |
| `RemoteTransform2D` | A `Parent`, or a system that copies the place; for a bone that a body moves, the `CanvasBone` on the body | None |  |
| `Marker2D` | An entity with a `LocalTransform2D` | The editor's cross is not drawn | `mfe scene upgrade` |
| `Visible`, `Modulate`, `TopLevel`, `Material` and the other members that `Node2D` had from `CanvasItem`; its `Draw` signal | The fields of the component that is drawn, its `DrawOrder` and its `CanvasLook`; an entity without a `Parent` for `TopLevel` | None |  |
| `SceneViewport.RootCanvas`, `CanvasLayers`, `CanvasEnvironment`, `ActiveCamera2D`; `CanvasCuller`, `CanvasFrame.Append` | `EntityCanvas` and the resource `CanvasView` | What was drawn is in `CanvasServer.Frame` |  |
| `UiMarkerHost`, `UiMarker3D` | A page with a [`MarkerBoard`](../../ui/ui-of-entities.md#markers), `UiMarker` with a `MarkerStyle` | A marker that moves an element of a page has no counterpart, nor have `ScreenEntered` and `ScreenExited`; `DefaultSource` is `MarkerBoard`'s | `mfe scene upgrade` |
| `[Replicated]` members and `[Rpc]` methods of nodes, `MultiplayerSpawner`, `MultiplayerSynchronizer`, `NetworkNode` | [`Networked` and `[Replicated]` components](../../networking/replication-of-entities.md), messages that systems read as events | A client that calls the server sends a message, read at the start of the next frame | [MF2013](#MF2013) |
| `SettingsMenu`, `LoadingScreen`, `CrashPrompt` as nodes | The same classes without a node; systems use `SettingsScreen` | None | [MF2012](#MF2012) |
| `UiPanel3D` | A page with a [`UiPanel`](../../ui/ui-of-entities.md#panels) | One document each; `PanelInputMode.Manual` and the `Push` methods have no counterpart; `UiServer.HoveredPanel` and `FocusedPanel` are `UiPages.PointedAt` and `Focused` | `mfe scene upgrade` |
| `Terrain3D` | [`Terrain`](../../worlds/terrain.md#terrains-of-entities); queries and edits on the `TerrainGround` of the resource `Terrains` | It is there from the next frame, not from `OnReady`; neighbours are found by themselves; objects are prefabs with a `ScatteredObject` instead of nodes with an `ITerrainObject` | `mfe scene upgrade` |
| `River3D`, `Ocean3D`, `SprayCards3D` | [`River`, `Ocean`, `SprayCards`](../../worlds/water.md#water-of-entities); carving and speeds through the resource `Rivers`, `GetWorld3D().Water` is `Res<WaterQueries>` | `Recarve()` is `Carve` again; no `Regenerated` signal: a change shows in the same frame | `mfe scene upgrade` |
| `Tree3D`, `TreeScatter` | [`TreeInstance` of a `TreeSpecies`, `Forest` of `TreePlacements`](../../worlds/procedural-trees.md#trees-of-entities); `TreeScatter.VariantOf` is `TreePlacements.VariantOf` | `SetPlacements` is `TreePlacements.Set`; `Bake()` is on the species; a ray names the entity of a trunk, whose `Parent` is the tree or forest | `mfe scene upgrade` |
| `LightProbeVolume` | [`LightProbes` with a `LightProbeBake`](../../rendering/lights-of-entities.md#baking-probes); `Bake`, `Invalidate` and the like on the resource `LightProbeBakes` | Only entities are baked, no nodes; signals are the events `LightProbesBaked` and `LightProbesRebaked`; bake once again after the upgrade | `mfe scene upgrade` |
| `Tr`, `SaveServer`, `AudioServer`, `ContentFiles`, `Jobs` | Unchanged | Save payloads that store node paths need a step in the game's `SaveSchema` | |
| `Engine.OnUpdate`, `OnShadowPass`, `OnRenderMainPass` | Systems; nodes in 1.3 | Hook order differs from system order | [MF2008](#MF2008) |

## Replacements that exist in 1.3

These are warnings in 1.3: the replacement is there, so switch before the port.

<a id="MF2001"></a>

### MF2001: Random numbers come from GameRandom

**Why:** `Random.Shared` and `new Random()` give other numbers every run, so a seeded run or an input replay cannot
repeat, and a 1.3 baseline cannot be compared with 2.0.

**Before:**

```csharp
var roll = Random.Shared.Next(6);
```

**After:**

```csharp
var roll = GameRandom.Next(6);
```

**Automated:** on 1.3 no: the analyzer finds every place, and the change is by hand. [`mfe upgrade --to 2.0`](converting.md) replaces `Random.Shared`. `new Random(seed)` with your own seed is
fine and is not reported.

**Sameness:** the numbers differ from the old ones once, by design. After the change, the same `--seed` gives the same
numbers on every run ([seeded runs](../../input/input-replay.md#seeded-runs)).

<a id="MF2008"></a>

### MF2008: The legacy Engine hooks become systems

**Why:** `Engine.OnUpdate`, `OnShadowPass` and `OnRenderMainPass` date from before the scene tree. The tree and the
render server do all three jobs since 1.0. They are marked `[Obsolete]` in 1.3 and gone in 2.0. In 1.3, overriding one
reports `CS0672` and calling `base.OnUpdate(...)` reports `MF2008`; in 2.0 both are the compile error `CS0115` or `CS0117`.

**Before:**

```csharp
public sealed class Game(in EngineOptions options) : Engine(options)
{
    protected override void OnUpdate(in GameTime gameTime) => _spawner.Update(gameTime.DeltaTime);

    protected override void OnRenderMainPass(in GameTime gameTime) => _marker.Draw(Camera, Lights);
}
```

**After:**

```csharp
public static partial class Spawning
{
    [System]
    static void Spawn(ResMut<Spawner> spawner, Res<ScheduleTime> time, Commands commands) { /* the body of OnUpdate */ }
}
```

In 1.3 a node takes over first: an autoload for game-wide logic ([MF2014](#MF2014) has what becomes of it), and a visual node for hand-drawn geometry
(`MeshInstance3D`, `Sprite3D`, `SpineNode`), which is an entity with a `MeshInstance` or a `SpineFigure` in 2.0: the render server draws it and its shadows. A `GameHost` game
never needed the hooks.

**Automated:** no.

**Sameness:** `OnUpdate` ran before every node's `OnProcess`. In 1.3, make the node that takes over the first autoload when other nodes read what it writes; in 2.0, order
the systems with `[Before]` and `[After]`.

<a id="MF2009"></a>

### MF2009: Legacy file names are gone from code

**Why:** the names from before the `.mf` prefix (`.mscene`, `.mres`, `.meta`, `.mmusic`, `.msong`, `.msave`, `.probes`,
`.spvlock`, `.layout.json`) are read by 1.x only. 2.0 reads the `.mf` names. `FileExtensions.Legacy` and
`FileExtensions.LegacyOf` are marked `[Obsolete]` in 1.3 and gone in 2.0, and `FileExtensions.Matches` compares the
current name only.

**Before:**

```csharp
var isScene = path.EndsWith(FileExtensions.Scene) || path.EndsWith(FileExtensions.LegacyOf(FileExtensions.Scene)!);
```

**After:**

```csharp
var isScene = path.EndsWith(FileExtensions.Scene);
```

**Automated:** `mfe upgrade` renames the files and rewrites the paths inside scenes, resources, `project.mfproj` and
string literals in `.cs` files ([Files and formats](files.md#legacy-file-names)). Code that names
`FileExtensions.Legacy` is changed by hand.

**Sameness:** none once the files are renamed: 1.3 reads both names, and the content does not change. Run `mfe upgrade`
before the game runs on 2.0: an old scene is not found there, and 2.0 gives an asset with an old `x.png.meta` no UID (it
logs an error) until the sidecar is renamed. Players' `.msave` files are still read.

## Readiness: replacements that arrive with 2.0

These are information in 1.3. Nothing has to change yet; the list from `mfe upgrade --check` is the worklist of the
port.

<a id="MF2002"></a>

### MF2002: A Node subclass becomes components and systems

**Why:** a node holds its data and its behaviour in one heap object, reached through a virtual call. 2.0 stores the data
in packed component structs and runs the behaviour as systems over them, which is what lets it scale and run on the job
workers.

**Before:**

```csharp
public partial class Robot : Node3D
{
    [Export] public float Speed { get; set; } = 2f;
}
```

**After:**

```csharp
[Component]
public struct Robot()
{
    public float Speed = 2f;
}
```

**Automated:** [`mfe upgrade --to 2.0`](converting.md) makes the component, gives it the values that scenes had, and puts the old code in comments beside it. The behaviour is ported by hand.

**Sameness:** defaults must match exactly, because files omit values that equal the default.

<a id="MF2003"></a>

### MF2003: OnProcess and OnPhysicsProcess become systems

**Why:** a callback per node is a virtual call and a cache miss per node. A system runs once over all the components
it asks for.

**Before:**

```csharp
protected override void OnPhysicsProcess(float delta) => Position += Velocity * delta;
```

**After:**

```csharp
[System(Schedule.FixedUpdate)]
static void Move(ref LocalTransform place, in Velocity velocity, Res<ScheduleTime> time) =>
    place.Translation += velocity.Value * time.Value.Delta;
```

**Automated:** [`mfe upgrade --to 2.0`](converting.md) makes a system for each callback, with the old body in a comment. The body is ported by hand.

**Sameness:** `OnPhysicsProcess` keeps its 60 Hz tick and step cap. The order changes: nodes ran in tree order and by
`ProcessPriority`, systems run in schedule order. When one type relied on another running first, say so with an
explicit order between their systems.

<a id="MF2004"></a>

### MF2004: GetNode paths become entity references

**Why:** a node path is a string walked through the tree at run time. An entity reference is a value, checked when the
scene is converted.

**Before:**

```csharp
var hud = GetNode<Hud>("../Hud");
```

**After:** an `Entity` field on the component, which a scene file fills in by name, `Res<SceneEntities>` for an entity of the scene by name, or a query for the
component the code was looking for.

**Automated:** [`mfe upgrade --to 2.0`](converting.md) turns `NodePath` exports into `Entity` fields, with the entities that scenes named. Paths in code are in its worklist and ported by hand.

**Sameness:** a path resolved at run time could find a node that was added later. An entity reference cannot; that
case needs a query.

<a id="MF2005"></a>

### MF2005: [Signal] events become event queues

**Why:** a signal calls its handlers at once, wherever it is raised, which fixes the order of work and keeps it on one
thread. A 2.0 event is written to a queue and read by the systems that want it.

**Before:**

```csharp
[Signal] public event Action<int>? Damaged;
```

**After:** an event struct (`readonly record struct Damaged(Entity Target, int Amount)`) that one system sends with an
`EventWriter<Damaged>` and others read with an `EventReader<Damaged>` ([Events](../../engine/ecs.md#events)), or change detection on the component the signal described.

**Automated:** [`mfe upgrade --to 2.0`](converting.md) makes an event struct for each signal, and lists the connections stored in scenes. Sending and reading are by hand.

**Sameness:** handlers no longer run before the line after the raise. Code that reads a handler's result straight
after raising the signal must move into a system that runs after the readers.

<a id="MF2006"></a>

### MF2006: Groups become tag components

**Why:** a group is a string looked up in a dictionary of node lists. A tag component makes the same set a query, with
no string and no list to keep.

**Before:**

```csharp
AddToGroup("enemies");
foreach (var enemy in Tree!.GetNodesInGroup("enemies")) { /* ... */ }
```

**After:** an empty `struct Enemy` on the entity, and a query over it.

**Automated:** [`mfe upgrade --to 2.0`](converting.md) gives entities a tag for each group that a scene put them in (`"enemies"` is `EnemiesGroup`). Groups in code are in its worklist and ported by hand.

**Sameness:** a query's order is not a group's order (groups list nodes in the order they joined). Sort when the order
matters.

<a id="MF2007"></a>

### MF2007: PackedScene.Instantiate becomes a prefab spawn

**Why:** `Instantiate` builds a node tree at once on the calling thread. 2.0 spawns a prefab through the command
buffer, which is what lets systems run in parallel.

**Before:**

```csharp
var bullet = BulletScene.Instantiate<Bullet>();
bullet.Position = muzzle;
AddChild(bullet);
```

**After:**

```csharp
var bullet = ResourceLoader.Load<EntityScene>("Assets/Scenes/Bullet.mfscene"); // once
commands.Spawn(bullet.Prefab, new LocalTransform(muzzle));                      // from a system
```

`PackedScene` and `SceneSaver` are gone, and `ResourceLoader` reads only [scenes of entities](../../assets/entity-scenes.md). A model file loads as an `EntityScene` too.

**Automated:** [`mfe upgrade --to 2.0`](converting.md) converts the files, and turns `PackedScene` exports into `ResourceHandle<EntityScene>`. The engine refuses a scene that is still of nodes. Calls in code are ported by hand.

**Sameness:** a spawned entity appears at the next sync point, not on the next line. Set its starting values in the
spawn command, and do not read it back in the same system.

## Changes without a 1.3 replacement

<a id="MF2010"></a>

### MF2010: 3D physics runs on Jolt

**Why:** Jitter2 made one shape per terrain triangle, had a thread pool of its own and could not promise the same result on two machines. Jolt
([Physics › Jolt](../../physics/physics.md#jolt)) steps on the engine's job workers, is ready with a large terrain in milliseconds and gives the same
result on every platform.

**Before:**

```csharp
settings.Physics.Physics3D.SolverIterations = 9;
settings.Physics.Physics3D.RelaxationIterations = 4;
settings.Physics.Physics3D.Deterministic = true;
```

**After:**

```csharp
settings.Physics.Physics3D.VelocitySteps = 15;
settings.Physics.Physics3D.PositionSteps = 2;
```

**Automated:** `mfe upgrade` converts `project.mfproj` (format 9): 6 solver iterations become 10 velocity steps and 4 relaxation iterations become 2 position
steps, other numbers in proportion. Code that sets them is changed by hand. Bodies, shapes, joints, queries and signals keep their names and meaning.

**Sameness:** a body's path matches until it touches something; piles and thrown props end up elsewhere. What to look at:

- resting bodies sink up to 2 cm into what they rest on (1 cm before);
- `SubstepCount` above 1, set for ragdolls or strong springs, is often no longer needed: try 1;
- joint springs, breaking forces and ragdoll strengths tuned to the last percent.

<a id="MF2011"></a>

### MF2011: A physics hit is an entity

**Why:** bodies are [components of entities](../../physics/physics.md#bodies-of-entities) in 2.0, so a ray has no node to name.

**Before:**

```csharp
if (GetWorld3D()!.DirectSpaceState.RayCast(from, to, out var hit, exclude: this) && hit.Collider is Enemy enemy)
    enemy.Damage(10);
```

**After:**

```csharp
[System(Schedule.FixedUpdate)]
static void Shoot(Entity self, in Gun gun, ResMut<PhysicsDirectSpaceState3D> space, EventWriter<Damaged> damaged)
{
    if (space.Value.RayCast(gun.From, gun.To, out var hit, exclude: self))
        damaged.Send(new Damaged(hit.Entity, 10)); // a system of the enemies reads it
}
```

**Automated:** no; code that uses `Collider` does not compile. The same goes for `ShapeCastHit3D`, the 2D types, and `IntersectShape` and `IntersectPoint`, which fill a `List<Entity>`.

**Sameness:** a query sees the bodies as the last step left them. In 1.x it also saw static and dynamic bodies where the game had moved them since.

<a id="MF2012"></a>

### MF2012: The settings menu, the loading screen and the crash prompt are no nodes

**Why:** nodes go in 2.0, and games of systems need these screens too ([Screens of the engine](../../ui/game-ui.md#screens-of-the-engine)). Opening, closing and following them
is as before. What they had from the nodes `UiDocument` and `UiLayer` moved.

**Before:**

```csharp
var menu = SettingsMenu.Open(Tree);
menu.GetElementById("settings");
menu.Layer!.ScaleMode = UiScaleMode.Dpi;

var screen = new LoadingScreen { Source = "Assets/UI/loading.rml", Title = "My Game" };
Tree.Root.AddChild(screen);
screen.TreeExited += Begin;
```

**After:**

```csharp
var menu = SettingsMenu.Open(Tree);
menu.View.GetElementById("settings");
menu.Screen.ScaleMode = UiScaleMode.Dpi;

var screen = new LoadingScreen("Assets/UI/loading.rml") { Title = "My Game" };
screen.ShowIn(Tree);
screen.Closed += Begin;
```

**Automated:** no; the compiler reports each use. `SettingsMenu.LayerName` and `CrashPrompt.LayerName` are gone: use `SettingsMenu.Find`. `LoadingScreen` can no longer be
derived from: restyle its document. A scene file cannot contain one any more.

**Sameness:** they look the same. They now see input before every node, also before one with `InputBeforeUi`.

<a id="MF2013"></a>

### MF2013: Entities are replicated instead of nodes

**Why:** nodes go in 2.0. The server's entities are on every client by themselves when they have a `Networked`
([Replication of entities](../../networking/replication-of-entities.md)), and what was a method that ran on another peer is a message that systems read.

**Before:**

```csharp
public sealed class Ship : Node3D
{
    [Replicated(Interpolate = true)] public Vector3 NetPosition { get => Position; set => Position = value; }
    [Replicated] public int Hull { get; set; } = 100;

    [Rpc(RpcMode.Authority)] public void Thrust(Vector3 way) => NetPosition += way;
}

mp.RegisterScene("Assets/Scenes/Ship.mfscene");
var ship = mp.Spawn<Ship>(shipScene, authority: peer);
myShip.RpcThrust(way);
```

**After:**

```csharp
[Component, Replicated] public struct Hull { public int Points = 100; public Hull() { } }   // its place needs nothing

public struct Thrust : INetworkTransferable { public uint Ship; public Vector3 Way; /* NetworkWrite, NetworkRead */ }

[System]
private static void Move(Res<MultiplayerApi> net, EventReader<Received<Thrust>> thrusts, LookupMut<LocalTransform> places)
{
    foreach (var (sender, thrust) in thrusts)
        if (net.Value.IsServer && net.Value.FindEntity(thrust.Ship, sender) is { IsNull: false } ship)
            places[ship].Translation += thrust.Way;
}

mp.RegisterScene(ResourceLoader.Load<EntityScene>("Assets/Scenes/Ship.mfscene"));   // its root has a Networked
mp.RegisterMessage<Thrust>();
var ship = mp.Spawn(shipScene, place, authority: peer);
mp.SendToServer(new Thrust { Ship = networked.Id, Way = way });
```

| 1.x | 2.0 |
|---|---|
| `[Rpc(RpcMode.Server)]`, `CallLocal` | `SendToClients`; it reaches the server's own systems too |
| `RpcXTo(peer)` | `SendToClient(peer, message)` |
| `RemoteSender`, `RpcMode.Authority` | `Received<T>.Sender`, `FindEntity(id, sender)` |
| `Node.NetworkAuthority`, `SetAuthority` | `Networked.Authority`, which the server sets |
| `NodeSpawned`, `NodeDespawned` | The events `NetworkSpawned`, `NetworkDespawned` |
| `Bind`, `MultiplayerSynchronizer` | A `Networked` on an entity of the level |
| `MultiplayerSpawner` with `SpawnData` | Any entity with a `Networked`: its replicated components are the data, and a client's system adds the rest on `NetworkSpawned` |
| `NetworkNode` | `MultiplayerApi`, or a [`MessageBus`](../../networking/networking.md#usage) of your own |
| `NetworkNode.LocalIp` | `NetworkUtils.TryGetPrimaryLocalIPv4` |

**Automated:** no; the compiler reports each use, and MFG007 a `[Replicated]` member of a class.

**Sameness:** the same delay and blending. Peers of 1.x and 2.0 cannot play together. A `string` cannot be a component's field: send it in a message, or replicate a number that stands for it.

<a id="MF2014"></a>

### MF2014: Autoloads become part of the game's setup

**Why:** an autoload was a node under the root, and nodes go in 2.0. What lives for the whole game is now what the game's
[setup](../../engine/project-and-gamehost.md#a-game-of-systems) makes: resources for data, entities for what is seen or heard, and systems.

**Before:**

```jsonc
"autoloads": [ { "name": "Score", "type": "ScoreBar" } ]   // project.mfproj
```

```csharp
public sealed class ScoreBar : UiLayer
{
    public int Points { get; set; }
    protected override void OnReady() => AddChild(new UiDocument { Source = "Assets/UI/score.rml" });
}

Tree.Root.GetNode<ScoreBar>("Score").Points += 10;
```

**After:**

```csharp
return GameHost.Run(args, Score.Setup, typeof(Score).Assembly);

public sealed partial class Score
{
    private Entity _page;
    public int Points;

    public static void Setup(GameSetup game)
    {
        game.World.SetResource(new Score { _page = game.World.Spawn(new UiPage("Assets/UI/score.rml") { Layer = 10, AutoFocus = false }) });
        AddSystems(game.Schedules);
    }

    [System]
    private static void Show(Res<Score> score, ResMut<UiPages> pages) => pages.Value[score.Value._page].Set("points", score.Value.Points);
}

[System]
private static void Collect(ResMut<Score> score, EventReader<CoinTaken> coins)
{
    foreach (ref readonly var _ in coins)
        score.Value.Points += 10;
}
```

Remove `autoloads` from `project.mfproj`. Until then every start logs an error that names them.

| 1.x | 2.0 |
|---|---|
| An autoload scene | `ResourceLoader.Load<EntityScene>(path).Spawn(game.World)` in the setup |
| `ProcessMode.Always` | A system in `Schedule.PostUpdate`, which also runs while the game is paused |
| `tree.CurrentScene`, `SceneFilePath` | `Res<SceneEntities>` and its `Path` |
| `ChangeSceneToFile`, `Quit`, `SettingsMenu.Open` | The resources `NextScene`, `GameExit`, `SettingsScreen` |

**Automated:** [`mfe upgrade --to 2.0`](converting.md) spawns each autoload in the setup that it writes, as an entity with the component that the class became, and takes `autoloads` out of `project.mfproj`. What is only data is better a resource, by hand.

**Sameness:** entities of the setup stay when the scene changes, as autoloads did. A start scene of entities is loaded first, so the setup finds its entities; with the loading
screen, what the setup makes appears after it.

<a id="MF2015"></a>

### MF2015: The delta is a double

**Why:** a clock that adds up floats stops being exact after some hours. Time is counted in doubles, and there are
[vectors of doubles](../../engine/double-precision.md).

**Before:**

```csharp
protected override void OnProcess(GameTime time) => _angle += Speed * time.DeltaTime;      // float
```

**After:**

```csharp
[System]
static void Turn(ref Dial dial, Res<ScheduleTime> time) => dial.Angle += dial.Speed * (float)time.Value.Delta;
```

| 1.x | 2.0 |
|---|---|
| `GameTime.DeltaTime`, `EngineOptions.FixedDeltaTime`, `SceneTree.ProcessDeltaTime`, `PhysicsDeltaTime`, a timer's seconds | `double` |
| `velocity * delta` with a `Vector2` or `Vector3` | The same: the result stays a float vector |
| `_time += delta` in a game | `Res<ScheduleTime>` has the game's clock: `Elapsed` |
| `DayNightCycle.TimeOfDay`, `DayLengthSeconds` | `double`, in `DayCycle` |
| `LoadStatus.Corrupt` for a save whose migration fails | `LoadStatus.Unreadable`: the file stays where it is |

**Automated:** nothing. The compiler names each place (CS0266, CS1503); add `(float)`, or make the field a double.

**Sameness:** the numbers differ in their last digits, so a replay recorded in 1.x can part from 2.0 after a while. `mfe upgrade verify` runs the game with `--float-delta`, which rounds the delta as 1.x did.
Recordings with state hashes from a 2.0 preview part at once, because countdowns and day cycles have other bytes: record them again.
