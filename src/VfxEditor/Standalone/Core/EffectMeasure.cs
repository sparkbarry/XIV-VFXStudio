using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// An effect in numbers, from playing it once in the preview: how long it is, how large, which colours, and the same for each particle.
    /// Two of them say what a change did, which a picture alone leaves to guessing.
    /// </summary>
    public sealed class EffectMeasure {
        public sealed class Part {
            public int Index;
            public string Name, Kind;
            /// <summary>The first and last frame it can be seen at; -1 when it never can.</summary>
            public int First = -1, Last = -1;
            /// <summary>How many there were at once at most, and how many altogether.</summary>
            public int Most, Total;
            /// <summary>Its usual colour with brightness and opacity left out, and how strong it is with them (1 is a plain white one).</summary>
            public Vector3 Colour;
            public float Strength;
            /// <summary>Metres a second it moves and degrees a second it turns while it can be seen; metres across of the largest one.</summary>
            public float Speed, Turn, Size;
            /// <summary>Metres a second it goes up, less than 0 when it falls.</summary>
            public float Climb;
            /// <summary>The middle height, over all the time it can be seen.</summary>
            public float Height;
            public bool Seen => First >= 0;

            internal double Weight, HeightSum, SpeedSum, ClimbSum, TurnSum, Moved;
            internal Vector3 ColourSum;
            internal double StrengthSum;
            internal int States;
        }

        /// <summary>Frames until the last of it is gone. For an effect that goes on by itself, as far as it was played.</summary>
        public int Frames;
        /// <summary>The first frame there is something to see; -1 when there never is.</summary>
        public int First = -1;
        public bool Ends;
        public int Most;
        /// <summary>The space it takes up, without what is almost invisible.</summary>
        public Vector3 Low = new( float.MaxValue ), High = new( float.MinValue );
        public readonly List<Part> Parts = [];
        public Vector3 Main;
        public Vector3? Accent;

        public bool Visible => First >= 0;
        public float Seconds => Frames / 30f;
        /// <summary>Metres across, along its longest side.</summary>
        public float Size => Visible ? MathF.Max( High.X - Low.X, MathF.Max( High.Y - Low.Y, High.Z - Low.Z ) ) : 0;
        public Vector3 Middle => Visible ? ( Low + High ) / 2 : new( 0, 1, 0 );

        /// <summary>An effect that goes on by itself is watched for this long, unless something in it takes longer.</summary>
        private const int Watched = 300, Longest = 1800;

        /// <param name="load">Reads a texture by game path, for the colours.</param>
        public static EffectMeasure Of( AvfxFile file, Func<string, EffectAdjust.Image> load, float targetDistance = 6 ) {
            var measure = new EffectMeasure();
            var main = file.Main;
            var adjust = new EffectAdjust( file );
            var parts = main.Particles.Select( ( p, i ) => new Part { Index = i, Name = p.GetText(), Kind = AvfxRuntime.KindOf( p ).ToString() } ).ToList();
            measure.Parts.AddRange( parts );
            var numbers = main.Particles.Select( ( p, i ) => (p, i) ).ToDictionary( p => p.p, p => p.i );
            var boxes = main.Models.Select( m => m.Vertexes.Vertexes.Count == 0 ? (Vector3.Zero, Vector3.Zero) : (
                m.Vertexes.Vertexes.Aggregate( new Vector3( float.MaxValue ), ( low, v ) => Vector3.Min( low, new( v.Position.X, v.Position.Y, v.Position.Z ) ) ),
                m.Vertexes.Vertexes.Aggregate( new Vector3( float.MinValue ), ( high, v ) => Vector3.Max( high, new( v.Position.X, v.Position.Y, v.Position.Z ) ) )) ).ToList();

            var runtime = new AvfxRuntime( file );
            runtime.Scene.TargetDistance = targetDistance;
            var before = new Dictionary<ParticleState, (Vector3 Place, Vector3 Along)>( ReferenceEqualityComparer.Instance as IEqualityComparer<ParticleState> );
            var counted = new HashSet<ParticleState>( ReferenceEqualityComparer.Instance as IEqualityComparer<ParticleState> );
            var limit = Math.Clamp( Math.Max( Watched, adjust.LongestPart() + main.Timelines.SelectMany( t => t.Items ).Select( i => ( int )i.StartTime.Value ).DefaultIfEmpty( 0 ).Max() + 60 ), Watched, Longest );
            while( !runtime.Finished && runtime.Time < limit ) {
                runtime.Step();
                var frame = ( int )runtime.Time - 1;
                var now = new int[parts.Count];
                var there = new Dictionary<ParticleState, (Vector3, Vector3)>( ReferenceEqualityComparer.Instance as IEqualityComparer<ParticleState> );
                foreach( var p in runtime.Particles ) {
                    if( !numbers.TryGetValue( p.Node, out var index ) ) continue;
                    var part = parts[index];
                    var (low, high, sparks, tint) = Extent( p, boxes );
                    var light = new Vector3( p.Color.X, p.Color.Y, p.Color.Z ) * new Vector3( tint.X, tint.Y, tint.Z );
                    var strength = MathF.Max( light.X, MathF.Max( light.Y, light.Z ) ) * MathF.Min( 1, p.Color.W ) * tint.W;
                    var along = Along( p.World );
                    there[p] = (p.Position, along);
                    if( strength < 0.02f || sparks == 0 || high.X < low.X || ( high - low ).Length() < 1e-4f ) continue;

                    now[index] += sparks;
                    if( part.First < 0 ) part.First = frame;
                    part.Last = frame;
                    if( counted.Add( p ) ) part.Total += sparks; // many are born invisible and fade in
                    if( before.TryGetValue( p, out var was ) ) {
                        part.SpeedSum += ( p.Position - was.Place ).Length() * 30;
                        part.ClimbSum += ( p.Position.Y - was.Place.Y ) * 30;
                        part.TurnSum += MathF.Acos( Math.Clamp( Vector3.Dot( along, was.Along ), -1, 1 ) ) * 180 / MathF.PI * 30;
                        part.Moved++;
                    }
                    part.Weight += strength;
                    part.ColourSum += light / MathF.Max( light.X, MathF.Max( light.Y, light.Z ) ) * strength;
                    part.StrengthSum += strength;
                    part.States++;
                    part.HeightSum += ( low.Y + high.Y ) / 2 * strength;
                    part.Size = MathF.Max( part.Size, MathF.Max( high.X - low.X, MathF.Max( high.Y - low.Y, high.Z - low.Z ) ) );
                    if( measure.First < 0 ) measure.First = frame;
                    measure.Frames = frame + 1;
                    if( strength < 0.1f ) continue;
                    measure.Low = Vector3.Min( measure.Low, low );
                    measure.High = Vector3.Max( measure.High, high );
                }
                for( var i = 0; i < now.Length; i++ ) parts[i].Most = Math.Max( parts[i].Most, now[i] );
                measure.Most = Math.Max( measure.Most, now.Sum() );
                before = there;
            }
            measure.Ends = runtime.Finished;
            if( measure.Visible && measure.High.X < measure.Low.X ) (measure.Low, measure.High) = (new( -1, 0, -1 ), new( 1, 2, 1 )); // only faint things
            foreach( var part in parts.Where( p => p.Weight > 0 ) ) {
                part.Colour = part.ColourSum / ( float )part.Weight;
                part.Strength = ( float )( part.StrengthSum / part.States );
                part.Height = ( float )( part.HeightSum / part.Weight );
                if( part.Moved > 0 ) (part.Speed, part.Climb, part.Turn) = (( float )( part.SpeedSum / part.Moved ), ( float )( part.ClimbSum / part.Moved ), ( float )( part.TurnSum / part.Moved ));
            }
            var palette = adjust.ReadPalette( load );
            (measure.Main, measure.Accent) = (palette.Main, palette.Accent);
            return measure;
        }

        /// <summary>One fixed direction of the particle, to see it turn by.</summary>
        private static Vector3 Along( Matrix4x4 world ) {
            var along = Vector3.TransformNormal( new( 1, 0.3f, 0.2f ), world );
            return along.LengthSquared() > 1e-12f ? Vector3.Normalize( along ) : Vector3.UnitX;
        }

        /// <summary>The space a particle takes up. A burst counts its sparks, and has their colour.</summary>
        private static (Vector3 Low, Vector3 High, int Count, Vector4 Tint) Extent( ParticleState p, List<(Vector3 Low, Vector3 High)> boxes ) {
            Vector3 low = new( float.MaxValue ), high = new( float.MinValue );
            void Take( Vector3 at, float around ) => (low, high) = (Vector3.Min( low, at - new Vector3( around ) ), Vector3.Max( high, at + new Vector3( around ) ));
            if( p.Simple != null ) {
                var (count, tint) = (0, Vector4.Zero);
                foreach( var spark in p.Simple.Sparks.Where( s => s.Live ) ) {
                    var colour = p.Simple.Color( spark.Age );
                    if( colour.W < 0.02f ) continue;
                    Take( p.Simple.WorldPosition( spark, p.World ), spark.Size.Length() / 2 );
                    tint += colour;
                    count++;
                }
                return (low, high, count, count > 0 ? tint / count : tint);
            }
            if( p.ModelIndex >= 0 && p.ModelIndex < boxes.Count ) {
                var box = boxes[p.ModelIndex];
                var turned = p.IsBillboard; // to the camera, wherever that is
                if( turned && Matrix4x4.Decompose( p.World, out var scale, out _, out var place ) ) Take( place, ( Vector3.Max( Vector3.Abs( box.Low ), Vector3.Abs( box.High ) ) * Vector3.Abs( scale ) ) is var reach ? MathF.Max( reach.X, reach.Y ) : 0 );
                else for( var corner = 0; corner < 8; corner++ ) Take( Vector3.Transform( new( ( corner & 1 ) == 0 ? box.Low.X : box.High.X, ( corner & 2 ) == 0 ? box.Low.Y : box.High.Y, ( corner & 4 ) == 0 ? box.Low.Z : box.High.Z ), p.World ), 0 );
                return (low, high, 1, Vector4.One);
            }
            Take( p.Position, MathF.Max( p.Size.Length() / 2, 0.01f ) );
            if( p.ConnectTo is { } end ) Take( end, 0.05f );
            else if( p.Kind is Enums.ParticleType.Line or Enums.ParticleType.Laser ) Take( p.Position + p.Axis * p.Length, 0.05f );
            return (low, high, 1, Vector4.One);
        }

        // ===== Two of them =====

        /// <summary>How far apart two hues are, in degrees.</summary>
        public static float HueApart( Vector3 a, Vector3 b ) => MathF.Abs( ( EffectAdjust.ToHsv( a ).X - EffectAdjust.ToHsv( b ).X + 540 ) % 360 - 180 );

        public static string Hex( Vector3 colour ) {
            var most = MathF.Max( 1, MathF.Max( colour.X, MathF.Max( colour.Y, colour.Z ) ) );
            int Byte( float v ) => ( int )MathF.Round( Math.Clamp( v / most, 0, 1 ) * 255 );
            return $"#{Byte( colour.X ):x2}{Byte( colour.Y ):x2}{Byte( colour.Z ):x2}";
        }

        /// <summary>A colour in a word or two, which a number does not give.</summary>
        public static string NameOf( Vector3 colour ) {
            var (h, s, v) = EffectAdjust.ToHsv( colour ) is var hsv ? (hsv.X, hsv.Y, hsv.Z) : default;
            if( v < 0.06f ) return "黑 black";
            if( s < 0.12f ) return v > 0.75f ? "白 white" : "灰 grey";
            return h switch { < 12 or >= 345 => "红 red", < 40 => "橙 orange", < 68 => "黄/金 yellow, gold", < 90 => "黄绿 lime", < 160 => "绿 green", < 185 => "青 cyan", < 212 => "冰蓝/天蓝 ice blue, sky blue", < 250 => "蓝 blue", < 292 => "紫 purple", < 325 => "洋红 magenta", _ => "粉 pink" };
        }
    }
}
