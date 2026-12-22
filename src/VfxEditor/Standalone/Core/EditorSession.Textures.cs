using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Parsing;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    public sealed partial class EditorSession {
        private TextureMaker Maker;

        /// <summary>Settings by name with the generator's own for the rest.</summary>
        private byte[] MakeTexture( TextureRecipe recipe, out TextureMaker.Generator generator ) {
            generator = TextureMaker.All.FirstOrDefault( g => g.Id.Equals( recipe.Type, StringComparison.OrdinalIgnoreCase ) )
                ?? throw new ArgumentException( "type: " + string.Join( ", ", TextureMaker.All.Select( g => $"{g.Id} {g.Zh}" ) ) );
            var (made, values) = (generator, TextureMaker.Start( generator ).Values);
            foreach( var (key, value) in recipe.Values ) {
                var setting = made.Settings.FirstOrDefault( s => s.Key.Equals( key, StringComparison.OrdinalIgnoreCase ) || s.En.Equals( key, StringComparison.OrdinalIgnoreCase ) || s.Zh == key )
                    ?? throw new ArgumentException( $"{made.Id}: " + string.Join( ", ", made.Settings.Select( s => $"{s.En} {s.Zh} {s.Min}..{s.Max} ({s.Value})" ) ) );
                values[setting.Key] = value;
            }
            (recipe.Type, recipe.Values) = (generator.Id, values);
            Maker ??= new TextureMaker( Plugin.DirectXManager?.Device ?? throw new NotSupportedException( "No D3D11 device / 没有可用的 D3D11 设备" ) );
            return Maker.Png( recipe );
        }

        /// <summary>Makes a texture; saves it as a file and puts it into an effect when asked to.</summary>
        public RenderResult MakeTexture( TextureRecipe recipe, string output, string id, int[] particles ) => On( () => {
            var png = MakeTexture( recipe, out var generator );
            var values = recipe.Values;
            var info = new JsonObject {
                ["type"] = generator.Id, ["size"] = recipe.Size,
                ["settings"] = new JsonArray( generator.Settings.Select( s => ( JsonNode )new JsonObject { ["name"] = s.En, ["zh"] = s.Zh, ["min"] = s.Min, ["max"] = s.Max, ["value"] = values[s.Key] } ).ToArray() ),
            };
            if( !string.IsNullOrEmpty( output ) ) {
                SlotFxMod.Write( output, png );
                info["written"] = Path.GetFullPath( output );
            }
            if( !string.IsNullOrEmpty( id ) ) {
                var file = Effect( id );
                var texture = UseImage( file, png, generator.Id, ( particles ?? [] ).Select( i => ( AvfxNode )file.Main.Particles[i] ) );
                // A sheet of frames plays on the particles it is put on
                if( recipe.Columns > 1 && particles is { Length: > 0 } ) {
                    new EffectBatch( file, particles.Select( i => ( AvfxNode )file.Main.Particles[i] ) ).Flipbook( recipe.Columns, recipe.Columns, 0, Math.Max( 1, ( int )MathF.Round( recipe.Step * 30 ) ), true );
                    info["keyed"] = recipe.Columns * recipe.Columns;
                }
                info["texture"] = new JsonObject { ["index"] = file.Main.Textures.IndexOf( texture ), ["path"] = texture.PathTrimmed };
            }
            return new RenderResult( info, png );
        } );

        /// <summary>Adds an image to an effect as a texture of its own, and has particles show it. It is exported with the effect.</summary>
        public static AvfxTexture UseImage( AvfxFile file, byte[] png, string name, IEnumerable<AvfxNode> particles ) {
            var hash = Convert.ToHexString( System.Security.Cryptography.MD5.HashData( png ) )[..8].ToLowerInvariant();
            var path = $"vfx/common/texture/studio/{name.ToLowerInvariant()}_{hash}.atex";
            var texture = file.Main.Textures.FirstOrDefault( t => t.PathTrimmed == path );
            if( texture == null ) {
                var temp = Path.Combine( StudioPaths.WorkTempDir, $"vfx-{Guid.NewGuid():N}.png" );
                try {
                    File.WriteAllBytes( temp, png );
                    Texture( temp, "", path );
                }
                finally { File.Delete( temp ); }
                texture = ( AvfxTexture )new EffectLinks( file ).Create( "texture" );
                file.Command.AddAndExecute( new ParsedSimpleCommand<string>( texture.Path.Parsed, path ) );
            }
            var links = new EffectLinks( file );
            foreach( var particle in particles.OfType<AvfxParticle>() ) links.Connect( particle, texture, "贴图 1 Texture" );
            return texture;
        }
    }
}
