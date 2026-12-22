"""Headless check of sending a new model, against a stand-in for the editor:
blender -b --factory-startup -P blender/test_new_model.py -- <output folder>
Leaves c0201e6016_top.glb there, for `vfx model build` to turn into a .mdl."""
import json
import os
import struct
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer

import bpy

out = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
link = os.environ["FFXIV_VFX_BRIDGE"] = tempfile.mkdtemp(prefix="vfx-link-")
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ffxiv_vfx
from ffxiv_vfx import bridge

got = []


class Editor(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        got.append((self.path, self.headers.get(bridge.TOKEN_HEADER), json.loads(self.rfile.read(int(self.headers["Content-Length"])))))
        body = b'{"ok": true}'
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


def glb(path):
    """The JSON part of a .glb."""
    with open(path, "rb") as file:
        magic, _, _, length, _ = struct.unpack("<4sIIII", file.read(20))
        assert magic == b"glTF"
        return json.loads(file.read(length))


ffxiv_vfx.register()
with open(os.path.join(link, "blender.json"), encoding="utf-8") as file:
    assert json.load(file)["pid"] == os.getpid()

bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete()
context, scene = bpy.context, bpy.context.scene
data = bpy.data.armatures.new("skeleton")
armature = bpy.data.objects.new("skeleton", data)
scene.collection.objects.link(armature)
context.view_layer.objects.active = armature
bpy.ops.object.mode_set(mode="EDIT")
for name, low, high, parent in (("j_kosi", 1.0, 1.1, None), ("j_sebo_a", 1.1, 1.25, "j_kosi"), ("j_sebo_b", 1.25, 1.4, "j_sebo_a")):
    bone = data.edit_bones.new(name)
    bone.head, bone.tail = (0, 0, low), (0, 0, high)
    bone.parent = data.edit_bones[parent] if parent else None
bpy.ops.object.mode_set(mode="OBJECT")

# Half a shirt, mirrored, with a picture; its skeleton is hidden and left in a pose, as they often are.
bpy.ops.mesh.primitive_cube_add(size=0.3, location=(0.15, 0, 1.2))
shirt = context.object
shirt.name = "shirt"
bpy.ops.object.transform_apply(location=True)
mirror = shirt.modifiers.new("Mirror", "MIRROR")
follow = shirt.modifiers.new("Armature", "ARMATURE")
follow.object, shirt.parent = armature, armature
lower, upper = shirt.vertex_groups.new(name="j_kosi"), shirt.vertex_groups.new(name="j_sebo_b")
for vertex in shirt.data.vertices:
    (upper if vertex.co.z > 1.2 else lower).add([vertex.index], 1, "REPLACE")
material = bpy.data.materials.new("cloth")
material.use_nodes = True
image = bpy.data.images.new("cloth_d", 16, 16)
image.pixels = [0.8, 0.1, 0.1, 1] * 256
image.pack()
node = material.node_tree.nodes.new("ShaderNodeTexImage")
node.image = image
surface = next(n for n in material.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
material.node_tree.links.new(node.outputs["Color"], surface.inputs["Base Color"])
shirt.data.materials.append(material)
armature.pose.bones["j_sebo_b"].rotation_mode = "XYZ"
armature.pose.bones["j_sebo_b"].rotation_euler.x = 1
armature.hide_set(True)
bpy.ops.mesh.primitive_cone_add(location=(5, 0, 0))
other = context.object

scene.ffxiv.folder = out
bpy.ops.object.select_all(action="DESELECT")
try:
    bpy.ops.ffxiv.send_model()
    raise AssertionError("nothing was selected")
except RuntimeError as error:
    assert "选中" in str(error)

shirt.select_set(True)
context.view_layer.objects.active = shirt
bpy.ops.object.mode_set(mode="EDIT")
scene.ffxiv.model = "c0201e6016_top"
path = os.path.join(out, "c0201e6016_top.glb")
assert bpy.ops.ffxiv.send_model() == {"FINISHED"}  # the editor is not there: written all the same
assert os.path.isfile(path) and not got
assert shirt.mode == "EDIT" and armature.hide_get() and shirt.select_get() and not armature.select_get(), "all as it was before"
bpy.ops.object.mode_set(mode="OBJECT")

server = HTTPServer(("127.0.0.1", 0), Editor)
threading.Thread(target=server.serve_forever, daemon=True).start()
with open(os.path.join(link, "editor.json"), "w", encoding="utf-8") as file:
    json.dump({"port": server.server_address[1], "token": "secret", "vfx": "C:/vfx.exe"}, file)
assert bridge.command_line() == "C:/vfx.exe"
assert bpy.ops.ffxiv.send_model() == {"FINISHED"}
assert [(p, t, b["kind"]) for p, t, b in got] == [("/back", "secret", "new-model")], got
assert os.path.samefile(got[0][2]["path"], path)

model = glb(path)
meshes = [n for n in model["nodes"] if "mesh" in n]
assert [n["name"] for n in meshes] == ["shirt"], "only what was selected"
primitive = model["meshes"][0]["primitives"][0]
assert {"POSITION", "NORMAL", "TANGENT", "TEXCOORD_0", "JOINTS_0", "WEIGHTS_0"} <= set(primitive["attributes"]), primitive
box = model["accessors"][primitive["attributes"]["POSITION"]]
assert abs(box["min"][0] + 0.3) < 1e-4 and abs(box["max"][0] - 0.3) < 1e-4, "the mirrored half is in it"
assert abs(box["max"][1] - 1.35) < 1e-4, "at rest, not posed"
assert {"j_kosi", "j_sebo_a", "j_sebo_b"} <= {model["nodes"][j]["name"] for j in model["skins"][0]["joints"]}
assert model["materials"][0]["name"] == "cloth" and "baseColorTexture" in model["materials"][0]["pbrMetallicRoughness"] and len(model["images"]) == 1
assert not model.get("animations") and "extensionsRequired" not in model

scene.ffxiv.model = 'a/b:"c"'  # what a file name cannot hold
assert bpy.ops.ffxiv.send_model() == {"FINISHED"} and os.path.isfile(os.path.join(out, "a_b_c_.glb"))
os.remove(os.path.join(out, "a_b_c_.glb"))
assert not [f for f in os.listdir(out) if f.startswith("~")]
ffxiv_vfx.unregister()
server.shutdown()
server.server_close()
assert not os.path.exists(os.path.join(link, "blender.json"))
# Without a folder of its own, a Blender with no window leaves the link to the one in use
del os.environ["FFXIV_VFX_BRIDGE"]
ffxiv_vfx.register()
assert bridge._state["server"] is None
ffxiv_vfx.unregister()
print("NEW MODEL OK", bpy.app.version_string)
