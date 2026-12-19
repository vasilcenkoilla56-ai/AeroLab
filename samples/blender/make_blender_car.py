import bpy, sys, os, math

out = sys.argv[sys.argv.index("--") + 1]
os.makedirs(out, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene

def cube(name, size, loc):
    bpy.ops.mesh.primitive_cube_add(size=2, location=loc)
    ob = bpy.context.active_object
    ob.name = name
    ob.scale = (size[0] / 2, size[1] / 2, size[2] / 2)  # масштаб об'єкта навмисно не застосовано
    return ob

# кузов: ширина X 1.8, довжина Y 4.2 (перед — у −Y, як у Blender), висота Z 1.0 над кліренсом 0.3
body = cube("Body", (1.8, 4.2, 1.0), (0, 0, 0.8))
bev = body.modifiers.new("Bevel", "BEVEL")
bev.width = 0.12
bev.segments = 3
# кабіна перетинає кузов на 0.1 м і зсунута назад
cabin = cube("Cabin", (1.5, 2.0, 0.6), (0, 0.3, 1.5))
# одне колесо + Mirror по X і Y = 4 колеса; колеса врізаються в кузов знизу
bpy.ops.mesh.primitive_cylinder_add(vertices=24, radius=0.33, depth=0.25, location=(0, 0, 0))
wheel = bpy.context.active_object
wheel.name = "Wheels"
me = wheel.data
for v in me.vertices:
    x, y, z = v.co
    # вісь циліндра Z → X, потім зсув до переднього лівого колеса
    v.co = (z + 0.85, y - 1.35, -x + 0.33)
mir = wheel.modifiers.new("Mirror", "MIRROR")
mir.use_axis[0] = True
mir.use_axis[1] = True

for ob in bpy.data.objects:
    ob.select_set(ob.name in {"Body", "Cabin", "Wheels"})

base = os.path.join(out, "blender_car")
bpy.ops.wm.obj_export(filepath=base + ".obj", export_selected_objects=True, apply_modifiers=True,
                      export_materials=False, export_normals=False, export_uv=False)
bpy.ops.wm.stl_export(filepath=base + ".stl", export_selected_objects=True, apply_modifiers=True, ascii_format=False)
bpy.ops.wm.stl_export(filepath=base + "_ascii.stl", export_selected_objects=True, apply_modifiers=True, ascii_format=True)
bpy.ops.wm.ply_export(filepath=base + ".ply", export_selected_objects=True, apply_modifiers=True, ascii_format=False,
                      export_normals=False, export_uv=False, export_colors='NONE')
bpy.ops.wm.ply_export(filepath=base + "_ascii.ply", export_selected_objects=True, apply_modifiers=True, ascii_format=True,
                      export_normals=False, export_uv=False, export_colors='NONE')
bpy.ops.export_scene.gltf(filepath=base + ".glb", export_format='GLB', use_selection=True, export_apply=True)
bpy.ops.export_scene.gltf(filepath=base + ".gltf", export_format='GLTF_SEPARATE', use_selection=True, export_apply=True)

# у .blend — ще прихований допоміжний об'єкт, камера й світло: імпорт має їх пропустити
ref = cube("Hidden_Reference", (10, 10, 10), (0, 0, 5))
ref.hide_set(True)
bpy.ops.object.camera_add(location=(8, -8, 4))
bpy.ops.object.light_add(type='SUN', location=(0, 0, 10))
bpy.ops.wm.save_as_mainfile(filepath=base + ".blend", compress=True)
print("DONE", bpy.app.version_string)
