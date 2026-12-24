"""Export static Christmas props from the Blender workshop."""

from pathlib import Path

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
    return np.rint(np.clip(rgba, 0, 1) * 255).astype('uint8')


def prop(collection, graph):
    """Combine the visible pieces at their attachment pivot, keeping split normals and material groups."""
    root = collection.objects[collection.name]
    materials = []
    positions, normals, faces, slots = [], [], [], []
    for obj in sorted(collection.all_objects, key=lambda o: o.name):
        if obj.type not in {"MESH", "CURVE"} or obj.hide_render:
            continue
        evaluated = obj.evaluated_get(graph)
        mesh = evaluated.to_mesh()
        try:
            matrix = root.matrix_world.inverted() @ evaluated.matrix_world
            transform = matrix.to_3x3().inverted().transposed()
            mirrored = matrix.to_3x3().determinant() < 0
            start = len(positions)
            for vertex in mesh.vertices:
                v = matrix @ vertex.co
                if collection.name == "Reins":
                    # Move the tow fittings from 9.6 to 3.2 forward without moving the harness on the lead pair.
                    v.y += 6.4 * (41 + v.y) / (41 - 9.6)
                positions.append(v)

            mesh.calc_loop_triangles()
            for triangle in mesh.loop_triangles:
                material = mesh.materials[triangle.material_index]
                if material not in materials:
                    materials.append(material)
                slots.append(materials.index(material))
                loops = list(triangle.loops)
                if mirrored:
                    loops.reverse()
                faces.append(tuple(start + mesh.loops[i].vertex_index for i in loops))
                normals.extend((transform @ mesh.corner_normals[i].vector).normalized() for i in loops)
        finally:
            evaluated.to_mesh_clear()

    result = bpy.data.meshes.new(collection.name)
    result.from_pydata(positions, [], faces)
    for material in materials:
        shader = next(n for n in material.node_tree.nodes if n.type == 'BSDF_PRINCIPLED')
        shader.inputs['Base Color'].default_value = material.diffuse_color
        result.materials.append(material)
    for face, slot in zip(result.polygons, slots):
        face.material_index = slot
        face.use_smooth = True
    result.normals_split_custom_set(normals)
    return result


def bake():
    """Export just the workshop props. The sleigh, tree and skinned clothes ship separately."""
    folder = Path(__file__).parent
    graph = bpy.context.evaluated_depsgraph_get()
    bpy.ops.object.select_all(action="DESELECT")
    for collection in list(bpy.context.scene.collection.children):
        if collection.name in {"Beard", "Hat", "Jacket", "Sleeve", "Cuff", "Tree", "Sleigh"}:
            continue
        mesh = prop(collection, graph)
        collection.objects[collection.name].name += " pivot"
        obj = bpy.data.objects.new(collection.name, mesh)
        bpy.context.scene.collection.objects.link(obj)
        obj.select_set(True)

    bpy.ops.export_scene.gltf(filepath=str(folder / "Workshop.glb"), use_selection=True, export_texcoords=False)
    image = bpy.data.images.new("Weathering", width=256, height=256, alpha=True, is_data=True)
    image.alpha_mode = 'CHANNEL_PACKED'
    image.pixels.foreach_set(np.flipud(weathering()).astype(np.float32).ravel() / 255)
    image.filepath_raw = str(folder / "Weathering.png")
    image.file_format = "PNG"
    image.save()


bake()
