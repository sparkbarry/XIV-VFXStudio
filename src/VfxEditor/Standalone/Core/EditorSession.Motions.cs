using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VfxEditor.Automation;
using VfxEditor.Select;

namespace VfxEditor.Standalone.Core {
    /// <summary>Character animations: listing, and the way to Blender and back.</summary>
    public sealed partial class EditorSession {
        private static readonly Regex HumanPath = new( @"chara/human/(c\d{4})/", RegexOptions.IgnoreCase );

        private static (PapEdit Pap, string Race) OpenAnimation( string path ) {
            if( !path.EndsWith( ".pap", StringComparison.OrdinalIgnoreCase ) ) throw new ArgumentException( "需要 .pap 动作文件 / a .pap file is needed" );
            var pap = new PapEdit( FormatRegistry.ReadBytes( path, out _ ), path );
            return (pap, HumanPath.Match( path.Replace( '\\', '/' ) ) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : pap.Code);
        }

        public JsonObject Animations( string path ) => Run( () => {
            var (pap, race) = OpenAnimation( path );
            return Wire.Success( new JsonObject {
                ["path"] = path, ["race"] = race,
                ["clips"] = new JsonArray( pap.Clips.Select( ( c, i ) => ( JsonNode )new JsonObject { ["name"] = c.Name, ["face"] = c.IsFace, ["frames"] = ( int )MathF.Round( pap.Animation( i ).Duration * 30 ) + 1, ["bones"] = pap.Animation( i ).Bones.Length, ["additive"] = pap.Animation( i ).Additive } ).ToArray() ),
            } );
        } );

        public JsonObject ExportSkeleton( string path, string output, bool overwrite ) => Run( () => {
            if( Path.GetExtension( output ).ToLowerInvariant() is not (".glb" or ".gltf") ) throw new ArgumentException( "output must be .glb or .gltf" );
            if( File.Exists( output ) && !overwrite ) throw new ArgumentException( $"{output} 已存在 / exists" );
            SlotFxMod.BeforeWrite( output );
            var skeleton = HavokSkeleton.FromSklb( FormatRegistry.ReadBytes( path, out _ ), path );
            SkeletonGltf.Export( output, skeleton );
            return Wire.Success( new JsonObject { ["written"] = Path.GetFullPath( output ), ["bones"] = skeleton.Count } );
        } );

        /// <summary>Moves a skeleton's bones to where a glTF file has them and adds the file's new ones.</summary>
        public JsonObject ImportSkeleton( string path, string file, string output, bool overwrite ) => Run( () => {
            var data = SkeletonGltf.Import( file, FormatRegistry.ReadBytes( path, out _ ), out var moved, out var added );
            var result = new JsonObject { ["moved"] = new JsonArray( moved.Select( m => ( JsonNode )m ).ToArray() ), ["added"] = new JsonArray( added.Select( m => ( JsonNode )m ).ToArray() ) };
            if( !string.IsNullOrEmpty( output ) ) {
                if( File.Exists( output ) && !overwrite ) throw new ArgumentException( $"{output} 已存在 / exists" );
                SlotFxMod.BeforeWrite( output );
                File.WriteAllBytes( output, data );
                result["written"] = Path.GetFullPath( output );
            }
            else if( File.Exists( path ) ) throw new ArgumentException( "本地文件需要指定 output / output is needed for a local file" );
            else {
                SkillReplace.Put( path, data );
                result["replaces"] = path;
            }
            return Wire.Success( result );
        } );

        private static int ClipOf( PapEdit pap, string clip ) => string.IsNullOrEmpty( clip ) ? Math.Max( 0, Enumerable.Range( 0, pap.Clips.Count ).OrderBy( i => pap.Clips[i].IsFace ).ThenBy( i => pap.Animation( i ).Additive ).First() ) : pap.IndexOf( clip );

        public JsonObject ExportAnimation( string path, string clip, string output, bool overwrite ) => Run( () => {
            if( Path.GetExtension( output ).ToLowerInvariant() is not (".glb" or ".gltf") ) throw new ArgumentException( "output must be .glb or .gltf" );
            if( File.Exists( output ) && !overwrite ) throw new ArgumentException( $"{output} 已存在 / exists" );
            SlotFxMod.BeforeWrite( output );
            var (pap, race) = OpenAnimation( path );
            var chosen = pap.Clips[ClipOf( pap, clip )];
            MotionGltf.Export( output, race, chosen );
            return Wire.Success( new JsonObject { ["written"] = Path.GetFullPath( output ), ["clip"] = chosen.Name, ["race"] = race } );
        } );

        /// <summary>Puts an animation made elsewhere in place of a clip, for every race that has its own file: glTF with the game's bone names, or BVH / VMD / FBX from another skeleton, retargeted.</summary>
        public JsonObject ImportAnimation( string path, string clip, string file, string animation, string output, bool otherRaces, bool overwrite ) => Run( () => {
            var (pap, race) = OpenAnimation( path );
            var index = ClipOf( pap, clip );
            JsonObject result;
            if( MotionRetarget.Handles( file ) ) {
                // Another skeleton's motion (BVH, VMD, FBX): retargeted onto the game's by joint names
                var (count, driven, kept) = MotionRetarget.Import( file, race, pap, index );
                result = new JsonObject { ["clip"] = pap.Clips[index].Name, ["frames"] = count, ["seconds"] = Math.Round( ( count - 1 ) / 30f, 2 ), ["retargeted"] = true,
                    ["bonesDriven"] = driven.Count, ["drivenBones"] = new JsonArray( driven.Select( b => ( JsonNode )b ).ToArray() ), ["bonesKeptFromClip"] = kept.Count };
            }
            else {
                var (frames, missing) = MotionGltf.Import( file, animation, race, pap, index );
                result = new JsonObject { ["clip"] = pap.Clips[index].Name, ["frames"] = frames, ["seconds"] = Math.Round( ( frames - 1 ) / 30f, 2 ), ["bonesNotInFile"] = new JsonArray( missing.Take( 20 ).Select( m => ( JsonNode )m ).ToArray() ) };
            }
            var data = pap.ToBytes();
            if( !string.IsNullOrEmpty( output ) ) {
                if( File.Exists( output ) && !overwrite ) throw new ArgumentException( $"{output} 已存在 / exists" );
                SlotFxMod.BeforeWrite( output );
                File.WriteAllBytes( output, data );
                result["written"] = Path.GetFullPath( output );
            }
            else if( File.Exists( path ) ) throw new ArgumentException( "本地文件需要指定 output / output is needed for a local file" );
            else {
                var changed = new JsonArray();
                if( !HumanPath.IsMatch( path ) ) {
                    SkillReplace.Put( path, data );
                    changed.Add( path );
                }
                else foreach( var r in SelectDataUtils.CharacterRaces.Select( r => r.Id ) ) {
                    var other = HumanPath.Replace( path, $"chara/human/{r}/" ).ToLowerInvariant();
                    if( r != race && ( !otherRaces || !HumanPath.IsMatch( path ) || !Dalamud.GameFileExists( other ) ) ) continue;
                    SkillReplace.Put( other, r == race ? data : SkillReplace.Retarget( data, other, race, r ) );
                    changed.Add( other );
                }
                result["replaces"] = changed;
                result["note"] = "预览会使用新动作，导出模组时会带上 / previews use it and vfx_export_mod includes it";
            }
            return Wire.Success( result );
        } );
    }
}
