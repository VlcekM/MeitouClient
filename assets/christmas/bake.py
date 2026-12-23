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


def import_meshes(name):
    """Import into the disposable bake session, keeping the workshop file untouched."""
    existing = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(Path(__file__).with_name(name)))
    return sorted((o for o in bpy.data.objects if o not in existing and o.type == "MESH"), key=lambda o: o.name)


def pixels(image, side):
    """Keep texture bytes in display space, with the bottom row at V=0 as in Blender."""
    assert tuple(image.size) == (side, side)
    values = np.empty(side * side * 4, dtype=np.float32)
    image.pixels.foreach_get(values)
    return np.rint(np.clip(values, 0, 1) * 255).astype('uint8').tobytes()


def imported(objects, sleigh):
    """Fit the supplied deck under the rider and the decorated spruce to the original tree height."""
    from mathutils import Vector
    groups = defaultdict(bytearray)
    colours = {'bauble_gold': (255, 184, 56, 1), 'bauble_silver': (215, 224, 224, 1),
               'bauble_red': (208, 35, 29, 1), 'bauble_cap': (178, 136, 65, 1),
               'bulb': (255, 227, 151, 4), 'straw': (243, 181, 73, 1), 'red_thread': (170, 35, 29, 3),
               'tree_needles_1': (255, 255, 255, 6), 'light_wire': (27, 38, 29, 0),
               'tree_branch_1': (99, 69, 45, 2), 'tree_bark_1': (95, 63, 39, 2)}
    for obj in objects:
        mesh = obj.data
        matrix = obj.matrix_world
        normals = matrix.to_3x3().inverted().transposed()
        mesh.calc_loop_triangles()
        for triangle in mesh.loop_triangles:
            name = mesh.materials[triangle.material_index].name.removesuffix('_satin')
            paint = (255, 255, 255, 5) if sleigh else colours.get(name, (48, 65, 49, 1))
            target = groups[bytes(paint)]
            # The spruce's needle cards are double sided, but the marker pass culls back faces.
            indices = triangle.loops
            if paint[3] == 6:
                indices = (*indices, *reversed(indices))
            for index in indices:
                v = matrix @ mesh.vertices[mesh.loops[index].vertex_index].co
                n = (normals @ mesh.corner_normals[index].vector).normalized()
                v = (v + Vector((0, .30, .192))) * 30 if sleigh else v * 25
                if paint[3] in (5, 6):
                    uv = mesh.uv_layers.active.data[index].uv
                    # A 24-bit RGB normal fits exactly in the third float of the shared marker attribute.
                    packed = sum(round((c + 1) * 127.5) << (8 * i) for i, c in enumerate((n.x, n.z, -n.y)))
                    target.extend(struct.pack("<6f", v.x, v.z, -v.y, uv.x, uv.y, packed))
                else:
                    target.extend(vertex_bytes(v, n))
    return groups


def finish(material, prop):
    """Match the finish numbers in ChristmasMaterial."""
    if material in {'Cherry', 'Candle', 'Mint', 'Blue', 'Rose'}:
        return 4
    if material in {'Brass', 'Pewter'}:
        return 1
    if material == 'Walnut':
        return 2
    if prop == "Present":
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
        if root.name == 'Reins':
            # Move the old tow fittings from 9.6 to 3.2 forward without moving the harness on the lead pair.
            for v in vertices:
                v.y += 6.4 * (41 + v.y) / (41 - 9.6)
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
    props = list(bpy.context.scene.collection.children)
    sleigh = import_meshes("Sleigh.glb")
    tree = import_meshes("Spruce.glb")
    shader = next(n for n in sleigh[0].active_material.node_tree.nodes if n.type == 'BSDF_PRINCIPLED')
    wood = shader.inputs['Base Color'].links[0].from_node.image
    needles = bpy.data.images.load(str(Path(__file__).with_name('Needles.png')))
    graph = bpy.context.evaluated_depsgraph_get()
    data = bytearray(b"MTX4")
    data.extend(weathering())
    data.extend(pixels(wood, 1024))
    data.extend(pixels(needles, 512))
    for collection in sorted(props, key=lambda c: c.name):
        # Workshop costume pieces are references. Players wear skinned meshes.
        if collection.name in {"Beard", "Hat", "Jacket", "Sleeve", "Cuff"}:
            continue
        if collection.name in {"Tree", "Sleigh"}:
            groups = imported(sleigh, True) if collection.name == "Sleigh" else imported(tree, False)
        else:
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
