"""Bake the Blender workshop directly into Meitou's static overlay vertex layout."""

from collections import defaultdict
import gzip
from pathlib import Path
import struct

import bpy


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
            target = groups[key]
            loops = reversed(triangle.loops) if mirrored else triangle.loops
            for index in loops:
                target.extend(vertex_bytes(vertices[mesh.loops[index].vertex_index], corners[index]))
    finally:
        evaluated.to_mesh_clear()


def bake():
    """Each top-level collection has a same-named empty marking the attachment pivot."""
    graph = bpy.context.evaluated_depsgraph_get()
    data = bytearray(b"MTX1")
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
