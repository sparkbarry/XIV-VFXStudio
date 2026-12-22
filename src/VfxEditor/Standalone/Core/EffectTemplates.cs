using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Ready-made effects to start from (Files/Templates): effect descriptions whose colours are names ("main", "accent" …)
    /// instead of numbers, so one can be made in any colours, size and length.
    /// </summary>
    public static class EffectTemplates {
        public sealed record Template( string Id, string Title, string Help, string Use, string Group, Vector3 Main, Vector3 Accent, int Frames, string Path, string Picture ) {
            /// <summary>The game has nothing that lives longer than 600 frames, so a long template stretches less.</summary>
            public float Longest => MathF.Min( LongestLength, MathF.Floor( 5900f / Frames ) / 10 );
        }

        /// <summary>What is chosen for an effect; nothing chosen leaves it as the template has it.</summary>
        public sealed record Options( Vector3? Main = null, Vector3? Accent = null, float Size = 1, float Length = 1, string Name = null, string Replaces = null );

        public const float SmallestSize = 0.2f, LargestSize = 5, ShortestLength = 0.25f, LongestLength = 4;

        public static string Folder => Path.Combine( Plugin.RootLocation, "Files", "Templates" );

        public static List<Template> All() {
            var found = new List<(int Order, Template Template)>();
            if( !Directory.Exists( Folder ) ) return [];
            foreach( var path in Directory.GetFiles( Folder, "*.json" ) ) {
                if( JsonNode.Parse( File.ReadAllText( path ) ) is not JsonObject spec || spec["template"] is not JsonObject about ) continue;
                var id = Path.GetFileNameWithoutExtension( path );
                var frames = spec["elements"]!.AsArray().Max( e => ( int )Number( e!["end"] ) );
                found.Add( (( int )Number( about["order"] ), new( id, about["title"]!.ToString(), about["help"]!.ToString(), about["use"]!.ToString(), about["group"]?.ToString() ?? "", Colour( about["main"] ), Colour( about["accent"] ), frames, path, Path.ChangeExtension( path, ".png" ))) );
            }
            return [.. found.OrderBy( f => f.Order ).Select( f => f.Template )];
        }

        public static Template Find( string id ) => All().FirstOrDefault( t => string.Equals( t.Id, id, StringComparison.OrdinalIgnoreCase ) )
            ?? throw new ArgumentException( $"没有这个模板 / no such template: {id} ({string.Join( ", ", All().Select( t => t.Id ) )})" );

        /// <summary>The template's description with the chosen colours, size and length written in.</summary>
        public static JsonObject Make( Template template, Options options ) {
            if( options.Size is not (>= SmallestSize and <= LargestSize) ) throw new ArgumentException( $"大小应在 {SmallestSize} 到 {LargestSize} 之间 / size out of range: {options.Size}" );
            if( options.Length is not (>= ShortestLength and <= LongestLength) || options.Length > template.Longest ) throw new ArgumentException( $"时长倍率应在 {ShortestLength} 到 {template.Longest} 之间 / length out of range: {options.Length}" );
            var spec = ( JsonObject )JsonNode.Parse( File.ReadAllText( template.Path ) )!;
            spec.Remove( "template" );
            spec["name"] = options.Name is { Length: > 0 } ? options.Name : template.Id;
            if( options.Replaces is { Length: > 0 } ) spec["replaces"] = options.Replaces;
            else spec.Remove( "replaces" );
            Vector3 main = options.Main ?? template.Main, accent = options.Accent ?? template.Accent;
            foreach( var e in spec["elements"]!.AsArray().OfType<JsonObject>() ) {
                Values( e, "color", v => Named( v, main, accent ) );
                foreach( var key in new[] { "position", "scale" } ) Values( e, key, v => Times( v, options.Size ) );
                foreach( var key in new[] { "position", "rotation", "quaternion", "scale", "color", "alpha", "brightness" } ) Stretch( e, key, options.Length );
                int start = Frame( e["start"], options.Length ), end = Frame( e["end"], options.Length );
                (e["start"], e["end"]) = (start, Math.Max( start + 1, end ));
                foreach( var key in new[] { "life", "interval" } ) if( e[key] != null ) e[key] = Math.Max( 1, Frame( e[key], options.Length ) );
                if( e["speed"] != null ) e["speed"] = Number( e["speed"] ) * options.Size / options.Length;
                foreach( var key in new[] { "scroll", "maskScroll" } ) if( e[key] != null ) e[key] = Times( e[key], 1 / options.Length );
                if( e["emitFrom"] != null ) e["emitScale"] = ( e["emitScale"] is { } spread ? Number( spread ) : 1 ) * options.Size;
                if( e["bind"]?["travel"] is { } travel ) e["bind"]!["travel"] = Math.Max( 1, Frame( travel, options.Length ) );
            }
            return ( JsonObject )JsonNode.Parse( spec.ToJsonString() )!; // every number as one read from a file
        }

        /// <summary>"main", "accent", either with "-light" (towards white) or "-dark"; numbers stay as they are.</summary>
        private static JsonNode Named( JsonNode value, Vector3 main, Vector3 accent ) {
            if( value is not JsonValue named || !named.TryGetValue<string>( out var name ) ) return value?.DeepClone();
            var colour = NamedColour( name, main, accent );
            return new JsonArray( colour.X, colour.Y, colour.Z );
        }

        internal static Vector3 NamedColour( string name, Vector3 main, Vector3 accent ) {
            var parts = name.Split( '-' );
            var colour = parts[0] switch { "main" => main, "accent" => accent, "white" => Vector3.One, _ => throw new ArgumentException( $"不认识的颜色名 / unknown colour name: {name}" ) };
            if( parts.Length > 1 ) colour = parts[1] switch { "light" => Vector3.Lerp( colour, Vector3.One, 0.65f ), "dark" => colour * 0.35f, _ => throw new ArgumentException( $"不认识的颜色名 / unknown colour name: {name}" ) };
            return colour;
        }

        private static bool IsKeys( JsonNode node ) => node is JsonArray { Count: > 0 } list && list[0] is JsonObject;

        private static void Values( JsonObject e, string key, Func<JsonNode, JsonNode> change ) {
            if( e[key] is not { } node ) return;
            if( !IsKeys( node ) ) e[key] = change( node );
            else foreach( var k in node.AsArray().OfType<JsonObject>() ) k["value"] = change( k["value"] );
        }

        private static void Stretch( JsonObject e, string key, float by ) {
            if( IsKeys( e[key] ) ) foreach( var k in e[key]!.AsArray().OfType<JsonObject>() ) k["time"] = Frame( k["time"], by );
        }

        private static JsonNode Times( JsonNode value, float by ) => new JsonArray( [.. value.AsArray().Select( v => ( JsonNode )( Number( v ) * by ) )] );

        private static int Frame( JsonNode value, float by ) => ( int )MathF.Round( Number( value ) * by );

        private static float Number( JsonNode value ) => value == null ? 0 : ( float )value.GetValue<double>();

        private static Vector3 Colour( JsonNode value ) => new( Number( value![0] ), Number( value[1] ), Number( value[2] ) );

        /// <summary>"#rrggbb" or "r,g,b" with each from 0 to 1.</summary>
        public static Vector3? ParseColour( string text ) {
            if( string.IsNullOrWhiteSpace( text ) ) return null;
            text = text.Trim();
            if( text.TrimStart( '#' ) is { Length: 6 } hex && int.TryParse( hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb ) ) return new Vector3( rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255 ) / 255;
            var parts = text.Split( ',' ).Select( p => float.TryParse( p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : float.NaN ).ToArray();
            return parts.Length == 3 && parts.All( p => p is >= 0 and <= 1 ) ? new( parts[0], parts[1], parts[2] ) : throw new ArgumentException( $"颜色应写成 #rrggbb 或 0 到 1 的 r,g,b / expected #rrggbb or r,g,b from 0 to 1: {text}" );
        }
    }

    public sealed partial class EditorSession {
        public JsonObject ListTemplates() => Run( () => VfxEditor.Automation.Wire.Success( new JsonObject {
            ["templates"] = new JsonArray( [.. EffectTemplates.All().Select( t => ( JsonNode )new JsonObject {
                ["id"] = t.Id, ["title"] = t.Title, ["help"] = t.Help, ["use"] = t.Use, ["group"] = t.Group, ["frames"] = t.Frames,
                ["main"] = new JsonArray( t.Main.X, t.Main.Y, t.Main.Z ), ["accent"] = new JsonArray( t.Accent.X, t.Accent.Y, t.Accent.Z ),
            } )] ),
        } ) );

        /// <summary>A template's own description with the choices written in, to change before building it. Its meshes and textures are found by the names it has.</summary>
        public JsonObject TemplateSpec( string id, EffectTemplates.Options options ) => Run( () => VfxEditor.Automation.Wire.Success( new JsonObject { ["spec"] = EffectTemplates.Make( EffectTemplates.Find( id ), options ) } ) );

        /// <summary>Makes an effect from a template and opens it. Without a name it gets the template's, numbered when that is taken.</summary>
        public JsonObject MakeTemplate( string id, EffectTemplates.Options options ) => Run( () => {
            var template = EffectTemplates.Find( id );
            var name = options.Name is { Length: > 0 } ? options.Name : template.Id;
            if( options.Name is not { Length: > 0 } ) for( var n = 2; SkillReplace.Resolve( $"vfx/custom/{name}/{name}.avfx" ) != null || SkillReplace.Resolve( $"vfx/custom/{name}/0.atex" ) != null; n++ ) name = $"{template.Id}_{n}";
            var made = BuildSpec( EffectTemplates.Make( template, options with { Name = name } ), EffectTemplates.Folder, name );
            made["data"]!["name"] = name;
            return made;
        } );
    }
}
