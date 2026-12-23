"""Bake the Blender workshop directly into Meitou's static overlay vertex layout."""

from collections import defaultdict
import gzip
from pathlib import Path
import struct

import bpy
import numpy as np


def tile(size):
    """Repeatable lattice noise with seamless edges."""
    rng = np.random.default_rng(1225)
    y, x = np.indices((size, size))

    def noise(cols, rows):
        grid = rng.normal(size=(rows, cols))
        u, v = x * cols / size, y * rows / size
        i, j = u.astype(int), v.astype(int)
        a, b = u - i, v - j
        right, below = (i + 1) % cols, (j + 1) % rows
        top = grid[j, i] * (1 - a) + grid[j, right] * a
        bottom = grid[below, i] * (1 - a) + grid[below, right] * a
        return top * (1 - b) + bottom * b

    return x, y, noise


def weathering():
    """Tileable RGBA masks for dust, chipped finish, wood grain and cloth."""
    x, y, noise = tile(256)
    grit = noise(256, 256)
    dust = noise(5, 5) * .55 + noise(14, 14) * .45 + noise(48, 48) * .4 + grit * .24
    scratches = noise(9, 198) * .55 + noise(70, 70) + grit * .38
    chips = np.clip((scratches - dust - 1.15) * 2, 0, 1)
    rings = np.sin(np.pi * y / 4 + noise(4, 9) * 2 + noise(9, 39))
    wood = rings * .55 + noise(8, 95) * .72 + grit * .15
    weave = np.cos(np.pi * x / 2) * np.cos(np.pi * y / 2) + noise(80, 5) * .32 + grit * .24
    rgba = np.stack([.5 + dust * .31, chips, .5 + wood * .35, .5 + weave * .38], axis=-1)
    return np.rint(np.clip(rgba, 0, 1) * 255).astype('uint8').tobytes()


def coachwork():
    """Painted side planks in RGB, unpainted floorboard luminance in alpha. Each board is 32 texels wide."""
    x, y, noise = tile(512)
    grit = noise(512, 512)
    clouds = noise(9, 9) * .52 + noise(27, 24) * .32 + noise(88, 90) * .26
    fibres = noise(10, 260)
    knot = np.sin(y * np.pi / 4 + 3 * noise(6, 32) + fibres)
    grain = .12 * fibres + .11 * knot + .055 * grit
    board = y // 32
    distance = y % 32 + .3 * noise(18, 30)
    seam = np.minimum(distance, 32 - distance)
    bevel = 1 - .73 * np.exp(-seam**2 / 2) + .25 * np.exp(-(distance - 2.2)**2)
    tone = .96 + .09 * np.sin(17 * board) + grain + .18 * clouds
    bare = np.clip(tone * bevel, 0, 1.65)

    # Break the lacquer along exposed edges and in long scratches following the fibres.
    abrasion = clouds + .42 * fibres + .2 * grit + .86 * np.exp(-seam**2 / 10)
    wear = np.clip((abrasion - .73) * 2.6, 0, 1)
    paint = np.array([.59, .132, .104]) * ((tone - grain * .45) * bevel)[..., None]
    timber = bare[..., None] * np.array([.66, .425, .234])
    colour = paint + (timber - paint) * wear[..., None]

    # Recessed brass pins, offset on alternate boards, with a dark rim and a sunlit lip.
    dx = (x + board * 64 + 64) % 128 - 64
    dy = y % 32 - 16
    radius = np.hypot(dx, dy)
    colour *= (1 - .64 * np.exp(-radius**2 / 32))[..., None]
    brass = np.clip(.82 + .12 * (dy - dx) + grain, .35, 1.42)
    colour[radius < 3.6] = np.array([.79, .58, .29]) * brass[radius < 3.6, None]
    rgba = np.dstack((colour, bare * .62))
    return np.rint(np.clip(rgba, 0, 1) * 255).astype('uint8').tobytes()


def finish(material, prop, obj):
    """Match the finish numbers in ChristmasMaterial."""
    if prop == 'Sleigh':
        if material == 'Cranberry' and not obj.startswith(('Parcel', 'Lid')):
            return 5
        if material == 'Walnut':
            return 6
        if material == 'Brass':
            return 7
    if material in {'Cherry', 'Candle', 'Mint', 'Blue', 'Rose'}:
        return 4
    if material in {'Brass', 'Pewter'}:
        return 1
    if material == 'Walnut':
        return 2
    if prop in {'Hat', 'Sleeve', 'Cuff', 'Jacket', 'Present'}:
        return 3
    return 0


def vertex_bytes(vertex, normal):
    """Blender Z-up, facing -Y, to game Y-up, facing +Z."""
    return struct.pack("<6f", vertex.x, vertex.z, -vertex.y, normal.x, normal.z, -normal.y)


def collect(root, obj, graph, groups):
    """Freeze modifiers, curves, transforms and split normals relative to the prop origin."""
    evaluated = obj.evaluated_get(graph)
    mesh = evaluated.to_mesh()
    try:
        matrix = root.matrix_world.inverted() @ evaluated.matrix_world
        normals = matrix.to_3x3().inverted().transposed()
        vertices = [matrix @ v.co for v in mesh.vertices]
        corners = [(normals @ n.vector).normalized() for n in mesh.corner_normals]
        mirrored = matrix.to_3x3().determinant() < 0

        mesh.calc_loop_triangles()
        for triangle in mesh.loop_triangles:
            colour = mesh.materials[triangle.material_index].diffuse_color
            key = bytes(round(min(1, max(0, c)) ** (1 / 2.2) * 255) for c in colour[:3])
            kind = finish(mesh.materials[triangle.material_index].name, root.name, obj.name)
            target = groups[key + bytes([kind])]
            loops = reversed(triangle.loops) if mirrored else triangle.loops
            for index in loops:
                target.extend(vertex_bytes(vertices[mesh.loops[index].vertex_index], corners[index]))
    finally:
        evaluated.to_mesh_clear()


def bake():
    """Each top-level collection has a same-named empty marking the attachment pivot."""
    graph = bpy.context.evaluated_depsgraph_get()
    data = bytearray(b"MTX3")
    data.extend(weathering())
    data.extend(coachwork())
    for collection in sorted(bpy.context.scene.collection.children, key=lambda c: c.name):
        # Keep the original workshop beard for reference. Players wear a skinned base game attachment.
        if collection.name == "Beard":
            continue
        root = collection.objects[collection.name]
        groups = defaultdict(bytearray)
        for obj in sorted(collection.all_objects, key=lambda o: o.name):
            if obj.type in {"MESH", "CURVE"} and not obj.hide_render:
                collect(root, obj, graph, groups)

        name = collection.name.encode("ascii")
        if not groups:
            raise ValueError(f"No surfaces in {collection.name}")
        data.extend(bytes([len(name)]) + name + bytes([len(groups)]))
        for colour, vertices in sorted(groups.items()):
            data.extend(colour + struct.pack("<I", len(vertices) // 24) + vertices)
        print(collection.name, sum(map(len, groups.values())) // 72, "triangles")

    Path(__file__).with_name("Christmas.mtx.gz").write_bytes(gzip.compress(data, compresslevel=6, mtime=0))


bake()
