using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// What the game does to an effect's colours before they are on the screen, for one kind of light: middle tones get
    /// brighter, about 0.5 is already white, and pure colours get paler. Fitted to colours measured in the game
    /// (tools/preview-color); a light can be chosen once its file is in Files/game-look.
    /// </summary>
    public sealed class GameLook {
        /// <summary>The kinds of light the preview is meant to have, measured or not.</summary>
        public static readonly (string Id, string Title)[] Lights = [("night", "夜晚¦Night"), ("day", "白天¦Day"), ("indoor", "室内¦Indoors")];

        /// <summary>A colour as the file has it (colour x brightness), and what the game showed (0-255).</summary>
        public sealed record Sample( Vector3 File, Vector3 Game );

        public string Id { get; private init; }
        public string Title { get; private init; }
        public IReadOnlyList<Sample> Samples { get; private init; }
        internal Constants Shader { get; private init; }

        private static readonly Lazy<IReadOnlyList<GameLook>> Loaded = new( Load );
        /// <summary>The lights that have been measured.</summary>
        public static IReadOnlyList<GameLook> All => Loaded.Value;
        public static GameLook Default => All.FirstOrDefault();

        /// <summary>The look of that name; null (colours as they are in the file) for "off".</summary>
        public static GameLook Find( string id ) {
            if( string.IsNullOrEmpty( id ) ) return Default;
            if( id == "off" ) return null;
            return All.FirstOrDefault( l => l.Id == id ) ?? throw new ArgumentException( Lights.Any( l => l.Id == id )
                ? $"“{id}”的颜色还没有在游戏里量过 / the colours of \"{id}\" have not been measured in the game yet"
                : $"light: off, {string.Join( ", ", All.Select( l => l.Id ) )}" );
        }

        private static IReadOnlyList<GameLook> Load() {
            var folder = Path.Combine( Plugin.RootLocation, "Files", "game-look" );
            var found = new List<GameLook>();
            foreach( var (id, title) in Lights ) {
                var path = Path.Combine( folder, id + ".json" );
                if( !File.Exists( path ) ) continue;
                try { found.Add( Read( id, title, File.ReadAllText( path ) ) ); }
                catch( Exception e ) { Dalamud.Error( e, $"Game look {path}" ); }
            }
            return found;
        }

        private static GameLook Read( string id, string title, string json ) {
            using var document = JsonDocument.Parse( json );
            var root = document.RootElement;
            float Number( string name ) => root.GetProperty( name ).GetSingle();
            static Vector3 Colour( JsonElement e ) => new( e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle() );
            var curve = root.GetProperty( "curve" ).EnumerateArray().Select( v => v.GetSingle() ).ToArray();
            if( curve.Length != Steps + 1 ) throw new InvalidDataException( $"curve: {Steps + 1} values" );
            var white = Number( "white" );
            return new GameLook {
                Id = id, Title = title,
                Samples = [.. root.GetProperty( "samples" ).EnumerateArray().Select( s => new Sample( Colour( s[0] ), Colour( s[1] ) ) )],
                Shader = Constants.From( curve, white, new( Number( "knee" ), Number( "squeeze" ), Number( "leak" ), Number( "growth" ) ), Number( "power" ), Number( "blue" ) ),
            };
        }

        private const int Steps = 60, BackSteps = 63;

        [StructLayout( LayoutKind.Sequential )]
        internal unsafe struct Constants {
            public fixed float Curve[64]; // what greys turn into, in even steps from 0 to White
            public fixed float Back[64];  // the other way round, in even steps from 0 to 1
            public Vector4 Shape;         // knee, squeeze, leak, growth
            public Vector4 Rest;          // power, how much blue counts, white, 1 = on

            public static Constants From( float[] curve, float white, Vector4 shape, float power, float blue ) {
                var made = new Constants { Shape = shape, Rest = new( power, blue, white, 1 ) };
                for( var i = 0; i < curve.Length; i++ ) made.Curve[i] = curve[i];
                for( int i = 0, at = 0; i <= BackSteps; i++ ) {
                    var y = i / ( float )BackSteps;
                    while( at < Steps - 1 && curve[at + 1] < y ) at++;
                    var span = curve[at + 1] - curve[at];
                    made.Back[i] = ( at + ( span > 0 ? Math.Clamp( ( y - curve[at] ) / span, 0, 1 ) : 0 ) ) * white / Steps;
                }
                return made;
            }
        }

        /// <summary>
        /// ToGame: a colour of the file to what the game shows (the same arithmetic as tools/preview-color/fit.py).
        /// FromGame: the way back, exact for colours the game can show.
        /// </summary>
        internal const string Hlsl = @"
cbuffer Look : register(b2) { float4 Curve[16]; float4 Back[16]; float4 Shape; float4 Rest; };
float Rise(float x) { float p = saturate(x / Rest.z) * 60; uint i = min((uint)p, 59); return lerp(Curve[i / 4][i % 4], Curve[(i + 1) / 4][(i + 1) % 4], p - i); }
float Fall(float y) { float p = saturate(y) * 63; uint i = min((uint)p, 62); return lerp(Back[i / 4][i % 4], Back[(i + 1) / 4][(i + 1) % 4], p - i); }
float Level(float3 c) { return max(max(c.r, c.g), c.b * Rest.y); }
float3 ToGame(float3 c) {
    float level = Level(c), over = level > Shape.x ? Shape.x / level : 1, k = Shape.z + Shape.w * (1 - over);
    c *= pow(over, Shape.y);
    float3 z = pow(max(float3(Rise(c.r), Rise(c.g), Rise(c.b)), 1e-6), Rest.x);
    return saturate(pow(max(z * (1 - 3 * k) + (z.r + z.g + z.b) * k, 0), 1 / Rest.x));
}
float3 FromGame(float3 c) {
    float3 w = pow(max(c, 1e-6), Rest.x), x = 0;
    float over = 1;
    [unroll] for (int n = 0; n < 3; n++) { // how much was over the knee is only known once the colour is
        float k = Shape.z + Shape.w * (1 - over);
        float3 z = pow(max((w - (w.r + w.g + w.b) * k) / (1 - 3 * k), 0), 1 / Rest.x);
        x = float3(Fall(z.r), Fall(z.g), Fall(z.b));
        float level = Level(x);
        over = level > Shape.x ? pow(level / Shape.x, -1 / (1 - Shape.y)) : 1;
    }
    return x / pow(over, Shape.y);
}
";
    }
}
