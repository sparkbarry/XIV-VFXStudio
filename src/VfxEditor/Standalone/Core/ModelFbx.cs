using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace VfxEditor.Standalone.Core {
    /// <summary>FBX models, through the user's own Blender: it opens the file in the background, with none of the user's settings or add-ons, and writes it as .glb.</summary>
    public static class ModelFbx {
        // Options that this Blender does not have are left out: their names have changed over the versions
        private const string Script = """
import bpy, sys
source, target = sys.argv[sys.argv.index("--") + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=source, use_anim=False, ignore_leaf_bones=True)
if not any(o.type == 'MESH' for o in bpy.context.scene.objects):
    print("VFXSTUDIO: no mesh"); sys.exit(3)
wanted = dict(filepath=target, export_format='GLB', export_animations=False, export_yup=True, export_skins=True, export_tangents=True,
    export_extras=True, export_morph=False, export_all_influences=True, export_rest_position_armature=True, export_def_bones=False, export_image_format='NONE')
known = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
bpy.ops.export_scene.gltf(**{k: v for k, v in wanted.items() if k in known})
print("VFXSTUDIO: done")
""";

        public static bool Is( string path ) => Path.GetExtension( path ).Equals( ".fbx", StringComparison.OrdinalIgnoreCase );

        /// <summary>Writes the FBX as <paramref name="glb"/>. <paramref name="blender"/>: see <see cref="Preview.FbxImport.FindBlender"/>.</summary>
        public static void ToGlb( string fbx, string glb, string blender ) {
            if( !File.Exists( fbx ) ) throw new FileNotFoundException( $"没有这个文件¦No such file: {fbx}", fbx );
            if( blender == null || !File.Exists( blender ) ) throw new FileNotFoundException( "用 FBX 需要 Blender，没有找到 blender.exe。也可以自己在 Blender 里导出 glTF¦FBX needs Blender, and blender.exe was not found. You can also export glTF from Blender yourself" );
            var folder = StudioPaths.FbxTempDir;
            Directory.CreateDirectory( folder );
            var script = Path.Combine( folder, $"fbx_to_glb_{Guid.NewGuid():N}.py" );
            File.WriteAllText( script, Script );
            try {
                var start = new ProcessStartInfo( blender ) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach( var a in new[] { "-b", "--factory-startup", "--python-exit-code", "5", "--python", script, "--", Path.GetFullPath( fbx ), Path.GetFullPath( glb ) } ) start.ArgumentList.Add( a );
                using var run = Process.Start( start ) ?? throw new InvalidOperationException( "Blender 没有启动¦Blender did not start" );
                var output = run.StandardOutput.ReadToEndAsync();
                var errors = run.StandardError.ReadToEndAsync();
                if( !run.WaitForExit( 180_000 ) ) {
                    try { run.Kill( true ); } catch( Exception ) { }
                    throw new TimeoutException( "Blender 转换 FBX 超过 3 分钟¦Blender took over 3 minutes" );
                }
                var said = output.Result + errors.Result;
                if( run.ExitCode == 3 ) throw new ArgumentException( "这个 FBX 里没有模型¦The FBX has no model" );
                if( run.ExitCode != 0 || !said.Contains( "VFXSTUDIO: done" ) || !File.Exists( glb ) )
                    throw new InvalidOperationException( $"Blender 没有转换成功¦Blender could not convert it: {said.Split( '\n' ).LastOrDefault( l => l.Contains( "Error" ) )?.Trim() ?? $"exit {run.ExitCode}"}" );
            }
            finally { try { File.Delete( script ); } catch( Exception ) { } }
        }
    }
}
