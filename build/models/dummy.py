#!/usr/bin/env python3
"""Writes the dummies: the engine's standard humanoids (1.8 m, CC0), as rigged glTF binaries.

Usage: python3 build/models/dummy.py [output folder]     (needs numpy)

There are two, dummy.glb with cyan joints and dummy_female.glb with another shape and pink ones.

Each has the bones of the skinned test character (Tests/Assets/Models/Character/character.glb: 31 bones, T-pose, +Y up,
facing +Z, its left at +X) at its own proportions, and that character's ten clips. The clips turn bones and move only the
hips, whose rest is the same on both, so they fit as they are.

The body is a lattice around a dark core, with ball joints between the struts and eyes that glow. A strut follows one bone, so nothing
pinches at an elbow or a knee. Only the ribcage and the feet bend between bones. The rods of the lattice have no back,
because the core hides it.
"""
import json
import math
import pathlib
import struct
import sys
import zlib

import numpy as np

REPO = pathlib.Path(__file__).resolve().parents[2]
CLIPS_FROM = REPO / "Tests/Assets/Models/Character/character.glb"
OUTPUT = REPO / "Examples/Demo/Assets/Models/Dummy"

X, Y, Z = np.eye(3)
# The body has one material, whose texture is a cell of colour for each of these.
SHELL, CORE, JOINT, GLOW = range(4)

# Where the bones are at rest (m), for the middle and the left side. The neck is shorter than what gets a body in a ragdoll (5 cm), so the big
# head hangs on the chest: a small body between two heavy ones makes a ragdoll fly apart.
MIDDLE = {
    "Hips": (0, 1.0, 0), "Spine": (0, 1.10, 0), "Chest": (0, 1.21, 0), "UpperChest": (0, 1.31, 0),
    "Neck": (0, 1.41, 0), "Head": (0, 1.45, 0), "HeadTop": (0, 1.80, 0),
}
LEFT = {
    "Shoulder": (0.07, 1.33, 0), "UpperArm": (0.21, 1.33, 0), "LowerArm": (0.48, 1.33, 0), "Hand": (0.73, 1.33, 0),
    "Thumb1": (0.76, 1.33, 0.045), "Thumb2": (0.80, 1.33, 0.068), "Index1": (0.83, 1.33, 0.02), "Index2": (0.87, 1.33, 0.02),
    "UpperLeg": (0.10, 0.95, 0), "LowerLeg": (0.10, 0.52, 0), "Foot": (0.10, 0.10, 0), "Toe": (0.10, 0.04, 0.12),
}


def place(bone, reshape):
    name, _, side = bone.partition(".")
    p = np.array(MIDDLE[name], float) if not side else reshape(np.array(LEFT[name], float))
    return p * (-1, 1, 1) if side == "R" else p


class Body:
    """Triangles, every vertex with its colour and bone weights. The limbs go through `reshape`, a function of a point on the left side."""

    def __init__(self, reshape=lambda p: p):
        self.reshape = reshape
        self.points, self.normals, self.colours, self.weights, self.triangles = [], [], [], [], []

    def add(self, colour, points, triangles, weights, mirror=False):
        points = np.asarray(points, float)
        triangles = np.asarray(triangles, int)
        if mirror:
            points = points * (-1, 1, 1)
            triangles = triangles[:, ::-1]
        face = np.cross(points[triangles[:, 1]] - points[triangles[:, 0]], points[triangles[:, 2]] - points[triangles[:, 0]])
        normals = np.zeros_like(points)
        for corner in range(3):
            np.add.at(normals, triangles[:, corner], face)
        normals /= np.maximum(np.linalg.norm(normals, axis=1, keepdims=True), 1e-12)
        self.triangles.extend((triangles + len(self.points)).tolist())
        self.points.extend(points.tolist())
        self.normals.extend(normals.tolist())
        self.colours.extend([colour] * len(points))
        self.weights.extend(weights if isinstance(weights, list) else [weights(p) if callable(weights) else {weights: 1.0} for p in points])


def smooth(rows, steps):
    """Catmull-Rom through the rows."""
    rows = np.asarray(rows, float)
    padded = np.vstack([2 * rows[0] - rows[1], rows, 2 * rows[-1] - rows[-2]])
    out = []
    for i in range(1, len(padded) - 2):
        a, b, c, d = padded[i - 1:i + 3]
        for t in np.arange(steps) / steps:
            out.append(0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t ** 3))
    return np.array(out + [padded[-2]])


def shell(origin, along, across, front, rings, sides=12, steps=1, square=1.0, ends=("dome", "dome")):
    """A closed smooth shell. Each ring is (distance along, half width across, half depth to the front, shift to the front).
    An end is a dome, or a rim: the clean round edge that a ball joint sits in."""
    rings = [tuple(r) for r in smooth(rings, steps)]
    for ring, sign, end in ((rings[0], -1, ends[0]), (rings[-1], 1, ends[1])):
        size = min(ring[1:3])
        for height, inset in ((.35 * size, .7),) if end == "dome" else ((.006, 1 - .004 / size),):
            extra = (ring[0] + sign * height, ring[1] * inset, ring[2] * inset, ring[3])
            rings = [extra] + rings if sign < 0 else rings + [extra]
    origin = np.asarray(origin, float)
    circle = [tuple(math.copysign(abs(v) ** square, v) for v in (math.cos(a), math.sin(a))) for a in np.arange(sides) * 2 * math.pi / sides]
    around = lambda r: [origin + along * r[0] + across * (c * r[1]) + front * (s * r[2] + r[3]) for c, s in circle]
    points = [p for ring in rings for p in around(ring)]
    triangles = strip(len(rings), sides)
    for ring, end, flip in ((rings[0], ends[0], True), (rings[-1], ends[1], False)):
        first = 0 if flip else (len(rings) - 1) * sides
        if end == "rim":  # its cap has vertices of its own, so that the edge is sharp
            first = len(points)
            points += around(ring)
        triangles += cap(first, sides, flip)
    if np.dot(np.cross(across, front), along) < 0:
        triangles = [t[::-1] for t in triangles]
    return points, triangles


def strip(rings, sides):
    triangles = []
    for i in range(rings - 1):
        for k in range(sides):
            a, b = i * sides + k, i * sides + (k + 1) % sides
            triangles += [(a, b, b + sides), (a, b + sides, a + sides)]
    return triangles


def cap(first, sides, flip):
    triangles = [(first, first + k, first + k + 1) for k in range(1, sides - 1)]
    return [t[::-1] for t in triangles] if flip else triangles


def ball(centre, radius, sides=12):
    angles = np.linspace(-math.pi / 2, math.pi / 2, sides // 2 + 1)
    inner = [(radius * math.sin(a), radius * math.cos(a), radius * math.cos(a), 0) for a in angles[1:-1]]
    points = [np.asarray(centre) + (w * math.cos(t), y, d * math.sin(t)) for y, w, d, _ in inner for t in np.arange(sides) * 2 * math.pi / sides]
    triangles = [t[::-1] for t in strip(len(inner), sides)]
    bottom, top = len(points), len(points) + 1
    points += [np.asarray(centre) - (0, radius, 0), np.asarray(centre) + (0, radius, 0)]
    last = (len(inner) - 1) * sides
    for k in range(sides):
        triangles += [(bottom, k, (k + 1) % sides), (top, last + (k + 1) % sides, last + k)]
    return points, triangles


def rod(points, radius, sides=5):
    """A round rod through the points."""
    points = [np.asarray(p, float) for p in points]
    out = []
    for i, p in enumerate(points):
        along = points[min(i + 1, len(points) - 1)] - points[max(i - 1, 0)]
        along /= np.linalg.norm(along)
        across = np.cross(Y if abs(along[1]) < 0.9 else Z, along)
        across /= np.linalg.norm(across)
        up = np.cross(along, across)
        ends = [(-0.7, 0.7), (0, 1)] if i == 0 else [(0, 1), (0.7, 0.7)] if i == len(points) - 1 else [(0, 1)]
        for shift, scale in ends:
            for k in range(sides):
                a = 2 * math.pi * k / sides
                out.append(p + along * shift * radius + (across * math.cos(a) + up * math.sin(a)) * radius * scale)
    count = len(out) // sides
    return out, strip(count, sides) + cap(0, sides, True) + cap((count - 1) * sides, sides, False)


def wire(surface, places, radius, closed=False):
    """A rod along places on a surface, without the back that lies on the core."""
    points, triangles = [], []
    line = np.array([surface(*p) for p in places])
    for i, (place, p) in enumerate(zip(places, line)):
        before, after = (line[i - 1], line[(i + 1) % len(line)]) if closed else (line[max(i - 1, 0)], line[min(i + 1, len(line) - 1)])
        along = (after - before) / np.linalg.norm(after - before)
        a, v = place
        out = np.cross(surface(a + .01, v) - surface(a - .01, v), surface(a, v - .002) - surface(a, v + .002))
        out /= np.linalg.norm(out)
        side = np.cross(along, out)
        points += [p + radius * (out * math.cos(t) + side * math.sin(t)) for t in np.radians((-95, 0, 95))]
    for i in range(len(line) if closed else len(line) - 1):
        for k in range(2):
            a, b = i * 3 + k, (i + 1) % len(line) * 3 + k
            triangles += [(a, b + 1, a + 1), (a, b, b + 1)]
    return points, triangles


def skin(surface, angles, heights, inset):
    """The dark core under a lattice: the surface itself, a little smaller. It is open at both ends."""
    points = []
    for v in heights:
        middle = (surface(0, v) + surface(math.pi, v)) / 2
        for a in angles:
            p = surface(a, v)
            points.append(p - (p - middle) * inset / np.linalg.norm(p - middle))
    return points, strip(len(heights), len(angles))


def lens(centre, out, radius, height, sides, tall):
    """An eye: a raised oval disc."""
    out = np.asarray(out, float) / np.linalg.norm(out)
    across = np.cross(Y if abs(out[1]) < .9 else Z, out)
    across /= np.linalg.norm(across)
    up = np.cross(out, across)
    points = [centre + out * h + (across * math.cos(t) + up * tall * math.sin(t)) * radius * k
        for h, k in ((-height, 1), (height, .8)) for t in np.arange(sides) * 2 * math.pi / sides]
    return points, strip(2, sides) + cap(sides, sides, False)


def between(low, high, axis, start, stop):
    """Weights that go from one bone to the next along an axis."""
    def weights(p):
        t = min(max((p[axis] - start) / (stop - start), 0), 1)
        t = t * t * (3 - 2 * t)
        return {b: w for b, w in ((low, 1 - t), (high, t)) if w > 0}
    return weights


def waist(p):
    return between("Hips", "Spine", 1, 1.05, 1.13)(p) if p[1] < 1.13 else between("Spine", "Chest", 1, 1.13, 1.22)(p) if p[1] < 1.22 \
        else between("Chest", "UpperChest", 1, 1.22, 1.31)(p)


def ribcage(rows, shape=lambda p: p):
    """The surface of the ribcage, by angle (0 is the front) and height. Rows are (height, half width, half depth, shift to the front)."""
    rows = smooth(rows, 6)

    def surface(a, y):
        width, depth, shift = (np.interp(y, rows[:, 0], rows[:, i]) for i in (1, 2, 3))
        s, c = (math.copysign(abs(v) ** .9, v) for v in (math.sin(a), math.cos(a)))
        return shape(np.array((width * s, y, depth * c + shift)))
    return surface


def globe(centre, radius):
    """The surface of the head, by angle (0 is the front) and latitude."""
    return lambda a, v: np.array((0, centre, 0)) + radius * np.array((math.cos(v) * math.sin(a), math.sin(v), math.cos(v) * math.cos(a)))


def around(sides, v):
    return [(a, v) for a in np.arange(sides) * 2 * math.pi / sides]


def male():
    body = Body()
    body.add(SHELL, *shell((0, .98, 0), Y, X, Z, [(-.075, .036, .05, 0), (-.045, .066, .074, 0), (-.005, .104, .09, 0), (.035, .122, .095, 0),
        (.075, .122, .093, 0)], sides=20, square=.9, ends=("dome", "rim")), "Hips")
    trunk(body, ribcage([(1.03, .108, .08, 0), (1.09, .109, .08, 0), (1.17, .122, .09, .003), (1.26, .143, .102, .006), (1.33, .146, .098, .003),
        (1.385, .112, .078, 0)]), (1.085, 1.145, 1.205, 1.265, 1.325), 1.375, .0092)
    head(body, 1.6115, .18)
    for side in "LR":
        limbs(body, side)
    return body


def female():
    """Narrower shoulders, a bust, a waist and slimmer limbs. The bones of the arms and legs move with their struts."""
    body = Body(slimmer)
    body.add(SHELL, *shell((0, .98, 0), Y, X, Z, [(-.078, .034, .05, 0), (-.05, .07, .076, -.003), (-.012, .118, .095, -.007), (.022, .136, .098, -.008),
        (.055, .124, .09, -.005), (.082, .104, .078, -.002)], sides=22, square=.92, ends=("dome", "rim")), "Hips")
    trunk(body, ribcage([(1.03, .094, .07, 0), (1.085, .08, .064, 0), (1.13, .078, .063, .002), (1.2, .094, .074, .005), (1.27, .118, .084, .005),
        (1.33, .121, .08, 0), (1.385, .088, .062, -.004)], bust), (1.085, 1.135, 1.185, 1.235, 1.285, 1.335), 1.375, .0082)
    head(body, 1.6215, .17)
    for side in "LR":
        limbs(body, side)
    return body


def bust(p):
    """Moves a point of the ribcage forward, more the nearer it is to one of two places. The power makes the top round, not a peak."""
    out = 0
    for x in (-.055, .055):
        across, up = (p[0] - x) / .062, (p[1] - 1.262) / (.07 if p[1] > 1.262 else .055)
        out = math.hypot(out, .055 * math.exp(-.8 * (across * across + up * up) ** 1.6))
    return p + Z * out * min(max((p[2] + .02) / .06, 0), 1)


def slimmer(p):
    x, y, z = p
    if y > 1.2:
        thick = .84 if x < .71 else .88  # the hands keep a little more
        return np.array((.178 + (x - .21) * .96, 1.33 + (y - 1.33) * thick, z * thick))
    thick = .88 if y < .13 else .9
    return np.array((.1 + (x - .1) * thick, y, z * (thick if y > .13 else .9)))


def trunk(body, surface, rings, collar, radius):
    low = 1.045
    body.add(CORE, *skin(surface, np.arange(16) * math.pi / 8, [low, *rings, collar], .012), waist)
    for y in rings:
        body.add(SHELL, *wire(surface, around(18, y), radius, closed=True), waist)
    for a in (np.arange(12) + .5) * math.pi / 6:
        body.add(SHELL, *wire(surface, [(a, y) for y in np.linspace(low, collar, 7)], radius), waist)
    # The collar closes the top.
    top = np.array([surface(a, collar) for a in np.arange(16) * math.pi / 8])
    middle = top.mean(0)
    rows = [top + (top - middle) * .06 - (0, .012, 0), top + (top - middle) * .06 + (0, .004, 0), middle + (top - middle) * .75 + (0, .018, 0),
        middle + (top - middle) * .3 + (0, .022, 0)]
    body.add(SHELL, np.vstack(rows), strip(4, 16) + cap(48, 16, False), "UpperChest")
    body.add(CORE, *shell((0, 1.4, 0), Y, X, Z, [(-.03, .038, .038, 0), (.08, .038, .038, 0)], sides=10), "Neck")


def head(body, centre, radius):
    surface = globe(centre, radius)
    low, sill, brow, crown = np.radians((-54, -25, 27, 56))
    pole = math.radians(77)
    body.add(CORE, *ball((0, centre, 0), radius * .93, 16), "Head")
    # A window at the front, where the eyes are. The rest of the lattice goes around it.
    edge = math.radians(48)
    for v, sides in ((low, 14), (sill, 18), (brow, 18), (crown, 14)):
        body.add(SHELL, *wire(surface, around(sides, v), .0085, closed=True), "Head")
    body.add(SHELL, *wire(surface, [(a, 0) for a in np.linspace(edge, 2 * math.pi - edge, 16)], .0085), "Head")
    columns = np.linspace(edge, 2 * math.pi - edge, 10)
    for a in columns:
        body.add(SHELL, *wire(surface, [(a, v) for v in np.linspace(low, pole, 7)], .0085), "Head")
    for a in (-edge / 3, edge / 3):
        body.add(SHELL, *wire(surface, [(a, low), (a, sill)], .0085), "Head")
        body.add(SHELL, *wire(surface, [(a, v) for v in np.linspace(brow, pole, 4)], .0085), "Head")
    # The top is closed by a button, the bottom by a bowl.
    for colour, sign, start, out in ((SHELL, 1, 74, .008), (JOINT, -1, 53, .002)):
        latitudes = np.radians((start, (start + 90) / 2, 86))
        points = [p + (0, 0, 0) for v in latitudes for p in (globe(centre, radius + out)(a, sign * v) for a, _ in around(14, 0))]
        triangles = strip(3, 14) + cap(28, 14, False)
        body.add(colour, points, triangles if sign > 0 else [t[::-1] for t in triangles], "Head")
    for a in np.radians((-19, 19)):
        eye = globe(centre, radius * .945)(a, math.radians(3))
        body.add(GLOW, *lens(eye, eye - (0, centre, 0), radius * .15, .005, 14, 1.25), "Head")


def limbs(body, side):
    # Everything is made for the left and mirrored to the right.
    at = {name: np.array(p, float) for name, p in LEFT.items()}

    def add(colour, part, weights):
        points, triangles = part
        # The weights go by where a point was before it is reshaped.
        shares = [weights(np.asarray(p)) for p in points] if callable(weights) else [{f"{weights}.{side}": 1.0}] * len(points)
        body.add(colour, [body.reshape(np.asarray(p)) for p in points], triangles, shares, mirror=side == "R")

    # The shoulders and the hips are seen from all around, so they are finer.
    for bone, radius, sides in (("UpperArm", .066, 18), ("LowerArm", .051, 14), ("UpperLeg", .08, 18), ("LowerLeg", .066, 16), ("Foot", .042, 10)):
        add(JOINT, ball(at[bone], radius, sides), bone)
    # The shoulder sits in a cup of the chest.
    add(SHELL, shell(at["UpperArm"], X, Y, Z, [(-.115, .05, .062, 0), (-.06, .063, .07, 0), (-.03, .068, .07, 0)], sides=14, ends=("dome", "rim")),
        lambda p: {"UpperChest": 1.0})

    def struts(bone, end, rows, thick, across, front):
        """Four rods and the core between them, from (how far from the ball, how far apart) to the next bone."""
        along = (at[end] - at[bone]) / np.linalg.norm(at[end] - at[bone])
        for a, b in ((1, 1), (1, -1), (-1, -1), (-1, 1)):
            points, triangles = rod([at[bone] + along * s + (across * a + front * b) * w for s, w in rows], thick, 6)
            add(SHELL, (points[6:-6], strip(len(rows), 6)), bone)  # its ends are inside the balls
        spread = max(w for _, w in rows)
        points = [at[bone] + along * s + across * a * spread * k + front * b * spread * k for s, k in ((rows[0][0], .8), (rows[-1][0], .7))
            for a, b in ((1, 1), (1, -1), (-1, -1), (-1, 1))]
        core = strip(2, 4)
        if np.dot(np.cross(across, front), along) > 0:
            core = [t[::-1] for t in core]
        points, core = [points[i] for t in core for i in t], np.arange(24).reshape(8, 3)  # flat faces
        add(CORE, (points, core), bone)

    struts("UpperArm", "LowerArm", [(.045, .028), (.245, .024)], .0115, Y, Z)
    struts("LowerArm", "Hand", [(.028, .025), (.23, .022)], .0105, Y, Z)
    struts("UpperLeg", "LowerLeg", [(.045, .041), (.39, .032)], .0145, X, Z)
    struts("LowerLeg", "Foot", [(.04, .033), (.4, .028)], .0135, X, Z)

    # Mittens: a cuff, a palm, four thick fingers and a thumb.
    add(SHELL, shell(at["Hand"], X, Z, Y, [(-.02, .036, .036, 0), (.006, .037, .036, 0)], sides=12, ends=("rim", "rim")), "Hand")
    add(SHELL, shell(at["Hand"], X, Z, Y, [(.012, .034, .027, 0), (.045, .047, .029, 0), (.085, .052, .026, 0), (.104, .049, .02, 0)], sides=12, square=.8,
        ends=("rim", "dome")), "Hand")
    side_of = lambda name: f"{name}.{side}"
    knuckles = lambda low, high, start, stop: (lambda p: between(side_of(low), side_of(high), 0, start, stop)((abs(p[0]), p[1], p[2])))
    for i, length in enumerate((.05, .064, .067, .058)):  # the little finger first
        x, z = at["Hand"][0] + .098, (i - 1.5) * .0255
        line = [(x + length * t, at["Hand"][1] - .016 * t * t, z) for t in (0, .5, 1)]
        add(SHELL, rod(line, .0135), knuckles("Index1", "Index2", at["Index2"][0] - .008, at["Index2"][0] + .008))
    thumb = [at["Hand"] + (.03, -.002, .03), at["Thumb1"] + (.008, -.006, .012), at["Thumb2"] + (.004, -.01, .004), at["Thumb2"] + (.03, -.014, .006)]
    add(SHELL, rod(thumb, .0145), knuckles("Thumb1", "Thumb2", at["Thumb2"][0] - .008, at["Thumb2"][0] + .008))

    # The shoe has a flat sole that stands out all around.
    points, half = [], [(.9, 0), (1, .25), (1, .8), (.94, 1)]
    rings = [(-.112, .03, .055), (-.1, .046, .085), (-.06, .058, .122), (0, .062, .132), (.055, .063, .115), (.11, .066, .092), (.165, .06, .076), (.195, .046, .06),
        (.205, .03, .046)]
    for z, width, height in rings:
        outline = [(w * width, h * .026) for w, h in half] + [(.95 * width, .026 + (height - .026) * .45), (.76 * width, .026 + (height - .026) * .85),
            (.32 * width, height)]
        for x, y in outline + [(-x, y) for x, y in outline[::-1]]:
            points.append((at["Foot"][0] + x, y, z))
    sides = 14
    triangles = strip(len(rings), sides) + cap(0, sides, True) + cap((len(rings) - 1) * sides, sides, False)
    add(SHELL, (points, triangles), between(side_of("Foot"), side_of("Toe"), 2, .1, .14))


def image(colours):
    """A PNG with a square cell for each colour, side by side."""
    cell = 8
    row = b"\0" + b"".join(bytes(int(c[i:i + 2], 16) for i in (1, 3, 5)) * cell for c in colours)
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    header = struct.pack(">IIBBBBB", cell * len(colours), cell, 8, 2, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(row * cell, 9)) + chunk(b"IEND", b"")


def read_glb(path):
    data = path.read_bytes()
    size = struct.unpack("<I", data[12:16])[0]
    return json.loads(data[20:20 + size]), data[20 + size + 8:]


def write(path, body, joint, glow):
    source, source_bin = read_glb(CLIPS_FROM)
    skin_joints = source["skins"][0]["joints"]
    names = [source["nodes"][j]["name"] for j in skin_joints]
    binary, views, accessors = bytearray(), [], []

    def store(raw, target=None, **accessor):
        while len(binary) % 4:
            binary.append(0)
        views.append({"buffer": 0, "byteOffset": len(binary), "byteLength": len(raw), **({"target": target} if target else {})})
        binary.extend(raw)
        accessors.append({"bufferView": len(views) - 1, **accessor})
        return len(accessors) - 1

    count = len(body.points)
    position = np.round(np.array(body.points) * 65536) / 65536
    joints, amounts = np.zeros((count, 4), "u1"), np.zeros((count, 4), "<f4")
    for i, influence in enumerate(body.weights):
        for slot, (bone, amount) in enumerate(influence.items()):
            joints[i, slot], amounts[i, slot] = names.index(bone), amount
    # Every vertex is at the middle of its colour's cell.
    uv = np.array([((c + .5) / 4, .5) for c in body.colours], "<f4")
    primitive = {
        "attributes": {
            "POSITION": store(position.astype("<f4").tobytes(), 34962, componentType=5126, count=count, type="VEC3",
                min=position.min(0).tolist(), max=position.max(0).tolist()),
            "NORMAL": store(np.array(body.normals, "<f4").tobytes(), 34962, componentType=5126, count=count, type="VEC3"),
            "TEXCOORD_0": store(uv.tobytes(), 34962, componentType=5126, count=count, type="VEC2"),
            "JOINTS_0": store(joints.tobytes(), 34962, componentType=5121, count=count, type="VEC4"),
            "WEIGHTS_0": store(amounts.tobytes(), 34962, componentType=5126, count=count, type="VEC4"),
        },
        "indices": store(np.array(body.triangles, "<u2").tobytes(), 34963, componentType=5123, count=3 * len(body.triangles), type="SCALAR"),
        "material": 0,
    }

    images = []
    for colours in (("#F2F4F7", "#1A2233", joint, glow), ("#000000", "#000000", "#000000", glow)):
        store(image(colours))
        accessors.pop()  # an image has only a view
        images.append({"bufferView": len(views) - 1, "mimeType": "image/png"})

    inverse = np.tile(np.eye(4), (len(names), 1, 1))
    for i, name in enumerate(names):
        inverse[i, 3, :3] = -place(name, body.reshape)
    bind = store(inverse.astype("<f4").tobytes(), componentType=5126, count=len(names), type="MAT4")

    copied = {}

    def copy(index):
        if index not in copied:
            old = source["accessors"][index]
            view = source["bufferViews"][old["bufferView"]]
            start = view.get("byteOffset", 0)
            copied[index] = store(source_bin[start:start + view["byteLength"]], **{k: v for k, v in old.items() if k != "bufferView"})
        return copied[index]

    animations = []
    for clip in source["animations"]:
        samplers = [{**s, "input": copy(s["input"]), "output": copy(s["output"])} for s in clip["samplers"]]
        animations.append({**clip, "samplers": samplers})

    nodes = []
    parents = {child: i for i, n in enumerate(source["nodes"]) for child in n.get("children", [])}
    for i, node in enumerate(source["nodes"]):
        node = dict(node)
        if i in skin_joints:
            parent = place(source["nodes"][parents[i]]["name"], body.reshape) if parents[i] in skin_joints else np.zeros(3)
            node["translation"] = np.round(place(node["name"], body.reshape) - parent, 6).tolist()
        nodes.append(node)

    while len(binary) % 4:
        binary.append(0)
    document = {
        "asset": {"version": "2.0", "generator": "Mainframe Engine build/models/dummy.py (CC0)"},
        "scene": 0, "scenes": source["scenes"], "nodes": nodes,
        "skins": [{**source["skins"][0], "inverseBindMatrices": bind}],
        "meshes": [{"name": "Body", "primitives": [primitive]}],
        "materials": [{"name": "Dummy", "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}, "metallicFactor": 0, "roughnessFactor": .4},
            "emissiveTexture": {"index": 1}, "emissiveFactor": [1, 1, 1]}],
        "textures": [{"source": i} for i in range(len(images))], "images": images,
        "animations": animations, "accessors": accessors, "bufferViews": views, "buffers": [{"byteLength": len(binary)}],
    }
    text = json.dumps(document, separators=(",", ":")).encode()
    text += b" " * (-len(text) % 4)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(struct.pack("<4sII", b"glTF", 2, 28 + len(text) + len(binary)) + struct.pack("<I4s", len(text), b"JSON") + text
        + struct.pack("<I4s", len(binary), b"BIN\0") + binary)
    print(f"{path}: {len(body.triangles)} triangles, {count} vertices, {len(names)} bones, {len(animations)} clips, from {position[:, 1].min():.3f} to "
        f"{position[:, 1].max():.3f} m, {path.stat().st_size / 1024:.0f} KB")


if __name__ == "__main__":
    folder = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else OUTPUT
    write(folder / "dummy.glb", male(), "#5CDDE3", "#8CFFF6")
    write(folder / "dummy_female.glb", female(), "#F07AAA", "#FFB3D4")
