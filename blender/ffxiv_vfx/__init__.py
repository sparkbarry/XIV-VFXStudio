"""FFXIV effects from Blender: exports marked meshes as an effect description for the standalone VFX editor."""

bl_info = {
    "name": "FFXIV VFX",
    "author": "vfxedit",
    "version": (1, 4, 0),
    "blender": (4, 2, 0),
    "location": "3D View > Sidebar > FFXIV",
    "description": "Export meshes as FFXIV effects, and bring character animations in and out",
    "category": "Import-Export",
}

import json
import os
import re
import shutil
import subprocess

import bmesh
import bpy
from bpy.props import BoolProperty, EnumProperty, FloatProperty, FloatVectorProperty, IntProperty, PointerProperty, StringProperty
from mathutils import Matrix, Quaternion

from . import bridge

VERSION = ".".join(map(str, bl_info["version"]))
FPS = 30  # effects run at 30 frames per second
# Blender is Z up with -Y in front; the game is Y up with +Z in front.
TO_GAME = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, -1, 0, 0), (0, 0, 0, 1)))


class FFXIVObject(bpy.types.PropertyGroup):
    enabled: BoolProperty(name="作为特效导出 Export as effect", default=False)
    start: IntProperty(name="出现帧 Start", default=1, description="Scene frame it appears on")
    end: IntProperty(name="消失帧 End", default=30, description="Scene frame it is gone on")
    blend: EnumProperty(name="混合 Blend", default="Add", items=[
        ("Add", "叠加发光 Add", ""), ("Blend", "普通透明 Blend", ""), ("Screen", "滤色 Screen", ""),
        ("Multiply", "正片叠底 Multiply", ""), ("Subtract", "减去 Subtract", "")])
    texture: StringProperty(name="贴图 Texture", subtype="FILE_PATH", description="PNG or DDS file, or a game path such as vfx/common/texture/….atex")
    look: StringProperty(name="沿用材质 Material of", description="A game effect's particle, such as vfx/….avfx#3. Clear it to use the texture above")
    proxy: BoolProperty(name="占位 Stand-in", description="Stands for sparks, a ribbon or a sprite of the game effect: move, resize, time and colour it, its shape is not exported")
    facing: StringProperty(options={"HIDDEN"})
    emit_from: PointerProperty(name="从表面发射 Emit from", type=bpy.types.Object, poll=lambda self, o: o.type == "MESH", description="Copies appear at this mesh's vertices and leave along their normals")
    speed: FloatProperty(name="射出速度 Speed", default=0, description="Metres per second")
    count: IntProperty(name="每次数量 Count", default=1, min=1, soft_max=50)
    interval: IntProperty(name="间隔帧 Interval", default=0, min=0, description="Game frames between bursts; 0 = once")
    double_sided: BoolProperty(name="双面 Double sided", default=True)
    color: FloatVectorProperty(name="颜色 Color", subtype="COLOR", size=3, default=(1, 1, 1), min=0, soft_max=1)
    alpha: FloatProperty(name="不透明度 Alpha", default=1, min=0, soft_max=1)
    brightness: FloatProperty(name="亮度 Brightness", default=1, min=0, soft_max=10)
    scroll: FloatVectorProperty(name="贴图流动 Scroll", size=2, default=(0, 0), description="Texture widths per second")
    bind_to: EnumProperty(name="跟随 Bind to", default="caster", items=[("caster", "施法者 Caster", ""), ("target", "目标 Target", "")])
    bind_point: IntProperty(name="绑定点 Bind point", default=0, min=0, description="0 = at the feet; 1 face, 18 hips, 32 right hand, 33 left hand, 77 weapon")
    follow: BoolProperty(name="持续跟随 Keep following", default=True)


class FFXIVScene(bpy.types.PropertyGroup):
    name: StringProperty(name="名称 Name", default="my_effect")
    replaces: StringProperty(name="替换特效 Replaces", description="Game path of the effect to replace, such as vfx/common/eff/….avfx")
    folder: StringProperty(name="输出目录 Folder", subtype="DIR_PATH", default="//ffxiv")
    effect: StringProperty(name="官方特效 Effect", description="Game path of an .avfx to take apart", default="vfx/common/eff/cmkt_castx0t.avfx")
    program: StringProperty(name="vfx.exe", subtype="FILE_PATH", description="Command line of the standalone editor, to build the mod right away. Empty: the one of the editor that is running")
    animation: StringProperty(name="动作 Animation", description="Game path of a .pap", default="chara/human/c0101/animation/a0001/bt_common/resident/idle.pap")
    model: StringProperty(name="模型名称 Name", description="File name of the new model. A name of the game's, such as c0201e6016_top, tells the editor which gear it is for; empty takes the object's name")
    # The effect the editor sent last; animations and skeletons keep theirs on the armature.
    link: StringProperty(options={"HIDDEN"})
    link_name: StringProperty(options={"HIDDEN"})


def channels(obj, frames, scene):
    """What the object does on each frame, in the game's axes and counted from its start."""
    props = obj.ffxiv
    result = {key: [] for key in ("position", "quaternion", "scale", "color", "alpha", "brightness")}
    for frame in frames:
        scene.frame_set(int(frame), subframe=frame - int(frame))
        position, rotation, scale = (TO_GAME @ obj.matrix_world @ TO_GAME.inverted()).decompose()
        time = round((frame - frames[0]) / scene.render.fps * scene.render.fps_base * FPS)
        for key, value in (("position", position), ("quaternion", (rotation.x, rotation.y, rotation.z, rotation.w)), ("scale", scale),
                           ("color", props.color), ("alpha", props.alpha), ("brightness", props.brightness)):
            value = round(value, 5) if isinstance(value, float) else [round(v, 5) for v in value]
            result[key].append({"time": time, "value": value})
    for key, keys in result.items():  # constant channels need one key, steady stretches two
        kept = [k for i, k in enumerate(keys) if i in (0, len(keys) - 1) or not keys[i - 1]["value"] == k["value"] == keys[i + 1]["value"]]
        result[key] = kept[:1] if all(k["value"] == kept[0]["value"] for k in kept) else kept
    return result


def export_mesh(obj, path, context, around=None):
    """The mesh by itself at the origin (or where it is, measured from another object); its movement is exported as curves."""
    depsgraph = context.evaluated_depsgraph_get()
    mesh = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph), preserve_all_data_layers=True, depsgraph=depsgraph)
    if around:
        mesh.transform(Matrix.Translation(-around.matrix_world.translation) @ obj.matrix_world)
    if not mesh.uv_layers:
        mesh.uv_layers.new()
    triangles = bmesh.new()  # tangents can only be computed for triangles
    triangles.from_mesh(mesh)
    bmesh.ops.triangulate(triangles, faces=triangles.faces)
    triangles.to_mesh(mesh)
    triangles.free()
    copy = bpy.data.objects.new("FFXIV_EXPORT", mesh)
    context.scene.collection.objects.link(copy)
    selected, active = list(context.selected_objects), context.view_layer.objects.active
    try:
        for other in selected:
            other.select_set(False)
        copy.select_set(True)
        context.view_layer.objects.active = copy
        bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animations=False, export_tangents=True,
                                  export_normals=True, export_texcoords=True, export_materials="NONE", export_yup=True,
                                  **({"export_vertex_color": "ACTIVE"} if mesh.color_attributes else {}))
    finally:
        bpy.data.objects.remove(copy)
        bpy.data.meshes.remove(mesh)
        for other in selected:
            other.select_set(True)
        context.view_layer.objects.active = active


def export_effect(context):
    """Writes the description and its meshes; returns the path of the JSON file."""
    scene, settings = context.scene, context.scene.ffxiv
    objects = [o for o in scene.objects if o.type == "MESH" and o.ffxiv.enabled]
    if not objects:
        raise ValueError("没有勾选“作为特效导出”的网格 / no mesh is marked for export")
    if settings.folder.startswith("//") and not bpy.data.filepath:
        raise ValueError("请先保存 .blend 文件，或指定输出目录 / save the .blend file or choose a folder")
    folder = bpy.path.abspath(settings.folder)
    os.makedirs(folder, exist_ok=True)
    name = re.sub(r"[^a-z0-9_]+", "_", settings.name.lower()).strip("_") or "effect"
    before, first = scene.frame_current, min(o.ffxiv.start for o in objects)
    rate = FPS / (scene.render.fps / scene.render.fps_base)
    elements = []
    try:
        for index, obj in enumerate(objects):
            props = obj.ffxiv
            if props.end <= props.start:
                raise ValueError(f"{obj.name}: 消失帧要晚于出现帧 / the end must come after the start")
            # One sample per game frame, whatever the scene's frame rate.
            count = max(1, round((props.end - props.start) * rate))
            frames = [props.start + i / rate for i in range(count + 1)]
            scene.frame_set(props.start)
            model = f"{name}_{index}.glb"
            stand_in = props.proxy and props.look.strip()
            if not stand_in:
                export_mesh(obj, os.path.join(folder, model), context)
            element = {"name": obj.name, "model": model, "start": round((props.start - first) * rate), "end": round((props.start - first) * rate) + count,
                       "blend": props.blend, "doubleSided": props.double_sided, "scroll": [round(v, 5) for v in props.scroll],
                       "bind": {"to": props.bind_to, "point": props.bind_point, "follow": props.follow}}
            if props.look.strip():
                element["look"] = props.look.strip()
            if stand_in:
                element["proxy"] = True
            if props.facing:
                element["facing"] = props.facing
            if props.count > 1 or props.interval:
                element["count"] = props.count
                if props.interval:
                    element["interval"] = props.interval
            if props.emit_from:
                element["emitFrom"], element["speed"] = f"{name}_{index}_from.glb", round(props.speed / FPS, 6)
                export_mesh(props.emit_from, os.path.join(folder, element["emitFrom"]), context, obj)
            if props.texture:
                source = bpy.path.abspath(props.texture)
                if os.path.isfile(source):
                    element["texture"] = f"{name}_{index}{os.path.splitext(source)[1].lower()}"
                    if os.path.abspath(source) != os.path.abspath(os.path.join(folder, element["texture"])):
                        shutil.copyfile(source, os.path.join(folder, element["texture"]))
                else:
                    element["texture"] = props.texture.replace("\\", "/")
            element.update(channels(obj, frames, scene))
            elements.append(element)
    finally:
        scene.frame_set(before)
    spec = {"format": "ffxiv-vfx-spec", "version": 1, "name": name, "elements": elements}
    if settings.replaces.strip():
        spec["replaces"] = settings.replaces.strip()
    path = os.path.join(folder, name + ".json")
    with open(path + ".tmp", "w", encoding="utf-8") as file:
        json.dump(spec, file, ensure_ascii=False, indent=1)
    os.replace(path + ".tmp", path)  # whoever watches the file sees it whole
    return path


def run(context, *arguments):
    program = bpy.path.abspath(context.scene.ffxiv.program) or bridge.command_line()
    if not os.path.isfile(program):
        raise ValueError("请先指定 vfx.exe / choose vfx.exe first")
    done = subprocess.run([program, *arguments], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode:
        raise ValueError((done.stdout + done.stderr).strip()[-800:])
    return done.stdout


class Reporting:
    def execute(self, context):
        try:
            self.report({"INFO"}, self.work(context))
            return {"FINISHED"}
        except (ValueError, OSError, RuntimeError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}


class FFXIV_OT_export(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.export"
    bl_label = "导出特效描述 Export"
    bl_description = "Write the description and meshes. The editor updates its preview when it has the file open"

    def work(self, context):
        return f"已导出 {export_effect(context)}"


class FFXIV_OT_mod(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.mod"
    bl_label = "导出并生成模组 Export mod"

    def work(self, context):
        path = export_effect(context)
        output = os.path.splitext(path)[0] + ".pmp"
        run(context, "spec", path, "--out", output, "--overwrite")
        return f"已生成 {output}"


def to_blender(element, start):
    """Frames, matrices and looks of an element, in Blender's axes."""
    def at(value, time, size):
        if isinstance(value, list) and value and isinstance(value[0], dict):
            before = [k for k in value if k["time"] <= time] or value[:1]
            after = [k for k in value if k["time"] >= time] or value[-1:]
            a, b = before[-1], after[0]
            u = 0 if a["time"] == b["time"] else (time - a["time"]) / (b["time"] - a["time"])
            first, second = ([v] if size == 1 else v for v in (a["value"], b["value"]))
            return [x + (y - x) * u for x, y in zip(first, second)]
        return [value] if size == 1 else value
    times = {0, element["end"] - element["start"]}
    for key in ("position", "quaternion", "scale", "color", "alpha", "brightness"):
        if isinstance(element.get(key), list) and isinstance(element[key][0], dict):
            times.update(k["time"] for k in element[key])
    for time in sorted(times):
        x, y, z, w = at(element.get("quaternion", [0, 0, 0, 1]), time, 4)
        matrix = Matrix.LocRotScale(at(element.get("position", [0, 0, 0]), time, 3), Quaternion((w, x, y, z)), at(element.get("scale", [1, 1, 1]), time, 3))
        yield start + time, TO_GAME.inverted() @ matrix @ TO_GAME, at(element.get("color", [1, 1, 1]), time, 3), at(element.get("alpha", 1), time, 1)[0], at(element.get("brightness", 1), time, 1)[0]


def glow(name, image):
    """A material to work by, everything as light; the export does not read it."""
    material = bpy.data.materials.new(name)
    material.use_nodes = True
    nodes, links = material.node_tree.nodes, material.node_tree.links
    nodes.clear()
    output, emission, clear, add = (nodes.new(n) for n in ("ShaderNodeOutputMaterial", "ShaderNodeEmission", "ShaderNodeBsdfTransparent", "ShaderNodeAddShader"))
    tint, opacity, corner = nodes.new("ShaderNodeAttribute"), nodes.new("ShaderNodeAttribute"), nodes.new("ShaderNodeVertexColor")
    for node, path in ((tint, "ffxiv.color"), (opacity, "ffxiv.alpha")):
        node.attribute_type, node.attribute_name = "OBJECT", path
    color, faded, strength = nodes.new("ShaderNodeVectorMath"), nodes.new("ShaderNodeMath"), nodes.new("ShaderNodeMath")
    color.operation = faded.operation = strength.operation = "MULTIPLY"
    links.new(tint.outputs["Color"], color.inputs[0])
    links.new(opacity.outputs["Fac"], faded.inputs[0])
    links.new(corner.outputs["Alpha"], faded.inputs[1])
    links.new(faded.outputs[0], strength.inputs[0])
    color.inputs[1].default_value, strength.inputs[1].default_value = (1, 1, 1), 0.5
    if image:
        picture = nodes.new("ShaderNodeTexImage")
        picture.image = image
        links.new(picture.outputs["Color"], color.inputs[1])
        links.new(picture.outputs["Alpha"], strength.inputs[1])
    links.new(color.outputs[0], emission.inputs["Color"])
    links.new(strength.outputs[0], emission.inputs["Strength"])
    links.new(clear.outputs[0], add.inputs[0])
    links.new(emission.outputs[0], add.inputs[1])
    links.new(add.outputs[0], output.inputs["Surface"])
    if hasattr(material, "surface_render_method"):
        material.surface_render_method = "BLENDED"
    return material


def import_effect(context, path):
    """Builds objects from a description; returns them."""
    with open(path, encoding="utf-8") as file:
        spec = json.load(file)
    folder, scene = os.path.dirname(path), context.scene
    scene.render.fps, scene.render.fps_base = FPS, 1
    collection = bpy.data.collections.new(spec.get("name", "effect"))
    scene.collection.children.link(collection)
    meshes, materials, made = {}, {}, []
    for element in spec["elements"]:
        model = element["model"]
        if model not in meshes:
            before = set(bpy.data.objects)
            bpy.ops.import_scene.gltf(filepath=os.path.join(folder, model))
            fresh = [o for o in bpy.data.objects if o not in before]
            meshes[model] = next(o.data for o in fresh if o.type == "MESH")
            for other in fresh:
                bpy.data.objects.remove(other)
        obj = bpy.data.objects.new(element.get("name", model), meshes[model])
        collection.objects.link(obj)
        made.append(obj)
        props, start = obj.ffxiv, element["start"] + 1
        props.enabled, props.start, props.end = True, start, element["end"] + 1
        for key, name in (("texture", "texture"), ("look", "look"), ("doubleSided", "double_sided"), ("proxy", "proxy"), ("facing", "facing")):
            if key in element:
                setattr(props, name, element[key])
        try:
            props.blend = element.get("blend", "Add")
        except TypeError:  # one of the game's rarer modes
            props.blend = "Blend"
        picture = element.get("image") or element.get("texture", "")
        if picture not in materials:
            file = os.path.join(folder, picture)
            materials[picture] = glow(picture or "plain", bpy.data.images.load(file) if os.path.isfile(file) else None)
        if not obj.data.materials:
            obj.data.materials.append(None)
        obj.material_slots[0].link = "OBJECT"
        obj.material_slots[0].material = materials[picture]
        obj.rotation_mode = "QUATERNION"
        last = None
        for frame, matrix, color, alpha, brightness in to_blender(element, start):
            place, turn, size = matrix.decompose()
            if last:
                turn.make_compatible(last)
            last = turn
            obj.location, obj.rotation_quaternion, obj.scale = place, turn, size
            props.color, props.alpha, props.brightness = color, alpha, brightness
            for channel in ("location", "rotation_quaternion", "scale", "ffxiv.color", "ffxiv.alpha", "ffxiv.brightness"):
                obj.keyframe_insert(channel, frame=frame)
        for frame, hidden in ((0, True), (start, False), (props.end, True)):
            obj.hide_viewport = obj.hide_render = hidden
            obj.keyframe_insert("hide_viewport", frame=frame)
            obj.keyframe_insert("hide_render", frame=frame)
    scene.frame_end = max(o.ffxiv.end for o in made)
    if spec.get("replaces"):
        scene.ffxiv.replaces = spec["replaces"]
    scene.frame_set(1)
    return made


class FFXIV_OT_effect_in(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.effect_in"
    bl_label = "读入官方特效 Import effect"
    bl_description = "Bring a game effect's meshes in with their movement and colours, to change them and export again"

    def work(self, context):
        effect = context.scene.ffxiv.effect.strip()
        name = re.sub(r"[^a-z0-9_]+", "_", os.path.splitext(os.path.basename(effect))[0].lower())
        path = os.path.join(bpy.app.tempdir, name, name + ".json")
        run(context, "spec", effect, "--out", path, "--overwrite")
        made = import_effect(context, path)
        context.scene.ffxiv.name = name
        return f"{effect}: {len(made)}"


class FFXIV_OT_animation_in(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.animation_in"
    bl_label = "读入动作 Import animation"
    bl_description = "Bring a game animation in with the character, to edit it or to time an effect"

    def work(self, context):
        path = os.path.join(bpy.app.tempdir, "animation.glb")
        run(context, "animation", context.scene.ffxiv.animation, "--out", path, "--overwrite")
        context.scene.render.fps, context.scene.render.fps_base = FPS, 1
        bpy.ops.import_scene.gltf(filepath=path)
        return context.scene.ffxiv.animation


class FFXIV_OT_animation_out(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.animation_out"
    bl_label = "写回动作 Export animation"
    bl_description = "Write the selected armature's animation as a .pap, in place of the one named above"

    def work(self, context):
        armature = context.object if context.object and context.object.type == "ARMATURE" else context.object and context.object.find_armature()
        if not armature:
            raise ValueError("请选中角色骨架 / select the character's armature")
        folder = bpy.path.abspath(context.scene.ffxiv.folder)
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(bpy.app.tempdir, "edited.glb")
        bpy.ops.object.select_all(action="DESELECT")
        armature.select_set(True)
        for child in armature.children:
            child.select_set(True)
        bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_animation_mode="ACTIVE_ACTIONS")
        output = os.path.join(folder, os.path.basename(context.scene.ffxiv.animation))
        run(context, "animation", context.scene.ffxiv.animation, "--from", path, "--out", output, "--overwrite")
        return f"已写出 {output}"


# ===== The link with the editor =====

def _clear(collection):
    """What an earlier send brought in, before the new version comes."""
    data = [obj.data for obj in collection.all_objects if obj.data is not None]
    for obj in list(collection.all_objects):
        bpy.data.objects.remove(obj)
    for block in data:
        if block.users == 0:
            for store in (bpy.data.meshes, bpy.data.armatures, bpy.data.cameras, bpy.data.lights):
                if block.name in store and store[block.name] == block:
                    store.remove(block)
                    break
    for child in list(collection.children_recursive):
        bpy.data.collections.remove(child)
    bpy.data.collections.remove(collection)


def _sent_before(name):
    return next((c for c in bpy.data.collections if c.get("ffxiv_from_editor") == name), None)


def from_editor(request):
    """What the editor sent (on Blender's main thread); the message to show there."""
    context, kind, path = bpy.context, request.get("kind", "effect"), request["path"]
    name = request.get("name") or os.path.splitext(os.path.basename(path))[0]
    old = _sent_before(f"{kind}:{name}")
    if old:
        _clear(old)
    scene = context.scene
    if kind == "effect":
        made = import_effect(context, path)
        collection = made[0].users_collection[0] if made else None
        settings = scene.ffxiv
        # Exports go next to what came, under their own name, so the editor's next send does not overwrite them.
        stem = os.path.splitext(os.path.basename(path))[0]
        settings.name, settings.folder = stem + "_blender", os.path.dirname(path)
        settings.link, settings.link_name = request.get("id", ""), name
        message = f"{name}: {len(made)} 个物体"
    else:
        scene.render.fps, scene.render.fps_base = FPS, 1
        before = set(bpy.data.objects)
        bpy.ops.import_scene.gltf(filepath=path)
        made = [o for o in bpy.data.objects if o not in before]
        collection = bpy.data.collections.new(f"FFXIV {name}")
        scene.collection.children.link(collection)
        for obj in made:
            for other in list(obj.users_collection):
                other.objects.unlink(obj)
            collection.objects.link(obj)
        armature = next((o for o in made if o.type == "ARMATURE"), None)
        if kind == "model":
            # Each vertex carries its number in the model (_FFXIV_INDEX): move, sculpt and unwrap freely, but new
            # vertices cannot go back into the game's model.
            collection["ffxiv_link"], collection["ffxiv_folder"] = request.get("id", ""), os.path.dirname(path)
            collection["ffxiv_from_editor"] = f"{kind}:{name}"
            meshes = [o for o in made if o.type == "MESH" and "_FFXIV_INDEX" in o.data.attributes]
            for obj in context.view_layer.objects:
                obj.select_set(False)
            for obj in meshes:
                obj.select_set(True)
            if meshes:
                context.view_layer.objects.active = meshes[0]
            return f"{name}: {len(meshes)} 个网格，{sum(len(o.data.vertices) for o in meshes)} 个顶点" + ("，带骨架" if armature else "")
        if armature is None:
            raise ValueError("文件里没有骨架 / no armature in the file")
        armature["ffxiv_link"], armature["ffxiv_kind"], armature["ffxiv_name"] = request.get("id", ""), kind, name
        armature["ffxiv_folder"] = os.path.dirname(path)  # exports go there: Blender's own temp folder goes when it closes
        action = armature.animation_data.action if armature.animation_data else None
        if action:
            first, last = action.frame_range
            scene.frame_start, scene.frame_end = int(first), max(int(last), int(first) + 1)
        for obj in context.view_layer.objects:
            obj.select_set(False)
        armature.select_set(True)
        context.view_layer.objects.active = armature
        message = f"{name}: {len(armature.data.bones)} 根骨骼" + (f"，{int(action.frame_range[1] - action.frame_range[0]) + 1} 帧" if action else "")
    if collection is not None:
        collection["ffxiv_from_editor"] = f"{kind}:{name}"
    return message


def linked_model(context):
    """The model from the editor the selected object belongs to, or the only one there is."""
    def is_model(c):
        return str(c.get("ffxiv_from_editor", "")).startswith("model:") and c.get("ffxiv_link")
    obj = context.object
    if obj:
        for c in obj.users_collection:
            if is_model(c):
                return c
    found = [c for c in bpy.data.collections if is_model(c)]
    return found[0] if len(found) == 1 and not (obj and obj.type == "ARMATURE" and obj.get("ffxiv_link")) else None


def export_model(context, collection, path):
    """A model's meshes (and the skeleton they follow) as glTF, with each vertex's number in the model."""
    selected, active = list(context.selected_objects), context.view_layer.objects.active
    try:
        for obj in selected:
            obj.select_set(False)
        for obj in collection.all_objects:
            if obj.type in ("MESH", "ARMATURE"):
                obj.select_set(True)
        bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_attributes=True, export_animations=False)
    finally:
        for obj in context.selected_objects:
            obj.select_set(False)
        for obj in selected:
            obj.select_set(True)
        context.view_layer.objects.active = active


def linked_armature(context):
    """The armature an animation or skeleton from the editor came in on: the selected one, or the one its mesh follows."""
    obj = context.object
    if obj and obj.type != "ARMATURE":
        obj = obj.find_armature() or obj.parent
    if obj and obj.type == "ARMATURE" and obj.get("ffxiv_link"):
        return obj
    found = [o for o in context.scene.objects if o.type == "ARMATURE" and o.get("ffxiv_link")]
    return found[0] if len(found) == 1 else None


def export_armature(context, armature, path, animation):
    """The armature and what follows it as glTF; constraints, IK and drivers are baked into keys on every frame."""
    selected, active = list(context.selected_objects), context.view_layer.objects.active
    try:
        for obj in selected:
            obj.select_set(False)
        armature.select_set(True)
        for child in armature.children_recursive:
            child.select_set(True)
        context.view_layer.objects.active = armature
        options = {"export_animation_mode": "ACTIVE_ACTIONS", "export_force_sampling": True, "export_bake_animation": True,
                   "export_anim_single_armature": True} if animation else {"export_animations": False}
        bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, **options)
    finally:
        for obj in context.selected_objects:
            obj.select_set(False)
        for obj in selected:
            obj.select_set(True)
        context.view_layer.objects.active = active


class FFXIV_OT_send_back(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.send_back"
    bl_label = "发送回编辑器 Send to editor"
    bl_description = "Export what the editor sent (the selected armature's animation or skeleton, or the effect) and update it there"

    def work(self, context):
        model = linked_model(context)
        if model is not None:
            folder = model.get("ffxiv_folder") or bpy.app.tempdir
            path = os.path.join(folder if os.path.isdir(folder) else bpy.app.tempdir, "from_blender.glb")
            export_model(context, model, path)
            return bridge.send_to_editor("model", path, model["ffxiv_link"])
        armature = linked_armature(context)
        if armature is not None:
            kind = armature["ffxiv_kind"]
            folder = armature.get("ffxiv_folder") or bpy.app.tempdir
            path = os.path.join(folder if os.path.isdir(folder) else bpy.app.tempdir, "from_blender.glb")
            export_armature(context, armature, path, kind == "animation")
            return bridge.send_to_editor(kind, path, armature["ffxiv_link"])
        settings = context.scene.ffxiv
        if settings.link:
            return bridge.send_to_editor("effect", export_effect(context), settings.link)
        # Not sent by the editor: the editor opens it as a new effect.
        return bridge.send_to_editor("effect", export_effect(context), "")


def model_objects(context):
    """What goes into a new model: the selected meshes, or those on the selected armature, and the armatures they follow."""
    meshes = [o for o in context.selected_objects if o.type == "MESH"]
    if not meshes:
        chosen = [o for o in context.selected_objects if o.type == "ARMATURE"]
        meshes = [o for o in context.scene.objects if o.type == "MESH" and o.find_armature() in chosen]
    armatures = []
    for mesh in meshes:
        armature = mesh.find_armature() or (mesh.parent if mesh.parent and mesh.parent.type == "ARMATURE" else None)
        if armature and armature not in armatures:
            armatures.append(armature)
    return meshes, armatures


def model_path(context, meshes):
    """Beside the .blend file (or in the folder chosen), always the same for the same model, so that sending again updates it."""
    settings = context.scene.ffxiv
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]+', "_", settings.model.strip() or meshes[0].name).strip(" .") or "model"
    saved = bpy.data.filepath or not settings.folder.startswith("//")
    folder = bpy.path.abspath(settings.folder) if settings.folder and saved else os.path.join(bridge.folder(), "models")
    return os.path.join(folder, name + ".glb")


def export_new_model(context, path, meshes, armatures):
    """New meshes with their weights and materials as glTF, modifiers applied and the skeleton at rest."""
    active, selected = context.view_layer.objects.active, list(context.selected_objects)
    mode = active.mode if active else "OBJECT"
    if mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    hidden = [(o, o.hide_get(), o.hide_viewport, o.hide_select) for o in meshes + armatures]
    folder, name = os.path.split(path)
    os.makedirs(folder, exist_ok=True)
    draft = os.path.join(folder, "~" + name)
    options = {"export_format": "GLB", "use_selection": True, "export_apply": True, "export_animations": False, "export_morph": False,
               "export_tangents": True, "export_yup": True, "export_skins": True, "export_def_bones": False, "export_all_influences": True,
               "export_rest_position_armature": True, "export_extras": True, "export_image_format": "AUTO"}
    known = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()  # their names change over the versions
    try:
        for obj in selected:
            obj.select_set(False)
        for obj in meshes + armatures:
            obj.hide_viewport = obj.hide_select = False
            obj.hide_set(False)
            obj.select_set(True)
            if not obj.select_get():
                raise ValueError(f"{obj.name} 所在的集合被排除或隐藏了，请先显示它 / its collection is hidden: show it first")
        context.view_layer.objects.active = meshes[0]
        bpy.ops.export_scene.gltf(filepath=draft, **{k: v for k, v in options.items() if k in known})
        os.replace(draft, path)  # the editor watches the file and must see it whole
    finally:
        if os.path.exists(draft):
            os.remove(draft)
        for obj in context.selected_objects:
            obj.select_set(False)
        for obj in selected:
            obj.select_set(True)
        for obj, away, viewport, select in hidden:
            obj.hide_set(away)
            obj.hide_viewport, obj.hide_select = viewport, select
        context.view_layer.objects.active = active
        if mode != "OBJECT":
            bpy.ops.object.mode_set(mode=mode)


class FFXIV_OT_send_model(Reporting, bpy.types.Operator):
    bl_idname = "ffxiv.send_model"
    bl_label = "发送新模型 Send new model"
    bl_description = "Send the selected meshes, with their skeleton, weights and materials, to the editor as a new model for a piece of gear. Sending again updates it there"

    def work(self, context):
        meshes, armatures = model_objects(context)
        if not meshes:
            raise ValueError("请先选中要发送的网格 / select the meshes to send")
        path = model_path(context, meshes)
        export_new_model(context, path, meshes, armatures)
        said = bridge.send_to_editor("new-model", path, "")
        return f"{said}: {os.path.basename(path)}" + ("" if armatures else "（没有骨架 / no armature）")


class FFXIV_PT_panel(bpy.types.Panel):
    bl_label = "FFXIV"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "FFXIV"

    def draw(self, context):
        layout, settings, obj = self.layout, context.scene.ffxiv, context.object
        box = layout.box()
        box.label(text="编辑器：已连接 / editor connected" if bridge.editor_connected() else "编辑器：未连接（Ctrl+B 从编辑器发送）/ editor not connected",
                  icon="LINKED" if bridge.editor_connected() else "UNLINKED")
        armature, model = linked_armature(context), linked_model(context)
        if model is not None:
            box.label(text=f"模型: {model['ffxiv_from_editor'][6:]}", icon="MESH_DATA")
        elif armature is not None:
            box.label(text=f"{'动作' if armature['ffxiv_kind'] == 'animation' else '骨骼'}: {armature.get('ffxiv_name', '')}", icon="ARMATURE_DATA")
        elif settings.link:
            box.label(text=f"特效: {settings.link_name}", icon="SHADERFX")
        box.operator("ffxiv.send_back", icon="EXPORT")
        box = layout.box()
        box.label(text="新做的装备模型 / new gear model", icon="MESH_CUBE")
        box.prop(settings, "model")
        box.operator("ffxiv.send_model", icon="EXPORT")
        if obj and obj.type == "MESH":
            box, props = layout.box(), obj.ffxiv
            box.prop(props, "enabled", text=f"{obj.name}: 作为特效导出")
            if props.enabled:
                row = box.row(align=True)
                row.prop(props, "start")
                row.prop(props, "end")
                for name in ("blend", "texture", "look", "proxy", "scroll", "color", "alpha", "brightness", "double_sided", "bind_to", "bind_point", "follow", "count", "interval", "emit_from", "speed"):
                    box.prop(props, name)
        for name in ("name", "replaces", "folder", "program"):
            layout.prop(settings, name)
        layout.operator("ffxiv.export")
        layout.operator("ffxiv.mod")
        layout.separator()
        layout.prop(settings, "effect")
        layout.operator("ffxiv.effect_in")
        layout.separator()
        layout.prop(settings, "animation")
        row = layout.row(align=True)
        row.operator("ffxiv.animation_in")
        row.operator("ffxiv.animation_out")


CLASSES = (FFXIVObject, FFXIVScene, FFXIV_OT_export, FFXIV_OT_send_back, FFXIV_OT_send_model, FFXIV_OT_mod, FFXIV_OT_effect_in, FFXIV_OT_animation_in, FFXIV_OT_animation_out, FFXIV_PT_panel)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Object.ffxiv = PointerProperty(type=FFXIVObject)
    bpy.types.Scene.ffxiv = PointerProperty(type=FFXIVScene)
    try:
        bridge.start(from_editor, VERSION)
    except OSError as error:
        print("FFXIV VFX: the link with the editor did not start:", error)


def unregister():
    bridge.stop()
    del bpy.types.Object.ffxiv, bpy.types.Scene.ffxiv
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
