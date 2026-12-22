using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Formats.MtrlFormat.Shader;
using VfxEditor.Formats.MtrlFormat.Texture;
using VfxEditor.Parsing;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A material's settings beside everything its shader package takes: what the file does not write has the package's default. Setting one
    /// writes it into the file, putting it back takes it out again. Every change is one undo step.
    /// </summary>
    public static class MaterialSettings {
        /// <param name="Value">What the file writes, or null.</param>
        /// <param name="Default">Null when the package carries none.</param>
        /// <param name="Supported">False when the file writes something its shader does not take.</param>
        public sealed record Constant( uint Id, string Place, int Count, float[] Default, float[] Value, bool Supported ) {
            public bool InFile => Value != null;
            /// <summary>As many numbers as the shader takes, also when the file writes more or fewer.</summary>
            public float[] Current => Value == null ? Default : Value.Length == Count ? Value : [.. Enumerable.Range( 0, Count ).Select( i => i < Value.Length ? Value[i] : Default?[i] ?? 0 )];
            /// <summary>Written and not the same as the default.</summary>
            public bool Changed => InFile && ( Default == null || !Same( Default, Value ) );
            public MaterialNames.Name Name => MaterialNames.Of( Id );
        }

        public sealed record Key( uint Id, uint? Default, uint[] Values, uint? Value, bool Supported ) {
            public bool InFile => Value != null;
            public uint Current => Value ?? Default ?? 0;
            public bool Changed => InFile && Value != Default;
        }

        /// <param name="Needed">The shader takes it and the material has to bring it.</param>
        /// <param name="Texture">The picture it shows; null when the file does not have the sampler.</param>
        public sealed record Sampler( uint Id, string Name, bool Supported, bool Needed, string Texture ) {
            public bool InFile => Texture != null;
            public bool Missing => Needed && string.IsNullOrEmpty( Texture );
        }

        public static bool Same( float[] a, float[] b ) => a.AsSpan().SequenceEqual( b );

        // ===== Reading =====

        public static List<Constant> Constants( MtrlFile file ) {
            var facts = file.Facts();
            float[] Written( uint id ) => file.ConstantList.Find( c => c.Id.Value == id )?.Values.Select( v => v.Value ).ToArray();
            var all = facts?.Constants.Select( c => new Constant( c.Id, c.Place, c.Count, c.Default, Written( c.Id ), true ) ).ToList() ?? [];
            foreach( var own in file.ConstantList.Where( o => !all.Exists( c => c.Id == o.Id.Value ) ).ToList() )
                if( !all.Exists( c => c.Id == own.Id.Value ) ) all.Add( new( own.Id.Value, "", own.Values.Count, null, Written( own.Id.Value ), facts == null ) );
            return all;
        }

        public static List<Key> Keys( MtrlFile file ) {
            var facts = file.Facts();
            uint? Written( uint id ) => file.KeyList.Find( k => k.Id.Value == id )?.Value.Value;
            var all = facts?.Keys.Select( k => new Key( k.Id, k.Default, k.Values, Written( k.Id ), true ) ).ToList() ?? [];
            foreach( var own in file.KeyList ) if( !all.Exists( k => k.Id == own.Id.Value ) ) all.Add( new( own.Id.Value, null, [own.Value.Value], own.Value.Value, facts == null ) );
            return all;
        }

        /// <summary>What the material shows or should: the pictures its shader takes from it, and whatever else the file has.</summary>
        public static List<Sampler> Samplers( MtrlFile file ) {
            var facts = file.Facts();
            string Shown( uint id ) => file.SamplerList.Find( s => s.Id.Value == id ) is { } s ? TextureOf( file, s )?.Path.Value ?? "" : null;
            var all = facts?.Samplers.Where( s => s.Material || Shown( s.Id ) != null ).Select( s => new Sampler( s.Id, s.Name, true, s.Material, Shown( s.Id ) ) ).ToList() ?? [];
            foreach( var own in file.SamplerList ) if( !all.Exists( s => s.Id == own.Id.Value ) ) all.Add( new( own.Id.Value, $"0x{own.Id.Value:X8}", facts == null, false, Shown( own.Id.Value ) ) );
            return all;
        }

        private static MtrlTexture TextureOf( MtrlFile file, MtrlSampler sampler ) => sampler.TextureIndex.Value is var at && at >= 0 && at < file.TextureList.Count ? file.TextureList[at] : null;

        // ===== Changing =====

        /// <summary>One undo step for everything done in it.</summary>
        internal static void Edit( MtrlFile file, Action<Action<ICommand>> change ) => Together( file, () => change( file.Command.AddAndExecute ) );

        private static MtrlFile Within;
        /// <summary>Several changes as one undo step; when one of them fails none is made.</summary>
        public static void Together( MtrlFile file, Action changes ) {
            if( Within == file ) { changes(); return; }
            Within = file;
            try { file.Command.ExecuteAutomation( changes ); }
            finally { Within = null; }
        }

        public static void SetConstant( MtrlFile file, uint id, float[] values ) {
            if( values.Length == 0 || values.Any( v => !float.IsFinite( v ) ) ) throw new ArgumentException( "常量要是普通的数字 / a constant takes ordinary numbers" );
            var facts = file.Facts();
            var known = facts?.ConstantOf( id );
            var written = file.ConstantList.Where( c => c.Id.Value == id ).ToList();
            if( known == null && written.Count == 0 ) throw new ArgumentException( facts == null ? $"读不到着色器包 {file.Shader.Value}，不能新增常量 / its shader package cannot be read, so no constant can be added" : $"着色器 {file.Shader.Value} 没有常量 0x{id:X8} / the shader has no such constant" );
            var count = known?.Count ?? written[0].Values.Count;
            if( values.Length != count ) throw new ArgumentException( $"常量 0x{id:X8} 要 {count} 个数 / it takes {count} numbers" );
            Edit( file, run => {
                if( written.Count == 0 ) { run( new ListAddCommand<MtrlMaterialParameter>( file.ConstantList, NewConstant( file, id, values ) ) ); return; }
                foreach( var constant in written ) {
                    if( constant.Values.Count != count ) { run( new ListSetCommand<ParsedFloat>( constant.Values, values.Select( v => new ParsedFloat( "##Value", v ) ) ) ); continue; }
                    for( var i = 0; i < count; i++ ) if( constant.Values[i].Value != values[i] ) run( new ParsedSimpleCommand<float>( constant.Values[i], values[i] ) );
                }
            } );
        }

        /// <summary>Back to the package's default, by taking it out of the file.</summary>
        public static void ResetConstant( MtrlFile file, uint id ) => Edit( file, run => {
            foreach( var constant in file.ConstantList.Where( c => c.Id.Value == id ).ToList() ) run( new ListRemoveCommand<MtrlMaterialParameter>( file.ConstantList, constant ) );
        } );

        public static void SetKey( MtrlFile file, uint id, uint value ) {
            var facts = file.Facts();
            var known = facts?.KeyOf( id );
            var written = file.KeyList.Where( k => k.Id.Value == id ).ToList();
            if( known == null && written.Count == 0 ) throw new ArgumentException( $"着色器 {file.Shader.Value} 没有着色器键 0x{id:X8}，或读不到它的着色器包 / the shader has no such key, or its package cannot be read" );
            if( known != null && !known.Values.Contains( value ) ) throw new ArgumentException( $"着色器键 0x{id:X8} 只能是 {string.Join( ", ", known.Values.Select( v => $"0x{v:X8}" ) )} / the key takes one of these" );
            Edit( file, run => {
                if( written.Count == 0 ) run( new ListAddCommand<MtrlKey>( file.KeyList, new( id, value ) ) );
                foreach( var key in written ) if( key.Value.Value != value ) run( new ParsedSimpleCommand<uint>( key.Value, value ) );
            } );
        }

        public static void ResetKey( MtrlFile file, uint id ) => Edit( file, run => {
            foreach( var key in file.KeyList.Where( k => k.Id.Value == id ).ToList() ) run( new ListRemoveCommand<MtrlKey>( file.KeyList, key ) );
        } );

        /// <summary>Every constant and key back to the package's default. Those the shader does not know stay.</summary>
        public static void ResetAll( MtrlFile file ) {
            if( file.Facts() is not { } facts ) return;
            Edit( file, run => {
                var constants = file.ConstantList.Where( c => facts.ConstantOf( c.Id.Value ) == null ).ToList();
                var keys = file.KeyList.Where( k => facts.KeyOf( k.Id.Value ) == null ).ToList();
                if( constants.Count != file.ConstantList.Count ) run( new ListSetCommand<MtrlMaterialParameter>( file.ConstantList, constants ) );
                if( keys.Count != file.KeyList.Count ) run( new ListSetCommand<MtrlKey>( file.KeyList, keys ) );
            } );
        }

        // As ShaderEffect's material, which shows in the game; only when neither the caller nor the file has a better one
        private static uint UsualSampling( MtrlFile file ) => file.SamplerList.Count > 0 ? FlagsOf( file.SamplerList[0] ) : 0x000F8355;

        /// <summary>Shows a picture through a sampler, which is added when the file does not have it.</summary>
        public static void SetTexture( MtrlFile file, uint id, string path, uint? flags = null ) {
            path = ( path ?? "" ).Trim().Replace( '\\', '/' );
            if( path.Length == 0 || path.Contains( ':' ) ) throw new ArgumentException( "贴图要写游戏路径，例如 chara/…/xxx_n.tex / a texture is given by its game path" );
            var written = file.SamplerList.Find( s => s.Id.Value == id );
            if( written == null && file.Facts()?.SamplerOf( id ) == null ) throw new ArgumentException( $"着色器 {file.Shader.Value} 没有采样器 0x{id:X8}，或读不到它的着色器包 / the shader has no such sampler, or its package cannot be read" );
            Edit( file, run => {
                if( written != null && TextureOf( file, written ) is { } own && file.SamplerList.Count( s => s.TextureIndex.Value == written.TextureIndex.Value ) == 1 ) {
                    if( own.Path.Value != path ) run( new ParsedSimpleCommand<string>( own.Path, path, own.Path.OnChangeAction ) );
                    return;
                }
                var at = AddTexture( file, run, path );
                if( written == null ) run( new ListAddCommand<MtrlSampler>( file.SamplerList, NewSampler( file, id, flags ?? UsualSampling( file ), at ) ) );
                else run( new ParsedSimpleCommand<int>( written.TextureIndex, at ) );
            } );
        }

        // ===== Making the pieces =====

        internal static MtrlMaterialParameter NewConstant( MtrlFile file, uint id, float[] values ) {
            var constant = new MtrlMaterialParameter( file );
            constant.Id.Value = id;
            constant.Values.AddRange( values.Select( v => new ParsedFloat( "##Value", v ) ) );
            return constant;
        }

        internal static MtrlSampler NewSampler( MtrlFile file, uint id, uint flags, int texture ) {
            using var bytes = new MemoryStream();
            using var w = new BinaryWriter( bytes );
            w.Write( id ); w.Write( flags ); w.Write( ( uint )texture );
            bytes.Position = 0;
            using var r = new BinaryReader( bytes );
            return new( file, r );
        }

        internal static uint FlagsOf( MtrlSampler sampler ) {
            using var bytes = new MemoryStream();
            using var w = new BinaryWriter( bytes );
            sampler.Write( w );
            return BitConverter.ToUInt32( bytes.ToArray(), 4 );
        }

        /// <summary>The number of a texture with this path, added when there is none.</summary>
        internal static int AddTexture( MtrlFile file, Action<ICommand> run, string path ) {
            var at = file.TextureList.FindIndex( t => t.Path.Value.Equals( path, StringComparison.OrdinalIgnoreCase ) );
            if( at >= 0 ) return at;
            if( file.TextureList.Count >= 255 ) throw new ArgumentException( "材质最多放 255 张贴图 / a material holds at most 255 textures" );
            var texture = new MtrlTexture();
            texture.Path.Value = path;
            run( new ListAddCommand<MtrlTexture>( file.TextureList, texture ) );
            return file.TextureList.Count - 1;
        }
    }
}
