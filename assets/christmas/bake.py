"""Bake the Blender workshop directly into Meitou's static overlay vertex layout."""

from collections import defaultdict
import gzip
from pathlib import Path
import struct

import bpy
import numpy as np


def weathering():
    """Tileable RGBA masks for dust, chipped finish, wood grain and cloth."""
    rng = np.random.default_rng(1225)
    y, x = np.indices((256, 256))

    def noise(cols, rows):
        grid = rng.normal(size=(rows, cols))
        u, v = x * cols / 256, y * rows / 256
        i, j = u.astype(int), v.astype(int)
        a, b = u - i, v - j
        right, below = (i + 1) % cols, (j + 1) % rows
        top = grid[j, i] * (1 - a) + grid[j, right] * a
        bottom = grid[below, i] * (1 - a) + grid[below, right] * a
        return top * (1 - b) + bottom * b

    grit = noise(256, 256)
    dust = noise(5, 5) * .55 + noise(14, 14) * .45 + noise(48, 48) * .4 + grit * .24
    scratches = noise(9, 198) * .55 + noise(70, 70) + grit * .38
    chips = np.clip((scratches - dust - 1.15) * 2, 0, 1)
    rings = np.sin(np.pi * y / 4 + noise(4, 9) * 2 + noise(9, 39))
    wood = rings * .55 + noise(8, 95) * .72 + grit * .15
    weave = np.cos(np.pi * x / 2) * np.cos(np.pi * y / 2) + noise(80, 5) * .32 + grit * .24
    rgba = np.stack([.5 + dust * .31, chips, .5 + wood * .35, .5 + weave * .38], axis=-1)
    return np.rint(np.clip(rgba, 0, 1) * 255).astype('uint8').tobytes()


def finish(material, prop):
    """Match the finish numbers in ChristmasMaterial."""
    if material in {'Cherry', 'Candle', 'Mint', 'Blue', 'Rose'}:
        return 4
    if material in {'Brass', 'Pewter'}:
        return 1
    if material == 'Walnut':
        return 2
    if prop in {'Hat', 'Beard', 'Sleeve', 'Cuff', 'Jacket', 'Present'}:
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
            kind = finish(mesh.materials[triangle.material_index].name, root.name)
            target = groups[key + bytes([kind])]
            loops = reversed(triangle.loops) if mirrored else triangle.loops
            for index in loops:
                target.extend(vertex_bytes(vertices[mesh.loops[index].vertex_index], corners[index]))
    finally:
        evaluated.to_mesh_clear()


def bake():
    """Each top-level collection has a same-named empty marking the attachment pivot."""
    graph = bpy.context.evaluated_depsgraph_get()
    data = bytearray(b"MTX2")
    data.extend(weathering())
    for collection in sorted(bpy.context.scene.collection.children, key=lambda c: c.name):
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
