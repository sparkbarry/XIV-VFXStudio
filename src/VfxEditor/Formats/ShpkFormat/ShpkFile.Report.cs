using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using VfxEditor.Formats.ShpkFormat.Shaders;
using VfxEditor.Formats.ShpkFormat.Utils;
using static VfxEditor.Utils.ShaderUtils;

namespace VfxEditor.Formats.ShpkFormat {
    public partial class ShpkFile {
        /// <summary>The names as the file listed them, so that writing keeps their order.</summary>
        private readonly List<string> StringOrder = [];

        private static List<string> ReadStrings( BinaryReader reader, uint offset ) {
            reader.BaseStream.Position = offset;
            var data = reader.ReadBytes( ( int )( reader.BaseStream.Length - offset ) );
            return [.. Encoding.UTF8.GetString( data ).Split( '\0' ).Where( s => s.Length > 0 ).Distinct()];
        }

        /// <summary>For each material key, the values its programs are for.</summary>
        public List<uint>[] MaterialKeyValues() {
            var from = SystemKeys.Count + SceneKeys.Count;
            var found = MaterialKeys.Select( _ => new HashSet<uint>() ).ToArray();
            foreach( var node in Nodes ) {
                var values = node.KeyValues;
                for( var i = 0; i < found.Length; i++ ) found[i].Add( values[from + i] );
            }
            return [.. found.Select( f => f.ToList() )];
        }

        /// <summary>
        /// The vertex data that whatever is drawn of a skinned model with these material keys reads, such as TEXCOORD0: what every
        /// node for the keys has in common. Empty when the package has no such node.
        /// </summary>
        public HashSet<string> VertexInputs( IReadOnlyDictionary<uint, uint> material ) {
            var from = SystemKeys.Count + SceneKeys.Count;
            var wanted = MaterialKeys.Select( k => material.TryGetValue( k.Id.Value, out var v ) ? v : k.DefaultValue.Value ).ToArray();
            var read = new Dictionary<uint, HashSet<string>>();
            HashSet<string> common = null;
            foreach( var node in Nodes ) {
                if( !node.KeyValues.Skip( from ).Take( wanted.Length ).SequenceEqual( wanted ) ) continue;
                var all = new HashSet<string>();
                foreach( var at in node.Passes.Select( p => p.VertexShaderIdx.Value ).Distinct() ) {
                    if( at >= VertexShaders.Count || VertexShaders[( int )at] is var shader && ( !shader.Uses( "g_JointMatrixArray" ) || shader.Uses( "g_InstancingMatrix" ) ) ) continue;
                    if( !read.TryGetValue( at, out var inputs ) ) read[at] = inputs = [.. Inputs( VertexShaders[( int )at].Program )];
                    all.UnionWith( inputs );
                }
                if( all.Count == 0 ) continue;
                if( common == null ) common = all;
                else common.IntersectWith( all );
            }
            return common ?? [];
        }

        /// <summary>What a compiled program reads, from its input signature.</summary>
        public static IEnumerable<string> Inputs( byte[] program ) {
            if( program.Length < 32 || BitConverter.ToUInt32( program, 0 ) != 0x43425844 ) yield break; // DXBC
            for( var i = 0; i < BitConverter.ToInt32( program, 28 ); i++ ) {
                var chunk = BitConverter.ToInt32( program, 32 + i * 4 );
                if( BitConverter.ToUInt32( program, chunk ) != 0x4E475349 ) continue; // ISGN
                var start = chunk + 8;
                for( var e = 0; e < BitConverter.ToInt32( program, start ); e++ ) {
                    var at = start + 8 + e * 24;
                    if( program[at + 21] == 0 || BitConverter.ToInt32( program, at + 8 ) != 0 ) continue; // not read, or made by the graphics card
                    var name = start + BitConverter.ToInt32( program, at );
                    yield return Encoding.ASCII.GetString( program, name, Array.IndexOf( program, ( byte )0, name ) - name ).ToUpperInvariant() + BitConverter.ToInt32( program, at + 4 );
                }
            }
        }

        private const uint Blended = 0xC885BBD3, Blended2 = 0xF21A038F;

        /// <summary>
        /// Makes this (a copy of the game's character.shpk) draw a picture of one's own: every node, key and parameter stays, so any
        /// character material can name it; the two passes that blend things into the finished picture get the program, the rest draw nothing.
        /// The game's vertex shaders stay unless one is given, which then takes the place of those for skinned models.
        /// </summary>
        public void DrawWith( byte[] picture, byte[] nothing, byte[] skinned = null ) {
            PixelShaders.Clear();
            PixelShaders.Add( new( ShaderStage.Pixel, Version, ShaderFileType.Shpk, picture ) );
            PixelShaders.Add( new( ShaderStage.Pixel, Version, ShaderFileType.Shpk, nothing ) );
            var game = VertexShaders.ToList();
            if( skinned != null ) {
                var like = Nodes.SelectMany( n => n.Passes ).Where( p => p.Id.Value == Blended ).Select( p => game[( int )p.VertexShaderIdx.Value] ).First( Plain );
                VertexShaders.Add( new( ShaderStage.Vertex, Version, ShaderFileType.Shpk, skinned, like ) );
            }
            foreach( var node in Nodes ) foreach( var pass in node.Passes ) {
                var ours = node.Passes.Count > 1 && pass.Id.Value is Blended or Blended2;
                pass.PixelShaderIdx.Value = ours ? 0u : 1u;
                if( ours && skinned != null && Plain( game[( int )pass.VertexShaderIdx.Value] ) ) pass.VertexShaderIdx.Value = ( uint )game.Count;
            }
            static bool Plain( ShpkShader s ) => s.Uses( "g_JointMatrixArray" ) && !s.Uses( "g_InstancingMatrix" );
        }

        /// <summary>
        /// The programs that blend a skinned model into the picture for a material with these keys: of the nodes for its material keys,
        /// the one whose other keys are most often at their defaults.
        /// </summary>
        public (ShpkShader Vertex, ShpkShader Pixel) Drawn( IReadOnlyDictionary<uint, uint> material = null ) {
            var wanted = SystemKeys.Concat( SceneKeys ).Select( k => k.DefaultValue.Value )
                .Concat( MaterialKeys.Select( k => material != null && material.TryGetValue( k.Id.Value, out var v ) ? v : k.DefaultValue.Value ) ).Concat( SubViewKeys.Select( k => k.DefaultValue.Value ) ).ToArray();
            int from = SystemKeys.Count + SceneKeys.Count, to = from + MaterialKeys.Count;
            (ShpkShader, ShpkShader)? best = null;
            var most = -1;
            foreach( var node in Nodes.Where( n => n.Passes.Count > 1 ) ) {
                var keys = node.KeyValues;
                var same = 0;
                var fits = true;
                for( var i = 0; i < keys.Length && fits; i++ ) {
                    if( keys[i] == wanted[i] ) same++;
                    else if( i >= from && i < to ) fits = false;
                }
                if( !fits || same <= most ) continue;
                if( node.Passes.Find( p => p.Id.Value == Blended ) is not { } pass || pass.VertexShaderIdx.Value >= VertexShaders.Count || pass.PixelShaderIdx.Value >= PixelShaders.Count ) continue;
                var vertex = VertexShaders[( int )pass.VertexShaderIdx.Value];
                if( !vertex.Uses( "g_JointMatrixArray" ) || vertex.Uses( "g_InstancingMatrix" ) ) continue;
                (best, most) = ((vertex, PixelShaders[( int )pass.PixelShaderIdx.Value]), same);
            }
            return best ?? throw new InvalidDataException( "着色器包里没有适合这个材质的绘制程序 / no program in the package for this material" );
        }

        /// <summary>
        /// What is in the package, for finding out how a shader effect is made: its programs, which passes of the picture they draw
        /// in, and, beside another package (the game's own), which programs are different.
        /// </summary>
        public IEnumerable<string> Report( ShpkFile other = null ) {
            yield return $"version 0x{Version:X} {DxVersion}, {VertexShaders.Count} vertex and {PixelShaders.Count} pixel shaders, {Nodes.Count} nodes, {Aliases.Count} aliases, {MaterialParameters.Count} material parameters, {MaterialKeys.Count} material keys";
            var passes = Nodes.SelectMany( n => n.Passes ).ToList();
            var wrong = passes.Count( p => p.VertexShaderIdx.Value >= VertexShaders.Count || p.PixelShaderIdx.Value >= PixelShaders.Count );
            yield return $"passes: {passes.Count}, naming a shader that does not exist: {wrong}";
            foreach( var group in passes.GroupBy( p => p.Id.Value ).OrderByDescending( g => g.Count() ) ) {
                static string List( IEnumerable<uint> of ) { var all = of.Distinct().Order().ToList(); return string.Join( ",", all.Take( 12 ) ) + ( all.Count > 12 ? $",... ({all.Count})" : "" ); }
                yield return $"  {( CrcMaps.Passes.TryGetValue( group.Key, out var name ) ? name : $"0x{group.Key:X8}" )}: {group.Count()}x  vs {List( group.Select( p => p.VertexShaderIdx.Value ) )}  ps {List( group.Select( p => p.PixelShaderIdx.Value ) )}";
            }
            if( other == null ) yield break;
            foreach( var (kind, mine, theirs) in new[] { ("vertex", VertexShaders, other.VertexShaders), ("pixel", PixelShaders, other.PixelShaders) } ) {
                var known = theirs.Select( Key ).ToHashSet();
                var changed = Enumerable.Range( 0, mine.Count ).Where( i => !known.Contains( Key( mine[i] ) ) ).ToList();
                yield return $"{kind} shaders not in the other package: {changed.Count} of {mine.Count}" + ( changed.Count > 0 ? $"  [{string.Join( ",", changed.Take( 40 ) )}{( changed.Count > 40 ? ",..." : "" )}]" : "" );
            }
            var same = Nodes.Count == other.Nodes.Count && Nodes.Zip( other.Nodes ).All( x => x.First.Selector.Value == x.Second.Selector.Value );
            yield return $"nodes: {( same ? "the same choices as the other package" : "different choices" )}";
            static string Key( ShpkShader shader ) => Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( shader.Program ) );
        }
    }
}
