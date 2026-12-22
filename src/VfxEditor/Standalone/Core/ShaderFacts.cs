using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Formats.ShpkFormat;
using VfxEditor.Formats.ShpkFormat.Utils;

namespace VfxEditor.Standalone.Core {
    /// <summary>What a shader package takes from a material: every constant with its default, every key with the values it knows, every texture.</summary>
    public sealed class ShaderFacts {
        /// <param name="Default">Null when the package does not carry defaults.</param>
        public sealed record Constant( uint Id, int Offset, int Count, float[] Default ) {
            /// <summary>Where it is among the shader's numbers, such as g_MaterialParameter[02].xyz.</summary>
            public string Place => $"g_MaterialParameter[{Offset / 16:00}].{string.Concat( Enumerable.Range( Offset / 4, Count ).Select( i => "xyzw"[i % 4] ) )}";
        }
        /// <param name="Values">Every value one of the package's programs is for, the default first.</param>
        public sealed record Key( uint Id, uint Default, uint[] Values );
        /// <param name="Material">Whether it comes from the material; the rest the game fills in itself.</param>
        public sealed record Sampler( uint Id, string Name, bool Material );

        public readonly List<Constant> Constants = [];
        public readonly List<Key> Keys = [];
        public readonly List<Sampler> Samplers = [];

        private static readonly ConditionalWeakTable<ShpkFile, ShaderFacts> Known = [];
        public static ShaderFacts Of( ShpkFile package ) => package == null ? null : Known.GetValue( package, p => new( p, () => p ) );

        private static readonly Dictionary<string, (DateTime Time, ShaderFacts Facts)> Named = [];

        /// <summary>Of the shader package with this name, or null when it is not there to read.</summary>
        public static ShaderFacts Of( string shader ) {
            var path = MtrlFile.PackagePath( shader ).Path;
            if( path.Length == 0 ) return null;
            var time = File.Exists( path ) ? File.GetLastWriteTimeUtc( path ) : default;
            if( Named.TryGetValue( path, out var known ) && known.Time == time ) return known.Facts;
            ShaderFacts facts = null;
            try {
                ShpkFile Read() => Open( File.Exists( path ) ? File.ReadAllBytes( path ) : Dalamud.DataManager.GetFile( path ).Data );
                var package = Read();
                facts = new( package, Read );
                package.Dispose();
            }
            catch( Exception e ) { Dalamud.Error( e, $"Error reading shader {path}" ); }
            Named[path] = (time, facts);
            return facts;
        }

        // Resources are bound in groups; the third is what a material brings along. The survey counts what the game's materials bind against this.
        private const int MaterialGroup = 2;

        private readonly Func<ShpkFile> Reopen;
        private readonly Dictionary<string, HashSet<string>> Inputs = [];

        /// <summary>The vertex data it reads with these keys, such as TEXCOORD0; empty when that cannot be told.</summary>
        public HashSet<string> VertexInputs( IEnumerable<(uint Id, uint Value)> keys ) {
            var values = keys.DistinctBy( k => k.Id ).OrderBy( k => k.Id ).ToDictionary( k => k.Id, k => k.Value );
            var which = string.Join( ",", values );
            if( Reopen == null ) return [];
            if( Inputs.TryGetValue( which, out var known ) ) return known;
            try { known = Reopen().VertexInputs( values ); }
            catch( Exception e ) { Dalamud.Error( e, "Error reading what a shader takes from the model" ); known = []; }
            return Inputs[which] = known;
        }

        private ShaderFacts( ShpkFile package, Func<ShpkFile> reopen ) {
            Reopen = reopen;
            foreach( var p in package.MaterialParameters.OrderBy( p => p.Offset.Value ).ThenBy( p => p.Id.Value ) )
                Constants.Add( new( p.Id.Value, p.Offset.Value, ( int )p.Size.Value / 4, package.HasDefaultMaterialValues.Value ? p.Default : null ) );
            var used = package.MaterialKeyValues();
            for( var i = 0; i < package.MaterialKeys.Count; i++ ) {
                var key = package.MaterialKeys[i];
                Keys.Add( new( key.Id.Value, key.DefaultValue.Value, [key.DefaultValue.Value, .. used[i].Where( v => v != key.DefaultValue.Value ).Order()] ) );
            }
            foreach( var s in package.Samplers ) if( !Samplers.Exists( o => o.Id == s.Id ) )
                Samplers.Add( new( s.Id, s.GetText(), s.Slot.Value == MaterialGroup && s.Id != ShpkFile.TableSamplerId ) );
        }

        private ShaderFacts() { }

        /// <summary>From what <see cref="GameMaterials.Collect"/> wrote; that does not have the vertex data.</summary>
        internal static ShaderFacts Of( bool defaults, IEnumerable<JsonArray> constants, IEnumerable<JsonArray> keys, IEnumerable<JsonArray> samplers, Func<JsonNode, float> number ) {
            var facts = new ShaderFacts();
            foreach( var c in constants.OrderBy( c => ( int )c[1] ).ThenBy( c => ( uint )c[0] ) ) facts.Constants.Add( new( ( uint )c[0], ( int )c[1], ( int )c[2], defaults ? [.. c.Skip( 3 ).Select( number )] : null ) );
            foreach( var k in keys ) facts.Keys.Add( new( ( uint )k[0], ( uint )k[1], [( uint )k[1], .. k.Skip( 2 ).Select( v => ( uint )v ).Where( v => v != ( uint )k[1] )] ) );
            foreach( var s in samplers ) if( !facts.Samplers.Exists( o => o.Id == ( uint )s[0] ) ) facts.Samplers.Add( new( ( uint )s[0], s[1].ToString(), ( int )s[2] == MaterialGroup && ( uint )s[0] != ShpkFile.TableSamplerId ) );
            return facts;
        }

        public Constant ConstantOf( uint id ) => Constants.Find( c => c.Id == id );
        public Key KeyOf( uint id ) => Keys.Find( k => k.Id == id );
        public Sampler SamplerOf( uint id ) => Samplers.Find( s => s.Id == id );

        /// <summary>The name of a key or of a key's value where it is known, else its number.</summary>
        public static string KeyName( uint id ) => CrcMaps.Keys.TryGetValue( id, out var name ) ? name : $"0x{id:X8}";

        public static ShpkFile Open( byte[] data ) => new( new BinaryReader( new MemoryStream( data ) ), false );
    }
}
