# ADR 0362 — Sprites and the 2D camera of entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/2d/sprites-of-entities.md

## Context

2D was nodes only. The canvas follows Godot's order, in which most of what a sprite looks like (z, colour, visibility, filter, material, the y-sort) comes from the nodes above it, found by walking the tree. Entities lie in chunks without
an order, and a 2D game may have tens of thousands of them.

## Decision

- **The order is a value, not a place in a tree.** `DrawOrder` has layer, z, order and how to sort by height. It makes a key of 192 bits, sorted with a radix sort that leaves out the bytes all keys share.
- **Parts name their parent.** `DepthSort.WithParent` is the one thing taken from another entity, as a hat must not go behind a tree that its wearer is in front of.
- **Nothing else is inherited.** The converter works out what a node had from those above it and writes it down.
- **One canvas.** Entities write into the `CanvasFrame` of the nodes, layer by layer and z by z, so the renderer, its shaders, lights and post effects are the same.
- **One implementation of the rules.** `CameraScroll2D` and `SpriteClock` are taken out of `Camera2D` and `AnimatedSprite2D`, which use them.
- **The rare is its own component.** `CanvasLook` holds material, light mask and filter, so that a plain sprite is smaller and its chunks fuller.
- **`CanvasView` tells systems what is seen**, as they cannot ask a viewport.

## Alternatives

- **An order from the hierarchy**: a walk over all entities each frame, for something a game of systems can say in a number.
- **Inherited colour and visibility**: a second propagation beside the one of the transforms, for few entities. It can come later as a component if games miss it.
- **A draw per sprite with instancing**: fewer bytes for the GPU, but another pipeline and other shaders than the nodes', which games' canvas shaders are written for.

## Consequences

- 10,000 moving sprites sorted by height take about a fifth of the time of the same nodes on the cloud machine (1.5 to 7.3 ms), with no allocation.
- Fading or hiding a group is a system over its parts.
- Sprites that share all of `DrawOrder` have no order that a game can count on.
