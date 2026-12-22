using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using VfxEditor.Standalone.Preview;
using static VfxEditor.AvfxFormat.Enums;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Reads an effect description before it is built. Finds everything that is wrong with it at once, where building stops at the first and
    /// passes over what it does not know; and fills in what may be written short: meshes and textures that are made on the spot, the parts
    /// of the templates, and colours by name or as #rrggbb.
    /// </summary>
    public sealed class EffectRecipe {
        public const string MadeTexture = "make:";

        public readonly List<string> Errors = [];
        public readonly List<string> Warnings = [];
        private readonly string Folder;
        private readonly bool Strict;
        private Vector3 Main = Vector3.One, Accent = Vector3.One;

        /// <summary>What a field holds. A curve takes one value or a list of {time, value}.</summary>
        private enum Kind { Text, Yes, Number, Whole, Vector, Curve, Colour, Mesh, Picture, Choice, Part }

        private sealed record Field( Kind Kind, int Size = 1, float Low = float.NegativeInfinity, float High = float.PositiveInfinity, string[] Choices = null, Dictionary<string, Field> Inside = null );

        private static readonly string[] Borders = Enum.GetNames<TextureBorderType>();
        private static readonly Dictionary<string, Field> Moves = new() { ["scale"] = new( Kind.Curve, 2 ), ["scroll"] = new( Kind.Curve, 2 ), ["rotation"] = new( Kind.Curve ), ["step"] = new( Kind.Yes ) };

        private static Dictionary<string, Field> Layer( params (string, Field)[] more ) => new( new Dictionary<string, Field> {
            ["texture"] = new( Kind.Picture ), ["border"] = new( Kind.Choice, Choices: Borders ), ["scroll"] = new( Kind.Vector, 2 ), ["uv"] = new( Kind.Part, Inside: Moves ), ["uvOf"] = new( Kind.Whole, 1, 0, 3 ),
        }.Concat( more.Select( m => new KeyValuePair<string, Field>( m.Item1, m.Item2 ) ) ) );

        private static readonly Dictionary<string, Field> Element = new() {
            ["name"] = new( Kind.Text ), ["model"] = new( Kind.Mesh ), ["texture"] = new( Kind.Picture ),
            ["start"] = new( Kind.Whole, 1, 0, 3600 ), ["end"] = new( Kind.Whole, 1, 1, 3600 ), ["life"] = new( Kind.Whole, 1, 1, 3600 ),
            ["blend"] = new( Kind.Choice, Choices: [.. Enum.GetNames<DrawMode>().Where( n => !n.StartsWith( "Unknown" ) )] ), ["facing"] = new( Kind.Choice, Choices: Enum.GetNames<RotationDirectionBase>() ),
            ["doubleSided"] = new( Kind.Yes ), ["solid"] = new( Kind.Yes ), ["priority"] = new( Kind.Whole, 1, 0, 15 ),
            ["position"] = new( Kind.Curve, 3 ), ["rotation"] = new( Kind.Curve, 3 ), ["quaternion"] = new( Kind.Curve, 4 ), ["scale"] = new( Kind.Curve, 3 ),
            ["color"] = new( Kind.Colour, 3 ), ["alpha"] = new( Kind.Curve ), ["brightness"] = new( Kind.Curve ),
            ["scroll"] = new( Kind.Vector, 2 ), ["uv"] = new( Kind.Part, Inside: Moves ), ["border"] = new( Kind.Choice, Choices: Borders ),
            ["mask"] = new( Kind.Picture ), ["maskScroll"] = new( Kind.Vector, 2 ), ["maskUv"] = new( Kind.Part, Inside: Moves ), ["maskBorder"] = new( Kind.Choice, Choices: Borders ),
            ["count"] = new( Kind.Whole, 1, 1, 1000 ), ["interval"] = new( Kind.Whole, 1, 1, 10000 ), ["emitFrom"] = new( Kind.Mesh ), ["speed"] = new( Kind.Number ), ["speedScale"] = new( Kind.Curve ), ["emitScale"] = new( Kind.Number, 1, 0 ),
            ["positionRandom"] = new( Kind.Curve, 3 ), ["rotationRandom"] = new( Kind.Curve, 3 ),
            ["bind"] = new( Kind.Part, Inside: new() { ["to"] = new( Kind.Choice, Choices: ["caster", "target"] ), ["point"] = new( Kind.Text ), ["follow"] = new( Kind.Yes ), ["travel"] = new( Kind.Whole, 1, 1, 3600 ) } ),
            ["carry"] = new( Kind.Part, Inside: new() { ["position"] = new( Kind.Curve, 3 ), ["rotation"] = new( Kind.Curve, 3 ), ["quaternion"] = new( Kind.Curve, 4 ) } ),
            ["fresnel"] = new( Kind.Part, Inside: new() { ["edge"] = new( Kind.Colour, 4 ), ["middle"] = new( Kind.Colour, 4 ), ["power"] = new( Kind.Number, 1, 0 ), ["separateAlpha"] = new( Kind.Yes ) } ),
            ["normal"] = new( Kind.Part, Inside: Layer( ("power", new( Kind.Curve )) ) ), ["distortion"] = new( Kind.Part, Inside: Layer( ("power", new( Kind.Curve )), ("targets", new( Kind.Text )) ) ),
            ["palette"] = new( Kind.Part, Inside: new() { ["texture"] = new( Kind.Picture ), ["offset"] = new( Kind.Curve ), ["border"] = new( Kind.Choice, Choices: Borders ) } ),
            ["morph"] = new( Kind.Part, Inside: new() { ["shapes"] = new( Kind.Text ), ["curve"] = new( Kind.Curve ), ["loop"] = new( Kind.Yes ) } ),
            ["skin"] = new( Kind.Part, Inside: new() { ["edge"] = new( Kind.Colour, 3 ), ["middle"] = new( Kind.Colour, 3 ), ["amount"] = new( Kind.Curve ), ["power"] = new( Kind.Number, 1, 0 ), ["texture"] = new( Kind.Picture ), ["tile"] = new( Kind.Number, 1, 0 ) } ),
            ["layers"] = new( Kind.Text ), ["look"] = new( Kind.Text ), ["proxy"] = new( Kind.Yes ), ["image"] = new( Kind.Text ),
            ["sound"] = new( Kind.Text ), ["soundNumber"] = new( Kind.Whole, 1, 0 ),
        };
        private static readonly Dictionary<string, Field> Over = Layer( ("color", new( Kind.Choice, Choices: ["Multiply", "Add", "Subtract", "Max", "Min"] )), ("alpha", new( Kind.Choice, Choices: ["Multiply", "Max", "Min", "None"] )) );
        private static readonly string[] Top = ["format", "version", "name", "replaces", "elements", "main", "accent", "template"];

        /// <summary>Every field there is, for the check on the guide.</summary>
        public static IEnumerable<string> Names => Element.Concat( Element.Values.Where( f => f.Inside != null ).SelectMany( f => f.Inside ) ).Concat( Over ).Select( f => f.Key ).Where( k => k != "image" ).Distinct(); // that one is only for Blender to show

        private EffectRecipe( string folder, bool strict ) => (Folder, Strict) = (folder, strict);

        /// <summary>Checks a description and writes everything short out in full; the one given stays as it is.</summary>
        /// <param name="folder">Where its files are; those of the templates are found from anywhere.</param>
        /// <param name="strict">What it does not know is a mistake, and not only worth a warning: whoever writes it by hand meant something by it.</param>
        public static (JsonObject Spec, EffectRecipe Read) Read( JsonObject given, string folder, bool strict ) {
            var read = new EffectRecipe( folder, strict );
            var spec = Plain( given );
            spec["format"] ??= "ffxiv-vfx-spec";
            spec["version"] ??= 1;
            foreach( var (key, _) in spec ) if( !Top.Contains( key ) ) ( strict ? read.Errors : read.Warnings ).Add( $"{key}: 不认识，没有用上 / unknown, not used{Nearest( key, Top )}" );
            foreach( var key in new[] { "main", "accent" } ) if( spec[key] is { } colour ) {
                try {
                    var value = read.ColourOf( colour, 3, key );
                    if( key == "main" ) read.Main = new( value[0], value[1], value[2] );
                    else read.Accent = new( value[0], value[1], value[2] );
                }
                catch( ArgumentException e ) { read.Errors.Add( e.Message ); }
                spec.Remove( key );
            }
            if( spec["elements"] is not JsonArray { Count: > 0 } elements ) read.Errors.Add( "elements: 需要一个列表，至少一个元素 / a list with at least one element is needed" );
            else for( var i = 0; i < elements.Count; i++ ) {
                if( elements[i] is not JsonObject element ) { read.Errors.Add( $"elements[{i}]: 应是对象 / not an object" ); continue; }
                read.One( element, $"elements[{i}]{( element["name"] is { } name ? $" ({name})" : "" )}" );
            }
            return (Plain( spec ), read);
        }

        /// <summary>A copy as if read from a file: numbers put in by the program can only be read back as the type they had.</summary>
        private static JsonObject Plain( JsonObject spec ) => JsonNode.Parse( spec.ToJsonString() )!.AsObject();

        private static string Nearest( string word, IEnumerable<string> known ) {
            static int Apart( string a, string b ) {
                var row = Enumerable.Range( 0, b.Length + 1 ).ToArray();
                for( var i = 1; i <= a.Length; i++ ) {
                    var corner = row[0];
                    row[0] = i;
                    for( var j = 1; j <= b.Length; j++ ) (corner, row[j]) = (row[j], Math.Min( Math.Min( row[j], row[j - 1] ) + 1, corner + ( a[i - 1] == b[j - 1] ? 0 : 1 ) ));
                }
                return row[^1];
            }
            var best = known.MinBy( k => Apart( word.ToLowerInvariant(), k.ToLowerInvariant() ) );
            return best != null && Apart( word.ToLowerInvariant(), best.ToLowerInvariant() ) <= Math.Max( 1, word.Length / 3 ) ? $" — {best}?" : "";
        }

        private void One( JsonObject e, string at ) {
            Fields( e, Element, at );
            if( e["layers"] is { } layers ) {
                if( layers is not JsonArray { Count: <= 3 } list || list.Any( l => l is not JsonObject ) ) Errors.Add( $"{at}.layers: 1 到 3 个对象的列表 / a list of 1 to 3 objects" );
                else for( var i = 0; i < list.Count; i++ ) Fields( ( JsonObject )list[i], Over, $"{at}.layers[{i}]" );
            }
            if( e["morph"]?["shapes"] is JsonArray shapes ) for( var i = 0; i < shapes.Count; i++ ) Try( $"{at}.morph.shapes[{i}]", () => shapes[i] = Mesh( shapes[i]!.ToString() ) );
            if( e["model"] == null && e["skin"] == null && e["proxy"]?.ToString() != "true" ) Errors.Add( $"{at}.model: 缺少 / missing, for example \"shape:plane\"" );
            if( e["mask"] != null && e["layers"] != null ) Errors.Add( $"{at}: mask 和 layers 只能写一个 / use either mask or layers" );
            foreach( var key in new[] { "mask", "layers", "palette", "distortion", "normal" } ) if( e[key] != null && e["texture"] == null ) Errors.Add( $"{at}.{key}: 需要 texture / goes over a texture, which is missing" );

            int Whole( string key, int fallback ) => Given( e[key] ) is { } n ? ( int )n : fallback;
            int start = Whole( "start", 0 ), end = Whole( "end", 30 ), life = Whole( "life", end - start );
            if( end <= start ) { Errors.Add( $"{at}: end ({end}) 要大于 start ({start}) / must be after start" ); return; }
            if( end - start > 600 || life > 600 ) Warnings.Add( $"{at}: 超过 600 帧（20 秒），游戏自带的特效没有这么长的 / longer than 600 frames, which nothing in the game is" );
            var copies = Whole( "count", 1 ) * ( e["interval"] != null ? Math.Max( 1, Math.Min( life, end - start ) / Math.Max( 1, Whole( "interval", 1 ) ) ) : 1 );
            if( copies > 1000 ) Warnings.Add( $"{at}: 同时约有 {copies} 个，太多会卡 / about {copies} at once, which is heavy" );
            if( Whole( "count", 1 ) > 1 && e["emitFrom"] == null && e["positionRandom"] == null && e["rotationRandom"] == null ) Warnings.Add( $"{at}: count 的几个会完全重叠，加上 emitFrom 或 positionRandom / the copies lie on top of each other without emitFrom or positionRandom" );
            // A little over is how a shortened template ends; a fade that is never reached is a mistake
            if( e["alpha"] is JsonArray { Count: > 0 } keys && keys[0] is JsonObject && keys.OfType<JsonObject>().Max( k => Given( k["time"] ) ?? 0 ) is var last && last > life * 1.25f + 2 )
                Warnings.Add( $"{at}.alpha: 最后的关键帧在第 {last} 帧，但它第 {life} 帧就消失了（时间从元素开始时算）/ its last key is at frame {last}, but it is gone after {life} (times count from the element's start)" );
        }

        private void Try( string at, Action action ) {
            try { action(); }
            catch( Exception x ) when( x is ArgumentException or FileNotFoundException or NotSupportedException ) { Errors.Add( $"{at}: {x.Message}" ); }
        }

        private void Fields( JsonObject owner, Dictionary<string, Field> known, string at ) {
            foreach( var (key, value) in owner.ToList() ) {
                if( !known.TryGetValue( key, out var field ) ) { ( Strict ? Errors : Warnings ).Add( $"{at}.{key}: 没有这个字段 / no such field{Nearest( key, known.Keys )}" ); continue; }
                if( value == null ) { owner.Remove( key ); continue; }
                var where = $"{at}.{key}";
                Try( where, () => {
                    switch( field.Kind ) {
                        case Kind.Yes: if( value is not JsonValue yes || !yes.TryGetValue<bool>( out _ ) ) throw new ArgumentException( "true / false" ); break;
                        case Kind.Number or Kind.Whole:
                            var number = Number( value );
                            if( number < field.Low || number > field.High ) throw new ArgumentException( $"{number}: {field.Low}..{field.High}" );
                            if( field.Kind == Kind.Whole ) owner[key] = ( int )MathF.Round( number );
                            break;
                        case Kind.Vector: Numbers( value, field.Size ); break;
                        case Kind.Curve or Kind.Colour: Curve( owner, key, value, field ); break;
                        case Kind.Choice:
                            owner[key] = field.Choices.FirstOrDefault( c => c.Equals( value.ToString(), StringComparison.OrdinalIgnoreCase ) ) ?? throw new ArgumentException( $"\"{value}\": {string.Join( ", ", field.Choices )}" );
                            break;
                        case Kind.Mesh: owner[key] = Mesh( value.ToString() ); break;
                        case Kind.Picture: owner[key] = Picture( value.ToString() ); break;
                        case Kind.Part:
                            if( value is not JsonObject part ) throw new ArgumentException( $"应是对象 / should be an object with {string.Join( ", ", field.Inside.Keys )}" );
                            Fields( part, field.Inside, where );
                            break;
                    }
                } );
            }
        }

        /// <summary>A number, whether it was read from a file or already put in place here.</summary>
        private static float? Given( JsonNode value ) => value is not JsonValue v ? null : v.TryGetValue<double>( out var read ) && double.IsFinite( read ) ? ( float )read : v.TryGetValue<int>( out var whole ) ? whole : v.TryGetValue<float>( out var put ) ? put : null;

        private static float Number( JsonNode value ) => Given( value ) ?? throw new ArgumentException( $"应是数字 / should be a number: {value?.ToJsonString() ?? "null"}" );

        private static float[] Numbers( JsonNode value, int size ) => value is JsonArray list && list.Count == size ? [.. list.Select( Number )] : size == 1 ? [Number( value )] : throw new ArgumentException( $"应是 {size} 个数 / should be {size} numbers: {value?.ToJsonString() ?? "null"}" );

        private void Curve( JsonObject owner, string key, JsonNode value, Field field ) {
            JsonNode One( JsonNode given ) {
                if( field.Kind == Kind.Colour ) return new JsonArray( [.. ColourOf( given, field.Size, key ).Select( v => ( JsonNode )v )] );
                // One number for a scale means all of its axes
                if( key == "scale" && Given( given ) is { } times ) return new JsonArray( [.. Enumerable.Repeat( 0, field.Size ).Select( _ => ( JsonNode )times )] );
                Numbers( given, field.Size );
                return given!.DeepClone();
            }
            if( value is not JsonArray keys || keys.Count == 0 || keys[0] is not JsonObject ) { owner[key] = One( value ); return; }
            for( var i = 0; i < keys.Count; i++ ) {
                if( keys[i] is not JsonObject one || one["time"] == null || one["value"] == null ) throw new ArgumentException( $"[{i}]: 每个关键帧都要有 time 和 value / every key needs time and value" );
                if( one.Select( o => o.Key ).FirstOrDefault( k => k is not ("time" or "value") ) is { } other ) throw new ArgumentException( $"[{i}].{other}: 只有 time 和 value / only time and value" );
                try {
                    var time = ( int )MathF.Round( Number( one["time"] ) );
                    if( time < 0 ) throw new ArgumentException( $"time {time}" );
                    one["value"] = One( one["value"] );
                }
                catch( ArgumentException x ) { throw new ArgumentException( $"[{i}]: {x.Message}" ); }
            }
        }

        // ===== Written short =====

        /// <summary>Numbers, #rrggbb, or main, accent and white with -light or -dark.</summary>
        private float[] ColourOf( JsonNode value, int size, string what ) {
            if( value is JsonArray list && ( list.Count == size || size == 4 && list.Count == 3 ) ) return [.. list.Select( Number ), .. Enumerable.Repeat( 1f, size - list.Count )];
            if( value is not JsonValue text || !text.TryGetValue<string>( out var name ) ) throw new ArgumentException( $"{what}: 颜色写成 [r,g,b]、\"#rrggbb\" 或 \"main\" / a colour is [r,g,b], \"#rrggbb\" or \"main\": {value?.ToJsonString() ?? "null"}" );
            var colour = name.StartsWith( '#' ) ? EffectTemplates.ParseColour( name )!.Value : EffectTemplates.NamedColour( name, Main, Accent );
            return size == 4 ? [colour.X, colour.Y, colour.Z, 1] : [colour.X, colour.Y, colour.Z];
        }

        private static string Kept( string kind, string text, string extension ) {
            var folder = Path.Combine( StudioPaths.WorkTempDir, "recipe" );
            Directory.CreateDirectory( folder );
            var hash = Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( System.Text.Encoding.UTF8.GetBytes( text.ToLowerInvariant() ) ) )[..12].ToLowerInvariant();
            return Path.Combine( folder, $"{kind}_{hash}{extension}" );
        }

        /// <summary>A file next to the description, or one of the templates' ("parts/quad.glb").</summary>
        private string Find( string name, string[] kinds ) {
            foreach( var folder in new[] { Folder, EffectTemplates.Folder } ) if( folder != null && Path.Combine( folder, name ) is var path && File.Exists( path ) ) return Path.GetFullPath( path );
            var parts = Path.Combine( EffectTemplates.Folder, "parts" );
            var there = Directory.Exists( parts ) ? Directory.GetFiles( parts ).Where( f => kinds.Contains( Path.GetExtension( f ) ) ).Select( f => $"parts/{Path.GetFileName( f )}" ).ToList() : [];
            throw new FileNotFoundException( $"找不到 / not found: {name}{Nearest( name, there )}" );
        }

        private string Mesh( string name ) {
            if( !name.StartsWith( EffectShapes.Prefix, StringComparison.OrdinalIgnoreCase ) ) return Find( name, [".glb"] );
            EffectShapes.Read( name );
            var path = Kept( "shape", name, ".glb" );
            if( !File.Exists( path ) ) EffectShapes.Save( name, path );
            return path;
        }

        private string Picture( string name ) {
            if( !name.StartsWith( MadeTexture, StringComparison.OrdinalIgnoreCase ) ) return Path.GetExtension( name ) is ".atex" or ".tex" && ( Dalamud.GameFileExists( name.ToLowerInvariant() ) || EffectMod.Resolve( name.ToLowerInvariant() ) != null ) ? name : Find( name, [".png"] );
            var path = Kept( "make", name, ".png" );
            if( File.Exists( path ) ) return path;
            var (type, values) = EffectShapes.Parse( name[MadeTexture.Length..] );
            if( !TextureMaker.All.Any( g => g.Id.Equals( type, StringComparison.OrdinalIgnoreCase ) ) ) throw new ArgumentException( $"没有这个贴图生成器 / no such generator: {type}{Nearest( type, TextureMaker.All.Select( g => g.Id ) )} (vfx_effect_guide)" );
            var recipe = new TextureRecipe { Type = type, Size = 256 };
            float Take( string key, float fallback ) => values.Remove( key, out var v ) ? v : fallback;
            recipe.Size = ( int )Take( "size", 256 );
            if( recipe.Size is not (64 or 128 or 256 or 512 or 1024) ) throw new ArgumentException( "size: 64, 128, 256, 512, 1024" );
            (recipe.Time, recipe.Polar, recipe.Tiling, recipe.Normal, recipe.Alpha) = (Take( "time", 1.4f ), Take( "polar", 0 ) != 0, Take( "tiling", 0 ) != 0, Take( "normal", 0 ) != 0, Take( "alpha", 1 ) != 0);
            recipe.Values = values;
            File.WriteAllBytes( path, Maker( recipe ) );
            return path;
        }

        /// <summary>Makes a texture; set by the session, which has the graphics device.</summary>
        internal static Func<TextureRecipe, byte[]> Maker = _ => throw new NotSupportedException( "No D3D11 device / 没有可用的 D3D11 设备" );
    }
}
