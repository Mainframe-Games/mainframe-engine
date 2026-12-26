#!/usr/bin/env python3
"""Writes the mannequin: the engine's standard humanoid (1.8 m, CC0), as a rigged glTF binary.

Usage: python3 build/models/mannequin.py [output.glb]     (needs numpy)

It has the bones of the skinned test character (Tests/Assets/Models/Character/character.glb: 31 bones, T-pose, +Y up,
facing +Z, its left at +X) at its own proportions, and that character's ten clips. The clips turn bones and move only the
hips, whose rest is the same on both, so they fit as they are.

The body is hard shells on ball joints, as an artist's mannequin: a shell follows one bone, so nothing pinches at an elbow
or a knee. Only the waist and the feet bend between bones.
"""
import json
import math
import pathlib
import struct
import sys

import numpy as np

REPO = pathlib.Path(__file__).resolve().parents[2]
CLIPS_FROM = REPO / "Tests/Assets/Models/Character/character.glb"
OUTPUT = REPO / "Examples/Demo/Assets/Models/Mannequin/mannequin.glb"

X, Y, Z = np.eye(3)
SHELL, JOINT, ACCENT = 0, 1, 2
MATERIALS = [("Shell", "#ECE7DC", 0.4), ("Joint", "#172554", 0.45), ("Accent", "#F59E0B", 0.35)]

# Where the bones are at rest (m), for the middle and the left side.
MIDDLE = {
    "Hips": (0, 1.0, 0), "Spine": (0, 1.10, 0), "Chest": (0, 1.22, 0), "UpperChest": (0, 1.35, 0),
    "Neck": (0, 1.50, 0), "Head": (0, 1.57, 0), "HeadTop": (0, 1.80, 0),
}
LEFT = {
    "Shoulder": (0.07, 1.44, 0), "UpperArm": (0.20, 1.44, 0), "LowerArm": (0.48, 1.44, 0), "Hand": (0.74, 1.44, 0),
    "Thumb1": (0.77, 1.44, 0.04), "Thumb2": (0.81, 1.44, 0.06), "Index1": (0.83, 1.44, 0.02), "Index2": (0.87, 1.44, 0.02),
    "UpperLeg": (0.10, 0.95, 0), "LowerLeg": (0.10, 0.52, 0), "Foot": (0.10, 0.10, 0), "Toe": (0.10, 0.04, 0.12),
}


def place(bone):
    name, _, side = bone.partition(".")
    p = np.array(MIDDLE[name] if not side else LEFT[name], float)
    return p * (-1, 1, 1) if side == "R" else p


class Body:
    """Triangles per material, every vertex with its bone weights."""

    def __init__(self):
        self.parts = [([], [], [], []) for _ in MATERIALS]  # positions, normals, weights, triangles

    def add(self, material, points, triangles, weights, mirror=False):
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
        all_points, all_normals, all_weights, all_triangles = self.parts[material]
        all_triangles.extend((triangles + len(all_points)).tolist())
        all_points.extend(points.tolist())
        all_normals.extend(normals.tolist())
        all_weights.extend(weights(p) if callable(weights) else {weights: 1.0} for p in points)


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


def between(low, high, axis, start, stop):
    """Weights that go from one bone to the next along an axis."""
    def weights(p):
        t = min(max((p[axis] - start) / (stop - start), 0), 1)
        t = t * t * (3 - 2 * t)
        return {b: w for b, w in ((low, 1 - t), (high, t)) if w > 0}
    return weights


def waist(p):
    return between("Hips", "Spine", 1, 1.06, 1.12)(p) if p[1] < 1.12 else between("Spine", "Chest", 1, 1.12, 1.2)(p) if p[1] < 1.2 \
        else between("Chest", "UpperChest", 1, 1.2, 1.27)(p)


def build():
    body = Body()
    body.add(SHELL, *shell((0, 0.98, 0), Y, X, Z, [(-.07, .05, .056, 0), (-.045, .092, .08, 0), (-.01, .137, .095, -.003), (.03, .156, .1, -.005),
        (.07, .15, .097, 0), (.097, .133, .087, 0)], sides=22, square=.95, ends=("dome", "rim")), "Hips")
    body.add(JOINT, *shell((0, 1.05, 0), Y, X, Z, [(0, .108, .073, 0), (.05, .108, .074, .003), (.11, .11, .075, .005), (.2, .11, .075, .005)],
        sides=16), waist)
    body.add(SHELL, *shell((0, 1.435, 0), Y, X, Z, [(-.195, .126, .088, .007), (-.172, .138, .097, .01), (-.12, .15, .106, .012), (-.02, .166, .113, .01),
        (.035, .152, .097, 0), (.07, .108, .075, -.005), (.09, .062, .053, -.005)], sides=22, square=.95, ends=("rim", "dome")), "UpperChest")
    body.add(JOINT, *shell((0, 1.5, 0), Y, X, Z, [(-.02, .046, .046, 0), (.04, .042, .042, 0), (.1, .044, .044, 0)]), "Neck")
    # The head is 23 cm high and ends at 1.80 m.
    body.add(SHELL, *shell((0, 1.667, 0), Y, X, Z, [(-.105, .046, .053, .026), (-.09, .058, .068, .02), (-.05, .074, .088, .01), (.02, .086, .104, 0),
        (.07, .082, .1, -.002), (.1, .068, .085, -.004), (.12, .043, .055, -.005)], sides=20), "Head")
    # A line where the eyes look out. No face: it stands in for anybody.
    eyes = [(.0865 * math.sin(a), 1.69, .1045 * math.cos(a)) for a in np.radians(np.linspace(-42, 42, 5))]
    body.add(JOINT, *rod(eyes, .009), "Head")
    # The diamond of the engine's logo, on the chest. Flat faces, so no two share a vertex.
    rings = [[(k[0] * r, 1.392 + k[1] * r, z) for k in ((1, 0), (0, 1), (-1, 0), (0, -1))] for r, z in ((.049, .105), (.049, .131), (.041, .137))]
    for i in range(2):
        for k in range(4):
            quad = [rings[i][k], rings[i][(k + 1) % 4], rings[i + 1][(k + 1) % 4], rings[i + 1][k]]
            body.add(ACCENT, quad, [(0, 1, 2), (0, 2, 3)], "UpperChest")
    body.add(ACCENT, rings[2], [(0, 1, 2), (0, 2, 3)], "UpperChest")
    for side in "LR":
        limbs(body, side)
    return body


def limbs(body, side):
    # Everything is made for the left and mirrored to the right.
    at = {name: np.array(p, float) for name, p in LEFT.items()}

    def add(material, part, weights):
        body.add(material, *part, weights if callable(weights) else f"{weights}.{side}", mirror=side == "R")

    # The shoulders and the hips cut into the body, so they are finer. The others only show between two rims.
    for bone, radius, sides in (("UpperArm", .06, 16), ("LowerArm", .042, 12), ("Hand", .029, 10), ("UpperLeg", .078, 18), ("LowerLeg", .056, 12),
            ("Foot", .038, 12)):
        add(JOINT, ball(at[bone], radius, sides), bone)
    # Along the arm the shells go out to +X, palms down. A rim is wider than its ball where it holds it.
    add(SHELL, shell(at["UpperArm"], X, Y, Z, [(.042, .055, .056, 0), (.07, .059, .061, 0), (.12, .055, .056, 0), (.2, .047, .048, 0), (.25, .041, .041, 0)],
        sides=13, ends=("rim", "rim")), "UpperArm")
    add(SHELL, shell(at["LowerArm"], X, Z, Y, [(.032, .042, .042, 0), (.06, .047, .047, 0), (.1, .047, .047, 0), (.17, .038, .037, 0), (.236, .031, .029, 0)],
        ends=("rim", "rim")), "LowerArm")
    add(SHELL, shell(at["Hand"], X, Z, Y, [(.018, .029, .027, 0), (.04, .034, .021, 0), (.068, .041, .02, 0), (.09, .039, .016, 0)], sides=10,
        ends=("rim", "dome")), "Hand")
    side_of = lambda name: f"{name}.{side}"
    knuckles = lambda low, high, start, stop: (lambda p: between(side_of(low), side_of(high), 0, start, stop)((abs(p[0]), p[1], p[2])))
    for i, length in enumerate((.055, .071, .075, .062)):  # the little finger first
        z = (i - 1.5) * .0195
        x = at["Hand"][0] + .088
        line = [(x + length * t, at["Hand"][1] - .012 * t * t, z) for t in (0, .6, 1)]
        add(SHELL, rod(line, .0092), knuckles("Index1", "Index2", at["Index2"][0] - .008, at["Index2"][0] + .008))
    thumb = [at["Hand"] + (.03, -.002, .024), at["Thumb1"] + (.006, -.004, 0), at["Thumb2"] + (0, -.005, 0), at["Thumb2"] + (.03, -.007, .006)]
    add(SHELL, rod(thumb, .0108), knuckles("Thumb1", "Thumb2", at["Thumb2"][0] - .008, at["Thumb2"][0] + .008))
    # Down the leg.
    add(SHELL, shell(at["UpperLeg"], -Y, X, Z, [(.05, .073, .077, 0), (.08, .082, .088, .001), (.13, .084, .091, .004), (.27, .069, .073, .006),
        (.36, .06, .062, .004), (.392, .053, .055, .002)], sides=15, ends=("rim", "rim")), "UpperLeg")
    add(SHELL, shell(at["LowerLeg"], -Y, X, Z, [(.042, .052, .054, 0), (.07, .057, .06, -.004), (.125, .058, .063, -.011), (.26, .045, .047, -.004),
        (.392, .037, .038, 0)], sides=13, ends=("rim", "rim")), "LowerLeg")

    # The foot is closed by hand so that its sole is flat on the ground.
    heel_to_toe = smooth([(-.066, .028, .055), (-.05, .038, .082), (0, .042, .094), (.05, .046, .08), (.105, .051, .056), (.155, .047, .04), (.18, .033, .028)], 1)
    points, sides = [], 12
    rings = [(z, w * k, h * k) for (z, w, h), k in ((heel_to_toe[0] - (.012, 0, 0), .6),)] + [tuple(r) for r in heel_to_toe] \
        + [(z, w * k, h * k) for (z, w, h), k in ((heel_to_toe[-1] + (.01, 0, 0), .6),)]
    for z, width, height in rings:
        for k in range(sides):
            a = 2 * math.pi * k / sides
            c, s = math.cos(a), math.sin(a)
            width_here = width * math.copysign(abs(c) ** .8, c) * (1 if s < 0 else 1 - .25 * s)
            y = height * .42 + (height * .58 * s if s > 0 else height * .42 * math.copysign(abs(s) ** .45, s))
            points.append((at["Foot"][0] + width_here, y, z))
    triangles = strip(len(rings), sides) + cap(0, sides, True) + cap((len(rings) - 1) * sides, sides, False)
    add(SHELL, (points, triangles), between(side_of("Foot"), side_of("Toe"), 2, .1, .14))


def read_glb(path):
    data = path.read_bytes()
    size = struct.unpack("<I", data[12:16])[0]
    return json.loads(data[20:20 + size]), data[20 + size + 8:]


def linear(colour):
    channels = [int(colour[i:i + 2], 16) / 255 for i in (1, 3, 5)]
    return [round(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4, 5) for c in channels] + [1]


def write(path):
    source, source_bin = read_glb(CLIPS_FROM)
    skin_joints = source["skins"][0]["joints"]
    names = [source["nodes"][j]["name"] for j in skin_joints]
    body = build()
    binary, views, accessors = bytearray(), [], []

    def store(raw, target=None, **accessor):
        while len(binary) % 4:
            binary.append(0)
        views.append({"buffer": 0, "byteOffset": len(binary), "byteLength": len(raw), **({"target": target} if target else {})})
        binary.extend(raw)
        accessors.append({"bufferView": len(views) - 1, **accessor})
        return len(accessors) - 1

    primitives = []
    for material, (points, normals, weights, triangles) in enumerate(body.parts):
        position = np.round(np.array(points) * 65536) / 65536
        normal = np.array(normals, "<f4")
        joints, amounts = np.zeros((len(points), 4), "u1"), np.zeros((len(points), 4), "<f4")
        for i, influence in enumerate(weights):
            for slot, (bone, amount) in enumerate(influence.items()):
                joints[i, slot], amounts[i, slot] = names.index(bone), amount
        # Seen from the front, 1.8 m to a side, for a game that wants a texture on it.
        uv = np.stack([position[:, 0] / 1.8 + .5, 1 - position[:, 1] / 1.8], 1)
        count = len(points)
        primitives.append({
            "attributes": {
                "POSITION": store(position.astype("<f4").tobytes(), 34962, componentType=5126, count=count, type="VEC3",
                    min=position.min(0).tolist(), max=position.max(0).tolist()),
                "NORMAL": store(normal.tobytes(), 34962, componentType=5126, count=count, type="VEC3"),
                "TEXCOORD_0": store(uv.astype("<f4").tobytes(), 34962, componentType=5126, count=count, type="VEC2"),
                "JOINTS_0": store(joints.tobytes(), 34962, componentType=5121, count=count, type="VEC4"),
                "WEIGHTS_0": store(amounts.tobytes(), 34962, componentType=5126, count=count, type="VEC4"),
            },
            "indices": store(np.array(triangles, "<u2").tobytes(), 34963, componentType=5123, count=3 * len(triangles), type="SCALAR"),
            "material": material,
        })

    inverse = np.tile(np.eye(4), (len(names), 1, 1))
    for i, name in enumerate(names):
        inverse[i, 3, :3] = -place(name)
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
            parent = place(source["nodes"][parents[i]]["name"]) if parents[i] in skin_joints else np.zeros(3)
            node["translation"] = np.round(place(node["name"]) - parent, 6).tolist()
        nodes.append(node)

    while len(binary) % 4:
        binary.append(0)
    document = {
        "asset": {"version": "2.0", "generator": "Mainframe Engine build/models/mannequin.py (CC0)"},
        "scene": 0, "scenes": source["scenes"], "nodes": nodes,
        "skins": [{**source["skins"][0], "inverseBindMatrices": bind}],
        "meshes": [{"name": "Body", "primitives": primitives}],
        "materials": [{"name": name, "pbrMetallicRoughness": {"baseColorFactor": linear(colour), "metallicFactor": 0, "roughnessFactor": rough}}
            for name, colour, rough in MATERIALS],
        "animations": animations, "accessors": accessors, "bufferViews": views, "buffers": [{"byteLength": len(binary)}],
    }
    text = json.dumps(document, separators=(",", ":")).encode()
    text += b" " * (-len(text) % 4)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(struct.pack("<4sII", b"glTF", 2, 28 + len(text) + len(binary)) + struct.pack("<I4s", len(text), b"JSON") + text
        + struct.pack("<I4s", len(binary), b"BIN\0") + binary)
    triangles = sum(len(p[3]) for p in body.parts)
    top = max(max(q[1] for q in p[0]) for p in body.parts)
    bottom = min(min(q[1] for q in p[0]) for p in body.parts)
    print(f"{path}: {triangles} triangles, {len(names)} bones, {len(animations)} clips, from {bottom:.3f} to {top:.3f} m, {path.stat().st_size / 1024:.0f} KB")


if __name__ == "__main__":
    write(pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else OUTPUT)
