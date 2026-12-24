# Procedural trees

## Purpose

The engine generates trees from a seed and a set of options: a C# port of
[Ez Tree](https://github.com/dgreenheck/ez-tree) (MIT, © 2024 Daniel Greenheck), so a seed and one of Ez Tree's 15
presets give the same tree as in Ez Tree, and artists can tune trees in Ez Tree's web app and import the JSON. Around
the literal port sit the engine's additions: a LowPoly style, per-vertex wind data, LOD errors and a trunk capsule.

This page covers the generator ([ADR 0152](../../memory/decisions/0152-ez-tree-port.md)) and the nodes that draw its
trees ([ADR 0158](../../memory/decisions/0158-tree3d-tree-materials-treescatter.md)): `Tree3D` (one tree, three levels
of detail, bake), the tree materials (PBR bark and leaves on `FoliageMaterial3D`, wind from
[`WorldEnvironment`](../rendering/materials-and-meshes.md#foliagematerial3d-adr-0151)) and `TreeScatter` (forests as chunked
`MultiMesh` batches). G8e.5 ([ADR 0172](../../memory/decisions/0172-ez-tree-foliage-quality.md)) adds the production
foliage on top: leaf-cluster cards, hierarchical wind, bark detail, coverage-preserving mips, octahedral impostors with
per-instance cross-fades, and four new species ([Foliage quality](#foliage-quality-adr-0172)). G8b.3
([ADR 0271](../../memory/decisions/0271-tree-inspector-bake-staleness.md)) adds the editor's [tree inspector](#inspector)
and the bake status it shows, and G8b.7 ([ADR 0274](../../memory/decisions/0274-tree-variants-and-scatter-scenes.md))
its [variants and scatter scenes](#variants-and-scatter-scenes). Where the build differs from the G8b proposal (ADR
0149), [Changes from the proposal](#changes-from-the-proposal) says so.

## Layout

| Where | What |
|---|---|
| [`Src/Trees/Generation/`](../../MainframeEngine/Src/Trees/Generation/) | The port, namespace `MainframeEngine.Trees`, no engine types: `TreeGenerator`, `TreeParams`, `TreeMeshDetail`, `TreeSkeleton`, `TreeMeshData`/`TreeSurfaceData`/`TreeTrunkCapsule`, the enums (`TreeType`, `TreeBillboard`, `TreeStyle`, `BarkUvMode`, `BlobShape`), `ITreeGrowthForce`; internal `EzRng`, `ThreeMath` (`Vec3d`, `Quatd`, `EulerXyz`), `LowPolyMesher` |
| [`Src/Trees/`](../../MainframeEngine/Src/Trees/) | Engine side: `TreeOptions` and `TreeLevel` (resources), `TreePresets`, `EzTreeJson`, `TreeMeshDataExtensions` (`ToSurface`, `ToArrayMesh`); `Tree3D`, `TreeLod3D`, `TreeMesh` (the bake), `TreeMaterials`; `TreeScatter`, `TreeSpecies`, `TreePlacement`, `TreeScatterBatch3D`; ADR 0172: `TwigOptions`, `TreeClusterBaker`/`TreeClusterAtlas`, `TreeTexturePainter` |
| [`Src/Trees/Generation/TreeGenerator.{Clusters,Wind,Bark}.cs`](../../MainframeEngine/Src/Trees/Generation/) | ADR 0172's generator extensions (RNG-free): cluster cards and `TwigParams`, wind pivots, root flare and collars |
| [`Src/Trees/Impostors/`](../../MainframeEngine/Src/Trees/Impostors/), [`Src/Trees/Baking/`](../../MainframeEngine/Src/Trees/Baking/) | `TreeImpostor`, `TreeImpostorBaker`, `ImpostorOctahedron`; the CPU bake rasterizer and `TreeBakeCache` |
| [`Rendering/Resources/OrmPacker.cs`](../../MainframeEngine/Src/Rendering/Resources/OrmPacker.cs) | Packs separate occlusion/roughness/metallic maps into one ORM texture (the bark's `_Roughness.jpg`) |
| [`Assets/Trees/Presets/`](../../MainframeEngine/Assets/Trees/Presets/) | The 15 presets as `TreeOptions` `.mfres` files |
| [`Assets/Trees/Leaves/`](../../MainframeEngine/Assets/Trees/Leaves/), [`Assets/Trees/Bark/`](../../MainframeEngine/Assets/Trees/Bark/) | Ez Tree's leaf PNGs (MIT), the three ambientCG bark sets the presets use (CC0), and the painted birch, beech, spruce and fir leaves and Birch and Beech bark (ADR 0172, the engine's own); [`LICENSE.md`](../../MainframeEngine/Assets/Trees/LICENSE.md) |
| [`build/ez-tree-reference.mjs`](../../build/ez-tree-reference.mjs) | Runs Ez Tree itself to write the parity fixture (by hand, never in CI) |
| [`Tests/MainframeEngine.Tests/Trees/`](../../Tests/MainframeEngine.Tests/Trees/) | Parity, RNG, determinism, allocation, LowPoly, options and preset tests; fixture in `Tests/Assets/Trees/`; `TreeMeshTests`, `TreeStandTests` |
| [`Tests/MainframeEngine.RenderTests/TreeTests.cs`](../../Tests/MainframeEngine.RenderTests/TreeTests.cs) | `tree-realistic`, `tree-lowpoly`, `tree-forest`; ADR 0172: `tree-clusters`, `tree-impostor`, `tree-wind`, `tree-bark`, `tree-species`, `tree-forest-g8e`; ADR 0179: `tree-shadow-handoff` (scenes in the host's `TreeScenes.cs`) |

## Using it

In a scene, a tree is a node and a forest is a scatter:

```csharp
// One tree: three levels of detail and a trunk capsule, generated when it becomes ready (or Bake it, below).
root.AddChild(new Tree3D { Preset = "Oak Medium", Seed = 1234, Style = TreeStyle.Realistic, Position = spot });

// Many trees: species (preset or options, the seeds of its variants) and placements, bucketed into 32 m chunks.
var forest = new TreeScatter
{
    Species =
    [
        new TreeSpecies { Preset = "Oak Medium", Seeds = [35729, 1201] },
        new TreeSpecies { Preset = "Pine Medium", Seeds = [13977, 52] },
    ],
};
forest.SetPlacements([new TreePlacement(position, yaw, scale, species: 1), ...]);
root.AddChild(forest);
```

The generator underneath, for tools and custom meshes:

```csharp
using MainframeEngine.Trees;

var options = TreePresets.Load("Oak Medium");       // a fresh, editable copy of the preset
options.Seed = 1234;                                // other seeds: other oaks of the same kind
var parameters = options.ToParams();

var generator = new TreeGenerator();                // reusable; one per thread
TreeMeshData[] lods = generator.Generate(parameters, TreeStyle.Realistic);   // skeleton + 3 LODs
ArrayMesh mesh = lods[0].ToArrayMesh(barkMaterial, leafMaterial);            // bark surface, then leaves
TreeTrunkCapsule trunk = lods[0].Trunk;             // Height (with caps) and Radius, metres
```

Finer control: `GrowSkeleton(parameters, seed, reuse)` does all RNG work and `Mesh(skeleton, parameters, detail)` meshes
it at any `TreeMeshDetail` (`TreeGenerator.RealisticLods`, `DefaultLods(parameters, style)`), so the levels of detail of
a tree come from one skeleton.

- **Units.** Ez Tree units are not metres. `TreeOptions.Scale` (0.3 by default; Oak Medium is then about 20 m tall)
  multiplies positions after meshing and never feeds the skeleton.
- **`TreeOptions`** mirrors Ez Tree's options with one `TreeLevel` sub-resource per branch level (`Level[0..3]`; level 0
  is the trunk), every generator input a `double`. Setters raise `Changed`, also for a level's properties. Edit a
  `Clone()`: `Resource.Duplicate` would share the `Level` array.
- **`EzTreeJson.Read(json)`** imports Ez Tree's preset JSON and the files its web app saves (keys missing from the JSON
  keep Ez Tree's defaults; the trellis is ignored with a warning).
- **`ToSurface()`** builds a `MeshSurface` from positions, normals, UVs, indices and the optional vertex streams
  (`Custom0`, and `Colors` for LowPoly blobs), sharing the arrays.

## The port

`tree.js` is followed function by function (`#generateSkeleton`, `#growBranch`, `generateChildBranches`,
`generateLeaves`, `#recordLeaf`, `#meshSkeleton`, `#meshBranch`, `#meshLeaf`, `shuffledIndices`), with Ez Tree's
comments kept. What keeps it exact:

- **RNG.** `EzRng` is `rng.js` bit for bit: the state is a signed `int` (JavaScript's `& 0xffffffff`), `>> 16` is an
  arithmetic shift, the multiplications run in `long` and wrap like `ToInt32`, and the result wraps to `uint`
  (`>>> 0`). Integer seeds only.
- **Doubles and three.js formulas.** The skeleton and the meshing run in doubles with three.js 0.167.1's own formulas
  (`ThreeMath`): `setFromEuler`/`setFromQuaternion` (through the rotation matrix, with the `0.9999999` gimbal threshold),
  `setFromAxisAngle`, `multiply`/`premultiply`, `slerp` with its edge cases, `applyQuaternion` (the r150+ form).
  JavaScript details that differ in .NET: `Math.round` rounds halves up (`ThreeMath.JsRound`), `Number.EPSILON` is
  2^-52, `divideScalar(s)` multiplies by `1 / s`, and `normalize()` divides a zero (or NaN) length by 1. Positions are
  rounded to float only when written, as Ez Tree's `Float32Array` does.
- **The branch queue is FIFO** (`Queue<T>`): its order is the RNG order.
- **Quirks kept**, so seeds match: the section length is not divided by `levels − 1` (Ez Tree compares the type with
  `'Deciduous'` while presets say `'deciduous'`); the orientation between two sections is `qB.slerp(qA, alpha)` (from
  B to A, opposite to the origin lerp); an evergreen's last ring has radius 0 and the step after it goes infinite or
  NaN, but its RNG draws still happen.
- **Not ported:** the trellis (its slot is `TreeParams.ExtraForce`, an `ITreeGrowthForce`, applied as Ez Tree's trellis
  force is), `bark.flatShading`, the materials and the GLB/PNG export.

The parity tests match Ez Tree's vertex and index counts and indices exactly for every preset and LOD, positions and
normals within 1e-4 (sampled), and rounded hashes of every position, normal and UV. On macOS (arm64) every float matches;
the hashes would name a platform where a one-ulp transcendental difference ever crosses a rounding boundary.

## Vertex data

| Stream | Bark | Leaf cards (Realistic) | Leaf blobs (LowPoly) |
|---|---|---|---|
| Normal | ring normals (Realistic) or split face normals (LowPoly) | Ez Tree's rounded normals (`LeafRoundedNormals`) | split face normals |
| UV | `u = j/segments · wrapsX`; `v` continuous (default) or Ez Tree's 0/1 per ring (`BarkUvMode`) | `(u, 1 − v)`: the engine's origin is top-left, so v = 0 at the leaf tip | `(0, 1 − h)`, `h` the height in the blob |
| `Custom0.x` wind weight | 0 at the trunk base, rising along each branch to 1 at the outermost tips | the branch's weight where the leaf sits | the blob's mean |
| `Custom0.y` | branch level / 4 (≤ 0.75) | 1 (foliage) | 1 |
| `Custom0.z` phase | a hash of the branch, inherited by terminal branches (no seam at junctions) | the branch's phase | a hash of the blob |
| `Custom0.w` AO | `0.6 + 0.4 · y / height` | 0.4 at the canopy centre to 1 on its hull (an ellipsoid around the leaf origins) | the same |
| `Colors` | empty | empty | `±8 %` grey shade per blob (multiplies the palette colour) |

The wind weight is a coordinate in "levels": a branch runs from its parent's value at the attachment point to the next
level (when a terminal branch continues it) or to `levels + 1` (a tip), divided by `levels + 1`. It is continuous at
every junction and monotonic along every branch. None of these values uses the RNG.

**Continuous bark V** is the arc length times `wrapsX / (2π · baseRadius)` (square texels at the branch base),
continued from the parent's V at the attachment point; the material's V repeat should be 1. `BarkTextureScale.y` is Ez
Tree's material repeat (`repeat.y = 1 / scale.y`) and only matches Ez Tree's look in `EzTree` mode.

## Styles and levels of detail

- **Realistic:** Ez Tree's meshing. LODs are its `defaultLODLevels`: LOD0 full; LOD1 every 3rd ring, 0.75 × sides,
  every 2nd leaf at 1.25 × size; LOD2 every 6th ring, 0.4 × sides, every 2nd leaf at 1.3 × size, single billboards.
  Oak Medium: 13 806 / 6 694 / 3 782 triangles.
- **LowPoly:** the same skeleton. Bark keeps every `LowPolySectionStride`-th ring and `LowPolySegmentFactor` of the sides
  (at least 3), drops branches thinner than `LowPolyMinBranchRadius` (the trunk always stays), and splits normals per
  triangle. Leaves become blobs: leaf origins are bucketed into `BlobSize` cells, the closest clusters (by centroid) merge
  until `MaxBlobs` remain (deterministic, ties by index), each becomes an ellipsoidal icosphere (`BlobDetail` 0: 20
  triangles, 1: 80), a `Hemisphere` (flat underside) or, for evergreens, a cone leaning half-way from up to its leaves'
  branches, sized from the leaves' spread plus half a leaf and jittered by a hash (`BlobJitter`). Triangles whose three
  vertices lie well inside another blob are dropped. LOD1 doubles the ring stride, takes 0.75 × the sides and halves the
  blobs (detail 0); LOD2 doubles the stride again, takes half the sides and quarters the blobs. Oak Medium: 3 024 /
  1 056 / 845 triangles.

`TreeMeshData.GeometricError` (engine units) is 0 at full Realistic detail and rises with the level: for the bark, the
largest distance of a dropped ring centre from the line between the kept rings plus the radius lost to fewer sides; for
leaf cards, the mean distance of the dropped leaves to the kept one before them; for blobs, the mean distance of the
leaves to their blob's centre. It is what G6.4's screen-space LOD selection will consume.

**Trunk capsule** (`TreeMeshData.Trunk`): the trunk radius 1 m above the ground, and a height from the ground to the
first side branch (at least 2 m or the trunk's height, whichever is lower, and at least the diameter). Godot's
`CapsuleShape3D` convention: the height includes the caps.

## Presets and content

The presets are `.mfres` files, not embedded JSON: they load, duplicate, save and show in the inspector like any
resource, scenes can reference them by UID, and a `.mfres` keeps doubles exactly (`69.60000000000001` stays). They were
made by `EzTreeJson.Read` from Ez Tree's JSON and `ResourceSaver.Save`; Ez Tree's JSON stays importable through
`EzTreeJson` for anything new. Engine-only fields (`Scale`, LowPoly) keep their defaults and are not written.
`TreePresets.Names` lists Ez Tree's display names in its order; `TreePresets.Load(name)` returns a fresh copy of the
engine's file (next to the application, also while the editor has a project open).

The textures are plain image files in the engine's `Assets/Trees/` (Git LFS, like every PNG and JPG). Engine content
has no `.mfmeta` sidecars: those only give project assets a UID for scene references. Code loads them with explicit import
settings, resolving against the application folder so an open project does not shadow them:

```csharp
var path = ContentPaths.Resolve("Assets/Trees/Leaves/oak.png", ContentPaths.BaseDirectory);
var leaves = Texture2D.FromFile(path, new TextureImportSettings { FixAlphaBorder = true });
```

Bark normal maps are `_NormalGL` (+Y up, the engine's convention); `_Roughness` is single-channel.

## Tree3D

`Tree3D` (`[Tool]`, a `Node3D`) draws one generated tree:

| Property | Meaning |
|---|---|
| `Options` / `Preset` | The generator's inputs; with `Options` null, the preset of that name (trees naming a preset share one read-only copy: assign `Options = TreePresets.Load(name)` to edit) |
| `Seed` | −1 (default): the options' own seed |
| `Style` | `Realistic` or `LowPoly` |
| `BakedMesh` | A `TreeMesh` to draw as is: the generator never runs, and its style and options pick the materials |
| `BarkMaterial`, `LeafMaterial` | Replace the built-in materials (null: `TreeMaterials`) |
| `CastShadows`, `Collision` | Shadows of every level; the trunk capsule (default on) |
| `Lod1Distance`, `Lod2Distance`, `MaxDistance` | 30 m, 75 m (Ez Tree's 100 and 250 units × 0.3), 0 = drawn at any distance |
| `ForceLod` | Not saved (an editor preview): 0–2 draws only that level at any distance, shadows too; −1 (default) by distance |

- **Levels of detail.** The tree generates its three `TreeMesh.Lods` when it becomes ready, in the editor and at run time,
  and again after a property or its `Options` change (`Changed`, also a level's edits), at most once per frame;
  `Regenerate()` does it now. Each level is an internal, unsaved `TreeLod3D` child (a `MeshInstance3D`: no owner, so the
  scene writer skips it) whose visibility range is `TreeMesh.LodRange(lod, …)`: [0, `Lod1Distance`),
  [`Lod1Distance`, `Lod2Distance`), [`Lod2Distance`, `MaxDistance`). The renderer measures the distance from the camera
  to the centre of an instance's bounds; the levels' meshes differ in bounds (fewer, larger leaves), so every level gets
  their union as `GeometryInstance3D.CustomAabb` and exactly one level draws at any distance — in the shadow maps too.
- **Sharing.** Trees with the same preset, seed and style share one generated `TreeMesh` (a weak cache), and every tree
  shares the `TreeMaterials` of its look, so equal trees batch into one instanced draw per surface.
- **Trunk.** An internal `StaticBody3D` with a `CapsuleShape3D` from `TreeMeshData.Trunk` (`TrunkShape`, `TrunkBody`),
  standing on the tree's origin.
- **Bake.** `Bake(path)` generates the tree from its options (ignoring a previous bake), makes the result its
  `BakedMesh` and saves it as `.mfres`: a `TreeMesh` holds the three `ArrayMesh`es (bark surface 0, leaves surface 1, with
  `Custom0` and LowPoly `Colors`; no materials), the trunk capsule, the options (inline), seed, style and
  `TreeGenerator.GeneratorVersion`, and its `BakeHash`. A baked tree costs what any mesh costs: read and upload.
  `GenerateBake()` makes the same mesh without saving or assigning it; the bake holds a copy of the options.
- **Bake status** (ADR 0271). `TreeMesh.BakeHash` is a SHA-256 of every exported value of the options (levels and twig
  options included, `ResourceName` not), the seed, the style and the generator version; every generated `TreeMesh`
  records it. `GetBakeStatus()` is `NotBaked`, `UpToDate` (the hash matches the tree's options, seed and style, or the
  tree has nothing but the bake) or `Stale` (a bake from before the hash existed is stale too). In the editor
  (`SceneTree.EditMode`) a stale bake yields to the generator, so edits show while the bake waits; games always draw
  the bake. `DrawsBake` says which is drawn, `NeedsRegenerate` whether a change waits for the next frame's rebuild,
  `LastRegenerateMilliseconds` how long the last rebuild took.

## Inspector

![The tree inspector on a new Oak Medium: preset, seed and style, the LOD table, Bake and its status, and the options' level 1](../images/editor-tree.png)

`Tree3DInspector` ([`MainframeEngine.Editor/Src/Trees/`](https://github.com/Mainframe-Games/mainframe-editor/tree/main/MainframeEngine.Editor/Src/Trees) in the editor repo, G8b.3, ADR 0271) is the `Tree3D`'s custom inspector. A
`Tree3D` made in the editor (Add Node) starts as an inline copy of Oak Medium. Above the generated rows:

| Control | What it does |
|---|---|
| **Preset** dropdown, **import** (`file-import`) | Copies a preset (every `TreePresets` name) into the tree's inline `Options` and names it, one undo step; "Custom (from Oak Medium)" once the options differ from their preset. Import reads Ez Tree JSON (`EzTreeJson.Read`: a preset or a file from Ez Tree's web app) into the options, one undo step |
| **Seed** field, **dice** (`dice-5`) | The seed the tree grows from (−1 typed: the options' own); the dice sets a random one, one undo step |
| **Style** (`photo` Realistic, `vector-triangle` Low Poly) | `Tree3D.Style`, undoable |
| **Wind** (`wind`) | `World3D.PreviewWind` for this scene's view: a steady breeze while the world has no wind of its own. Off by default; view state, not saved |
| **LOD table** | Per level: triangles, vertices and its distance range; the impostor row (2 triangles, drawn by `TreeScatter` only). A row's eye forces that level in the view (`ForceLod`; view state, not saved) |
| **Bake** (`package`) and status | `GenerateBake()` saved to `Assets/Trees/<preset>_<seed>_<style>.mfres` (a re-bake overwrites the tree's bake file), then `BakedMesh` set as one undo step (the file stays). The status: "Baked, up to date", "Stale … Bake again" or "Not baked: generated in 4.2 ms" |
| **Variants** count, **Create Collider** (`box`), **Bake Variants** (`packages`) | G8b.7: N seeds (1–16, default 4) baked into tree scenes and a scatter type; the toggle (on by default) wraps each in a `StaticBody3D` with its trunk capsule. Files only, no undo step; the result shows under the row. See [Variants and scatter scenes](#variants-and-scatter-scenes) |

The header replaces the `Preset`, `Seed` and `Style` rows. The options keep the generated rows: `Options` folds open
into its groups (Branches, Bark, Leaves, Low poly, …), and the `Level` array's elements are named by
`TreeOptionsInspector` (`ICustomInspector.ElementLabel`: "Level 0 · trunk · 6 children · length 37.24", "Level 3 ·
unused" past `Levels`). `TreeLevelInspector` hides what does not apply to a level (`TreeLevel.LevelIndex`): Angle and
Start on the trunk, Children on level 3. Sliders regenerate the tree at most once per frame (`Options.Changed`); after
each committed change, undo or redo the inspector regenerates a changed tree at once and rebuilds, so the table and status
are current.

## Variants and scatter scenes

**Bake Variants** (G8b.7, [ADR 0274](../../memory/decisions/0274-tree-variants-and-scatter-scenes.md); `TreeVariants`
in the editor) bakes the inspected tree's options for seeds `seed … seed + N − 1` (variant 0 is the tree itself) and
writes them to `Assets/Trees/<stem>_<style>/`, the stem being the bake file's (`oak_medium`):

| File | What |
|---|---|
| `oak_medium_realistic_v0.mfres` … | the variant's `TreeMesh` (levels, trunk capsule, options, bake hash) |
| `oak_medium_realistic_v0.mfscene` … | the tree scene: with **Create Collider** a `StaticBody3D` named after the variant holding the baked `Tree3D` (its own trunk body off) and a `CollisionShape3D` "Trunk" with the trunk capsule; without, the baked `Tree3D` alone with `Collision` off |
| `oak_medium_realistic.mfres` | a `ScatterObjectType` (`Name` = the folder's name) whose `Scenes` are the variants |

- The scenes keep the inspected tree's level distances, `CastShadows` and material overrides, and load without the
  generator.
- A new type gets spacing 1.5 × the widest canopy radius (at least 2 m, in 0.5 m steps), `SinkMeters` = the trunk radius,
  35° slope limit, scale 0.85–1.15, random yaw and `AvoidWater`. A re-run overwrites the meshes and scenes (their UIDs
  stay, so placed objects follow) and keeps the type's placement fields, replacing only its `Scenes`.
- Add the type to a terrain's `TerrainData.ObjectTypes` and the Terrain dock's Objects mode scatters, places and removes
  the trees with stable ids ([Terrain → Objects](terrain.md#objects)); each instance's variant is a hash of its id.
- Hand-placed and near trees are objects (about 2,000 per terrain at most); forests of thousands are a
  [`TreeScatter`](#treescatter) (per-chunk multimeshes, impostors, a body per chunk). There is no `MultiMesh` objects mode
  and no backdrop `FoliageType` from a tree (one mesh and one material cannot hold bark and leaves).

## Materials

`TreeMaterials.Bark(options, style)` / `Leaves(options, style)` return shared materials, cached by what they read
(bark set, tint, textured; leaf texture, tint, cutoff; palette colours):

| Surface | Realistic | LowPoly |
|---|---|---|
| Bark | `FoliageMaterial3D`, `ShadingMode.Pbr`, opaque, `BackFace.Cull`, translucency 0: `_Color` (sRGB), `_NormalGL`, and `_Roughness` packed by `OrmPacker` into the new `FoliageMaterial3D.OrmTexture` (R = AO 1, G = roughness, B = metallic 0); `AlbedoColor` = `BarkTint` | `StandardMaterial3D`, PBR, `BarkPaletteColor`, roughness 0.9 |
| Leaves | `FoliageMaterial3D`, PBR, cut out at `LeafAlphaCutoff`, `BackFace.Flip`, translucency 0.5, roughness 0.65: the leaf PNG (`FixAlphaBorder`, clamped); `AlbedoColor` = `LeafTint` | `StandardMaterial3D`, PBR, `LeafPaletteColor` × the blobs' vertex colours (±8 % per blob), roughness 0.8 |

- **Bark sways.** Realistic bark uses the foliage wind with the same branch bend as the leaves. The bend is a lean
  downwind by `Custom0.x²`, and a leaf's `Custom0.x` and phase are its twig's, so leaves stay on their twigs while
  branches move; the trunk (weight 0 at the base, about 0.25 at the top of a three-level tree) barely moves. A static
  bark would leave the leaves bending off the twigs (up to 0.35 m per unit of wind strength), or need the leaves' bend
  turned off (Ez Tree's look: leaves flutter, nothing else moves). Bark shadows sway the same way (foliage casters).
- **ORM.** ambientCG ships roughness as a greyscale JPG; `OrmPacker.Pack(occlusion, roughness, metallic)` reads each
  map's red channel (a missing one is a constant: AO 1, metallic 0) into a linear, mipmapped RGBA texture, once per
  bark set at load. In PBR, `Foliage.vk.frag` multiplies the material's roughness and metallic and the vertex AO by
  `materialOrm` (a 1×1 white fallback without the map).
- `BarkTextureScale.y` is not applied (`FoliageMaterial3D` has no UV scale; continuous bark V already has square
  texels). LowPoly has no wind (`StandardMaterial3D`).

## TreeScatter

`TreeScatter` (`[Tool]`) draws forests: `Species` (`TreeSpecies` resources: `Options` or `Preset`, the `Seeds` of its
variants or `Baked` `TreeMesh` variants, `Style`, material overrides) and placements (`TreePlacement`: position, yaw,
uniform scale, species index; `SetPlacements`, saved with the scene as `PlacementData`, 6 floats each).

- **Bucketing.** Each placement goes to the chunk `ChunkOf(position, ChunkSize)` (scatter-local XZ ÷ 32 m by default,
  floored) and to a variant of its species by a hash of its position bits (`VariantOf`). Every non-empty (chunk, species,
  variant) gets one internal `TreeScatterBatch3D` (a `MultiMeshInstance3D`) per level of detail, all sharing the union of
  their bounds as `CustomAabb`, with the level's visibility range: a chunk draws one level, chosen by the camera's
  distance to the chunk's centre. Variants generate once per species (a few ms each) and are shared by every chunk.
- **Shadows.** Batches cast up to `ShadowMaxLod` (default 1): far chunks (level 2, from 75 m) do not cast. They sit at
  the end of the sun's default 100 m shadow range, where their leaf cards filled most of the last cascade (about 500 of
  the 2 000 trees) for shadows the distance and fog hide. The renderer culls casters per cascade by the batch's bounds:
  level-2 batches never reach cascade 0 (a self-check of the fly-through), but a 32 m chunk is all or nothing, so the
  near cascades draw every tree of the chunks they touch (about 180 trees in cascade 0 of the 2 000-tree fly-through;
  16 m chunks halve that for 3× the batches and no measurable gain). Leaf shadows sway (the foliage casters).
- **Collision.** One internal `StaticBody3D` per chunk with a `CollisionShape3D` per tree: the variant's trunk capsule
  (shared), scaled by the placement. Static shapes cost the physics step nothing while nothing moves near them, so every
  tree gets one (measured below).
- **Rebuild.** On ready, after a change (at most once per frame) or `Rebuild()`. Nothing runs per frame afterwards: the
  batches are static multimeshes (one comparison per frame each).
- **Impostors and per-instance levels** (ADR 0172): `ImpostorDistance`, `LodSelection`, `LodFadeMargin`,
  `ImpostorShadowDensity`; see [Impostors and per-instance levels](#impostors-and-per-instance-levels). Without them
  (the defaults) the far level is Ez Tree's LOD2 and `MaxDistance` ends the forest.

## Trees of entities

A single tree and a forest can each be an entity ([ADR 0396](../../memory/decisions/0396-trees-of-entities.md)): a `LocalTransform` with a `TreeInstance` or a `Forest`.

```csharp
var oak = ResourceHandle.Of(new TreeSpecies { Preset = "Oak Medium", Seeds = [35729, 1201] });
world.Spawn(new LocalTransform(new Vector3(12, 0, 4)), new TreeInstance(oak, variant: 1));

var trees = new TreePlacements([new TreeSpecies { Preset = "Pine Medium" }], placements); // a TreePlacement for each
world.Spawn(new LocalTransform(Vector3.Zero), new Forest(ResourceHandle.Of(trees)) { ImpostorDistance = 120f, ShadowCoarseLod = 3 });
```

| Component | Resource | Node |
|---|---|---|
| `TreeInstance` | `TreeSpecies`, and which of its variants | `Tree3D` |
| `Forest` | `TreePlacements`: the species and where every tree stands | `TreeScatter` |

- The fields are the properties of the nodes. `ValueJitter` and `HueJitter` are the variation of a forest.
- A change shows in the same frame: of the component, of the placements (`Set`) and of a species. A distance or a shadow setting of a forest is only a number; another chunk size, impostors, collision or placements build it again.
- Trees with the same preset, seed and style share their meshes, whichever species resource they come from.
- What draws a tree is attached to its entity: one entity for each level of detail, and in a forest one for each batch and one for the trunks of each chunk. A ray that hits a trunk names that entity, and its
  `Parent` is the tree or forest. None of them is saved with a scene.
- A forest of thousands is one entity on purpose. Trees that burn, fall or are cut one by one are better a `TreeInstance` each: take the tree out of the placements and spawn one in its place.
- A scene that is loaded behind a loading screen generates its trees on the loading thread. `mfe scene upgrade` converts both nodes.
- `TreeSpecies.Bake()` generates every variant and makes them its `Baked`, so the game never runs the generator; `GetBakeStatus()` says whether they still fit the options, seeds and style. Save each variant with
  `ResourceSaver.Save(mesh, path)` to give it a file of its own. A species draws its bake as it is, stale or not.

`TreeStand` is the forest without a node or an entity, which `TreeScatter` and `Forest` both show.

## Foliage quality (ADR 0172)

Every extension is opt-in: the defaults generate Ez Tree's trees and draw them exactly as before (every older golden
is unchanged). The Forest turns them all on (`ForestVegetation.CreateTreeSpecies(clusters: true)`,
`ForestValley.TreeClusters`, `TreeImpostorDistance`, `TreeLodFadeMargin`).

```csharp
var options = TreePresets.Load("Oak Medium");
options.LeafMode = TreeLeafMode.Cluster;   // twig cards baked from the tree's own last level
options.ClusterFromLod = 1;                // level 0 keeps Ez Tree's sharp single cards
options.LeafCoverageMips = true;           // single-card leaves keep their density in the distance
options.HierarchicalWind = true;           // pivot streams: trunk sway, branch and twig bends
options.RootFlare = 1.6; options.CollarScale = 1.25; options.BarkMoss = 0.4f; options.BarkDetailScale = 6f;
var forest = new TreeScatter
{
    Species = [new TreeSpecies { Options = options, Seeds = [35729, 1201] }],
    ImpostorDistance = 85f,                // octahedral impostors from 85 m
    LodSelection = TreeLodSelection.PerInstance, LodFadeMargin = 4f,   // each tree cross-fades its own levels
    ShadowCoarseLod = 3,                   // the impostor (level 3) casts the far cascades and the far shadow
};
```

### Leaf-cluster cards

- **`TreeOptions.LeafMode = Cluster`**: every `TwigOptions.LeafSlots` (8) consecutive leaf slots of a last-level branch
  become one crossed card pair, anchored at the group's first slot, along the branch, turned by a hash and textured with
  a hashed atlas cell. Oak Medium: 840 cards instead of 5 320. Normals blend `ClusterNormalRounding` (0.6) towards the
  canopy ellipsoid's for a soft silhouette; `Custom0.y` carries a tip factor (0.75..1) so cards flutter at their tips.
- **The twig** is grown by `TreeGenerator` itself: `TreeGenerator.TwigParams(tree, leafSlots, leafDensity, seed, variant)`
  is one branch as long as the slots it replaces, carrying `leafSlots × LeafDensity` (1.5) of the tree's leaves (same
  image, size, angle and billboard), curled like the last level.
- **`TreeClusterBaker`** bakes `TwigOptions.Variants` (8) twigs on the CPU (`BakeRasterizer`: orthographic, face on,
  supersampled 2×, deterministic, headless, variants in parallel) into a `TreeClusterAtlas` (1024², the grid chosen
  from the twigs' aspect): albedo with coverage alpha (sRGB, coverage-preserving mips at the leaves' cutoff), the
  card-space normal (the twig's real leaf normals) and thickness (R: `1 − 0.5^(layers − 1)` of the leaf layers a pixel
  passes) with AO (G: depth-based self-occlusion). Uncovered texels are dilated.
- **`ClusterFromLod`** (0): the first level with clusters. Level 0 of the Forest keeps the single cards (their images
  hold far more texels per metre than an atlas cell); levels 1 and 2 are clusters.
- **Material** (`TreeMaterials.Leaves` → `ClusterLeaves`): `FoliageMaterial3D` with the atlas, its normal and
  thickness maps (`ThicknessTexture`, in the emission slot), PBR, `BackFace.Keep`, translucency 0.8 (thickness-driven
  wrap transmission: the dense centre of a twig stays dark, its edges glow), `AlphaToCoverage`.
- **`ClusterShadowDensity`** (1): the share of the cards' cutout that casts into the sun's shadow maps
  (`FoliageMaterial3D.ShadowDensity`): a crossed pair holding a whole twig casts fuller than the twig's leaves, and with
  every level-1 tree casting, the Forest's glades lost their sunflecks. Each layer it opens is drawn, so it costs: 0.6
  brought back R2's glade for about 2 ms of the Forest's shadow pass, and the Forest leaves it at 1
  (`ForestValley.TreeClusterShadowDensity`).

### Hierarchical wind

`TreeOptions.HierarchicalWind` writes two vertex streams, `MeshSurface.Custom1` and `Custom2` (RGBA16F each, the wind
stream at binding 4, `MeshVertexWind`): the object-space base of the vertex's level-1 branch and its stiffness, then
its level-2 branch's. Terminal continuations belong to their parent's level; trunk vertices are rigid (stiffness
≥ 1 000). `windHierarchy` (`include/wind.slang`) applies, as rotations (branches keep their length): the twig bend
about pivot 2, the branch bend about pivot 1 (axis `cross(branch, wind)`, a lean plus an oscillation phased per
branch), the trunk sway about the instance origin (∝ height, `FoliageMaterial3D.WindTrunkSway`), a gust noise rolling
along the wind in world XZ (simplex noise, no texture; `windGust`, which grass shares through
`WorldEnvironment.WindGusts`, ADR 0278), then Ez Tree's leaf flutter. Without the streams
(`Custom1.w = 0`) the old wind runs. The colour pass, the prepass (also at last frame's wind for motion vectors) and both
foliage casters run it. Instances outside their level's range skip it (they collapse first).

The prepass and the colour pass meet under the `EQUAL` test only if both vertex shaders produce bit-identical positions,
which the long wind does not guarantee across two shader modules (MoltenVK compiles each with fast math): whole cards
vanished, showing the clear colour. `ShaderModuleCache` therefore marks the foliage and impostor colour and prepass
vertex positions `Invariant` when it loads them (`SpirvInvariance`: GLSL's `invariant gl_Position`, which Slang cannot
express). A `LESS_OR_EQUAL` test with a depth bias and the colour pass's own discards also worked, but cost 3.5 ms at
1080p.

### Bark detail

- **Root flare** (`RootFlare` 1 = none; `RootFlareHeight` 0.8 m, `RootFlareLobes`): the trunk's base radius × the
  flare, in buttress lobes, over extra rings in its first section, normals tilted by the slope.
- **Branch collars** (`CollarScale` 1 = none, `CollarLength` base radii): side branches thicken into their parents.
- **Moss** (`BarkMoss` → `FoliageMaterial3D.MossCoverage`, `MossColor`, `MossPatchSize`): up-facing bark first, broken
  into patches by world-space noise, climbing every side of the trunk over its first 1.6 m, the bark's relief through it.
- **Detail normals** (`BarkDetailScale` → `FoliageMaterial3D.DetailScale`/`DetailStrength`): the bark normal map again
  at a finer tiling, blended with UDN. The proposal's `DetailLayers` array at set 2 binding 6 was not needed, so the
  binding budget is unchanged.

### Coverage and alpha antialiasing

- **Coverage-preserving alpha mips** (Castaño 2010): `TextureImportSettings.PreserveAlphaCoverage` and
  `AlphaCoverageCutoff` build the mip chain on the CPU (`MipChain`: box filter, colour in linear light for sRGB) and
  scale each level's alpha until the share of texels passing the cutoff matches level 0's; the upload queue takes the
  provided mips. `TreeOptions.LeafCoverageMips` imports single-card leaves that way; atlases and impostors always have them.
- **`FoliageMaterial3D.AlphaAntialiasingMode`** (Godot's): `AlphaToCoverage` maps onto the TAA-era dither (no MSAA in
  the engine): the cutoff sharpened by `fwidth`, dithered across `AlphaAntialiasingEdge` (0.3) with the frame's IGN.

### Impostors and per-instance levels

- **`TreeImpostor`** (`TreeImpostorBaker.Bake`/`BakeCached`): the finest level seen from 8 × 8 hemi-octahedral views
  (`ImpostorOctahedron`), 128 px each (a 1024² atlas), baked on the CPU unlit and without wind: albedo with coverage
  alpha (coverage mips), object-space normal with the depth from the bounding sphere's centre in alpha, and detail at
  half size (R thickness, G AO, B leaf mask). `TreeMesh.GetImpostor` caches one per variant and materials.
- **`ImpostorMaterial3D`**: one camera-facing quad per tree that blends its three nearest views with cubed weights (the
  nearest dominates; `DitherViews` picks one per pixel instead), lit live with the foliage model (leaves and bark by
  the mask), with its own prepass (`ImpostorDepth`, depth from the atlas) and a directional caster facing the light
  (`Shadow2DImpostorInstanced` + `ShadowImpostorCutout`). Set 2 is the standard layout (albedo, normal, detail in the
  emission slot): 15 sampled images, like every mesh pipeline.
- **`TreeScatter.ImpostorDistance`** (0 = none) adds the impostor as the level after the meshes (level 3), from that
  distance to `MaxDistance`; `ShadowCoarseLod = 3` makes it the coarse caster (the far cascades and the far shadow draw
  every tree as one quad); in the other passes it casts from where the finer casting levels end
  (`TreeScatter.ShadowHandOff`, ADR 0179: the end of level `ShadowMaxLod`, through `InstanceShadowBegin`/`End` on its
  material), not from `ImpostorDistance`, so no tree is without a shadow between them. `ImpostorShadowDensity` (1) thins
  those shadows: one view of a whole tree is far denser than the sun's view through its canopy (the Forest uses 0.5).
- **`LodSelection = PerInstance`**: every tree picks its level by its own distance in the vertex shader
  (`FoliageMaterial3D.InstanceVisibility*`, `ImpostorMaterial3D.InstanceVisibility*`, a copy of the level's material per
  level) and cross-fades over ±`LodFadeMargin` m with complementary dither thresholds (IGN under TAA, Bayer without);
  instances outside the band collapse before any wind math. A level batch draws only while one of its trees is in range
  (`TreeScatterBatch3D.IsInVisibilityRange`, exact per instance). Shadows switch hard at the range ends. The per-level
  materials prepare on their first draw, like any material: the Forest prewarms them.

### Species

`Birch`, `Beech`, `Spruce` and `Fir` (Small, Medium, Large) are the engine's presets: `TreeLevel.LengthProfile` (child
length over the position along the parent, linear between evenly spaced samples; RNG-free) gives the conical spruce and
fir crowns and beech's layered spread; spruce and fir carry needle sprigs. Their leaves (`birch`, `beech`, `spruce`,
`fir.png`) and the Birch and Beech bark sets (colour, NormalGL, roughness) are painted by `TreeTexturePainter` from no
third-party image (`TreeMaterials.BarkMapPath` finds an ambientCG set first, then a painted one). The Forest places them
by swapping 35 % of each zone's trees in the same cells: spruces and firs among the pines, birches among the aspens,
beeches among the oaks and ashes.

### Bake cache

The bakes are deterministic, so `TreeBakeCache` keeps them on disk by the SHA-256 of every input (generator output,
materials, texture files or pixels, options, a version), next to the pipeline cache (`~/Library/Caches/MainframeEngine/
tree-bakes` on macOS; `MAINFRAME_TREE_BAKE_CACHE_DIR` overrides it, `off` disables it), zlib-compressed; a bad file is a
miss. The Forest's 18 species bake their atlases and impostors once per machine (about 8 s), then load them.

## Cost

- **Time** (Release, Apple Silicon, busy machine): skeleton plus three LODs takes about 3–5 ms for Oak Medium, Ash
  Large or Pine Medium in the Realistic style, and 5–15 ms in LowPoly (blob clustering dominates). Generation is
  synchronous; `TreeGeneratorTests.ReportsGenerationTime` prints the numbers.
- **Allocations.** A reused `TreeGenerator` and `TreeSkeleton` allocate only the output arrays: Oak Medium with three
  Realistic LODs allocates its 2.36 MB of arrays plus 576 B (the test's budget is + 16 KB). Arrays are counted first and
  allocated once at their exact size. LowPoly builds through reused lists and copies them out.
- **A 2 000-tree forest** (`tree-forest --count 2000`: 256 m square, oaks, pines and aspens with two seeds each, 32 m
  chunks: 64 chunks, 1 144 batches; Release, Apple M5, MoltenVK, 640×480, a fly-through at eye height, other GPU work
  running at times):

  | Sun shadows | Frame (wall clock, VSync off) | Shadow pass (GPU) |
  |---|---|---|
  | High (4 cascades × 2048², 100 m), far chunks not casting (default) | 26–27 ms | 23–24 ms |
  | High, every level casting (`ShadowMaxLod = 2`) | 29–30 ms | 26–27 ms |
  | 3 cascades × 2048², 100 m | 21 ms | 18 ms |
  | 2 cascades × 2048², 60 m | 15.6 ms | 13 ms |
  | 4 cascades × 1024², 100 m | 12.8–13.4 ms | 10.2–10.7 ms |
  | None | 8.4 ms (the display's 120 Hz) | — |

  At 1920×1080 the main pass grows by a few ms: 30 ms with the default shadows, 17.8 ms with 4 × 1024² (shadow pass
  10.9 ms), still display-capped without shadows.

  The CPU costs 0.75–0.9 ms per frame (p95 1.1–1.3 ms; 223 draws, 396 shadow draws) and allocates nothing. The GPU
  time is the shadow pass: alpha-tested leaf cards defeat the tile GPU's hidden-surface removal, so every leaf texel of
  every cascade runs the cut-out shader, and the cost follows cascades × resolution² × canopy overdraw (halving the
  resolution cuts it 2.5×; the wind's vertex work is about 10 %). A forest scene should use 2–3 cascades or 1024²
  maps; impostor or coarser-level shadow casters are the next step.
- **Collision** (Debug, `TreeStandTests.ReportsCollisionCost`): the trunks of 2 000 trees (64 bodies) add about 15 ms
  to a scatter's build and 0.01 ms to a physics frame with a character walking among them.

## Testing

`build/ez-tree-reference.mjs` runs Ez Tree's own generator (`git clone`, `checkout` the pin, `npm ci`, then
`node build/ez-tree-reference.mjs <checkout>`); it registers a small Node module hook because Ez Tree's sources are
written for a bundler. It writes `Tests/Assets/Trees/ez-tree-reference.json` (about 350 KB): RNG vectors and a hash of a
million draws, each preset's skeleton tips, and per preset and LOD the counts, hashes and every 97th position and normal.
Re-run it only when the pin moves, and review the diff. The C# tests use `BarkUv = EzTree` and `Scale = 1`.

The nodes (ADR 0158):

- **Unit:** `TreeMeshTests` (streams on the surfaces, `LodRange`, unsaved levels with one shared `CustomAabb` and one
  level per distance, the trunk capsule hit by a ray and removed with `Collision`, the materials per style and their
  sharing, regeneration after seed and options edits, the bake round trip and a tree drawn from a bake alone);
  `TreeStandTests` (chunk flooring, the variant hash, bucketing per chunk/variant/level with every tree in its
  chunk, materials and shared variants, `ShadowMaxLod`, a capsule per tree, saving the placements, the collision cost
  report); `OrmPackerTests`.
- **ADR 0172 unit:** `TreeClusterTests` (fewer, larger cards inside atlas cells, the twig parameters, atlas determinism, normals, thickness and dilation),
  `TreeImpostorTests` (octahedral round trips, the three-view blend, bake determinism, the scatter's impostor level and per-instance ranges), `TreeWindTests`
  (pivots on the branch chain, twigs bending more than branches, cluster cards carrying their branches' pivots, root flare and collars, determinism), `TreeSpeciesTests` (`LengthProfile`,
  painted content, presets), `MipChainTests` (coverage within 2 % per level), `FoliageMaterialBlockTests` (the foliage
  block, alpha to coverage, impostor packing, shadow density).
- **ADR 0172 render:** `tree-clusters`, `tree-impostor` (the impostors within 8 % of the mesh at 62 m), `tree-wind` (a
  later frame and the still run both differ), `tree-bark`, `tree-species`, and `tree-forest-g8e` (the tree-forest with
  every extension under the prepass and TAA) as a golden and a 0 B fly-through over 120 frames (the scene prewarms every batch for its first frames, as the Forest does).
- **Editor:** `Tree3DInspectorTests` (preset, import, dice, style, LOD table, Bake and its status, level names, icons with
  tooltips); `TreeVariantsTests` (G8b.7: meshes, collider scenes and the type, distinct seeds, a re-run keeping the
  type's settings and the scenes' UIDs, bare trees without the collider, the type scattering colliding trees on a
  terrain).
- **Render** (MoltenVK and lavapipe goldens): `tree-realistic` (an Oak Medium and a Pine Medium at level 0 at t = 1.5 s in a fixed
  wind; the still run must differ), `tree-lowpoly`, `tree-forest` (160 trees seen from the forest's edge; every chunk
  draws one level); `tree-forest --count 2000` as an allocation gate (0 B over 120 frames of the fly-through) and a CPU
  bar (< 4 ms in Release), with the per-cascade caster counts printed by the host. On a CPU device (lavapipe) the
  fly-through places at most 120 trees without sun shadows: the software rasterizer would need minutes for 2 000.

## Not yet

`RuntimeGeneration` modes, impostors in the bake (`Tree3D` draws none), the LOD table's switch sizes in pixels,
screen-space LOD selection from `GeometricError` (G6.4), Godot's per-node visibility-range fade margins (`Tree3D` levels
still switch hard; only `TreeScatter`'s per-instance levels fade), impostors on `Tree3D`, probe sampling at the
impostor's reconstructed position (G8e.1), LowPoly wind, `BarkTextureScale.y`, generation and bakes on worker threads at
run time, the trellis, `ITerrainObject` on tree scenes, and a GPU-driven per-instance cull (the per-instance levels
still run the vertex shader for every instance of a drawn batch).

## Changes from the proposal

The G8b proposal (accepted with every default on 2026-10-08, [ADR
0149](../../memory/decisions/0149-terrain-trees-water-engine-features.md)) was built in G8b.1–G8b.7 and G8e.5. It
differed here:

- **Port** ([ADR 0152](../../memory/decisions/0152-ez-tree-port.md)): as proposed, a literal port in doubles with
  continuous bark V by default and Ez Tree's mode for parity. `Custom0.y` is `level / 4` (the forest-slice contract), not
  `level / (levels + 1)`. Leaf and bark textures live in the engine's content, not the editor's, and are not copied into
  projects. The trellis is not ported (its slot is `TreeParams.ExtraForce`).
- **Levels of detail** ([ADR 0158](../../memory/decisions/0158-tree3d-tree-materials-treescatter.md)): three internal
  `TreeLod3D` children with visibility ranges and one shared `CustomAabb`, not a G6.4 `MeshLod` chain ending in the
  impostor; `ImpostorScreenHeight` became `TreeScatter.ImpostorDistance` (metres).
- **Bake:** `TreeMesh` holds the levels, trunk, options, seed, style and `BakeHash`, but no materials (code-made ORM
  textures; the options rebuild them) and no impostor. `TreeBaker` is `Tree3D.Bake`/`GenerateBake`. A stale bake shows
  the live tree in the editor only (ADR 0271).
- **Runtime generation:** `RuntimeGeneration` (`WhenNotBaked`, `Always`, `Never`) and the release-build error are not
  built: an unbaked tree always generates at load (decision 4).
- **Bark** is a PBR `FoliageMaterial3D` with the leaves' bend, not a static `StandardMaterial3D`, so leaves stay on their
  twigs; `FoliageMaterial3D.OrmTexture` carries its roughness.
- **Impostors** ([ADR 0172](../../memory/decisions/0172-ez-tree-foliage-quality.md)): baked on the CPU (no
  `SubViewportCapture` linear target), with a detail atlas (thickness, AO, leaf mask) beside albedo and normal + depth;
  drawn only by `TreeScatter`, as a level after the meshes, with per-instance IGN/Bayer cross-fades instead of a
  `MeshRenderer` dither band. `Tree3D` draws none. `Full` octahedral and 2048² atlases are not built (decision 6: 1024²).
- **Editor** (ADR 0271): the preset list holds every `TreePresets` name, the level foldouts are the generated option
  rows, the LOD table shows distances (switch sizes in pixels wait for G6.4's screen-space selection), and the impostor
  row is informational. Generation stays synchronous (decision 8).
- **Scatter** ([ADR 0274](../../memory/decisions/0274-tree-variants-and-scatter-scenes.md)): Create Collider is a toggle
  on Bake Variants, which also writes a `ScatterObjectType`. There is no `MultiMesh` objects mode (forests are
  `TreeScatter`'s, which came from ADR 0158 and is not in the proposal) and no backdrop `FoliageType` from a tree. The
  10 000-impostor allocation gate is `tree-forest --count 2000` and `tree-forest-g8e` (0 B).
- **Tests:** `foliage-wind` exists; the planned `foliage-shadow` golden is covered by `tree-realistic` and `tree-wind`
  (their still runs must differ, shadows included); `tree-impostor` compares impostor and mesh at 62 m within 8 %.
