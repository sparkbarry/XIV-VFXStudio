using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.AvfxFormat;
using VfxEditor.Formats.AvfxFormat.Curve;
using VfxEditor.Standalone.Preview;
using VFXEditor.Formats.AvfxFormat.Curve;
using static VfxEditor.AvfxFormat.Enums;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Makes a whole effect larger, longer or another colour, whatever it is made of. Changes the file as it stands, without undo: for a
    /// copy that nobody has open.
    /// </summary>
    public sealed class EffectAdjust( AvfxFile file ) {
        private readonly AvfxMain Main = file.Main;
        public readonly List<string> Warnings = [];

        // ===== Colour =====

        /// <summary>
        /// The colours an effect is made of: its strongest hue, and the strongest of those clearly different from it. An effect without
        /// any hue is white, and takes a colour by being multiplied with it.
        /// </summary>
        public sealed record Palette( Vector3 Main, Vector3? Accent, bool Tints ) {
            private static Vector3 Limit( Vector3 hsv ) => hsv with { Z = MathF.Min( 1, hsv.Z ) };

            /// <summary>What a colour becomes when the main and the second colour are changed; null leaves one as it is.</summary>
            public Func<Vector3, Vector3> Change( Vector3? main, Vector3? accent ) {
                var from = new List<(Vector3 Hsv, Vector3? To)> { (Limit( ToHsv( Main ) ), main is { } m ? ToHsv( m ) : null) };
                if( Accent is { } second ) from.Add( (Limit( ToHsv( second ) ), accent is { } a ? ToHsv( a ) : null) );
                return c => {
                    var hsv = ToHsv( c );
                    if( hsv.Y < Grey || hsv.Z <= 0 ) return c; // white, grey and black stay
                    var (own, next) = from.MinBy( f => Apart( f.Hsv.X, hsv.X ) );
                    if( next is not { } to ) return c;
                    return FromHsv( new( to.X + hsv.X - own.X, Math.Clamp( hsv.Y * to.Y / own.Y, 0, 1 ), hsv.Z * to.Z / own.Z ) );
                };
            }
        }

        private const float Grey = 0.08f;
        private const float Different = 40; // degrees between two hues that count as two colours

        /// <summary>Hue in degrees, saturation, and value, which may be over 1.</summary>
        public static Vector3 ToHsv( Vector3 c ) {
            float max = MathF.Max( c.X, MathF.Max( c.Y, c.Z ) ), range = max - MathF.Max( 0, MathF.Min( c.X, MathF.Min( c.Y, c.Z ) ) );
            if( max <= 0 || range < 1e-6f ) return new( 0, 0, MathF.Max( 0, max ) );
            var hue = max == c.X ? ( c.Y - c.Z ) / range : max == c.Y ? 2 + ( c.Z - c.X ) / range : 4 + ( c.X - c.Y ) / range;
            return new( ( hue * 60 + 360 ) % 360, range / max, max );
        }

        internal static Vector3 FromHsv( Vector3 hsv ) {
            float h = ( hsv.X % 360 + 360 ) % 360 / 60, range = hsv.Y * hsv.Z, x = range * ( 1 - MathF.Abs( h % 2 - 1 ) ), low = hsv.Z - range;
            var v = ( int )h switch { 0 => new Vector3( range, x, 0 ), 1 => new( x, range, 0 ), 2 => new( 0, range, x ), 3 => new( 0, x, range ), 4 => new( x, 0, range ), _ => new( range, 0, x ) };
            return v + new Vector3( low );
        }

        private static float Apart( float a, float b ) => MathF.Abs( ( a - b + 540 ) % 360 - 180 );

        /// <summary>A place in the file that holds a colour, and how much it counts.</summary>
        private sealed record Spot( Func<Vector3> Get, Action<Vector3> Set, float Weight );

        private static IEnumerable<AvfxBase> Parts( AvfxBase part ) {
            foreach( var child in EffectBatch.Children( part ).Where( c => c is not AvfxNode ) ) {
                yield return child;
                foreach( var inner in Parts( child ) ) yield return inner;
            }
        }

        /// <summary>Everything a node is made of; the UV sets of a particle too.</summary>
        private static IEnumerable<AvfxBase> PartsOf( AvfxNode node ) => node is AvfxParticle p ? Parts( node ).Concat( p.UvSets.SelectMany( Parts ) ) : Parts( node );

        private IEnumerable<AvfxNode> Moving => Main.Emitters.Cast<AvfxNode>().Concat( Main.Particles ).Concat( Main.Effectors ).Concat( Main.Binders );

        private IEnumerable<Spot> Spots() {
            foreach( var curve in Moving.SelectMany( PartsOf ).OfType<AvfxCurveData>().Where( c => c.IsColor && CurveEval.Has( c ) ) )
                foreach( var key in curve.Keys ) yield return new( () => key.Data.Value, v => key.Data.Value = v, 1f / curve.Keys.Count );
            foreach( var p in Main.Particles.Where( p => p.SimpleAnimEnable.On() && p.Simple.Colors.IsAssigned() ) )
                foreach( var c in new[] { p.Simple.Colors.Color1, p.Simple.Colors.Color2, p.Simple.Colors.Color3, p.Simple.Colors.Color4 } )
                    // The file keeps these as bytes and cuts what is left over
                    yield return new( () => new( c.Value.X, c.Value.Y, c.Value.Z ), v => {
                        float Byte( float f ) => ( MathF.Round( Math.Clamp( f, 0, 1 ) * 255 ) + 0.01f ) / 255;
                        c.Value = new( Byte( v.X ), Byte( v.Y ), Byte( v.Z ), c.Value.W + 0.01f / 255 > 1 ? 1 : c.Value.W + 0.01f / 255 );
                    }, 0.25f );
            foreach( var model in Main.Models ) foreach( var v in model.Vertexes.Vertexes ) yield return new( () => new Vector3( v.Color[0], v.Color[1], v.Color[2] ) / 255, to => {
                for( var i = 0; i < 3; i++ ) v.Color[i] = Math.Clamp( ( int )MathF.Round( to[i] * 255 ), 0, 255 );
            }, 1f / model.Vertexes.Vertexes.Count );
            if( Main.RevisedValuesR.IsAssigned() && Main.RevisedValuesG.IsAssigned() && Main.RevisedValuesB.IsAssigned() )
                yield return new( () => new( Main.RevisedValuesR.Value, Main.RevisedValuesG.Value, Main.RevisedValuesB.Value ), v => (Main.RevisedValuesR.Value, Main.RevisedValuesG.Value, Main.RevisedValuesB.Value) = (v.X, v.Y, v.Z), 2 );
        }

        // The layers that give a particle its colour. The others bend, light or mirror, and their colours are directions.
        private static IEnumerable<AvfxParticleAttribute> Coloured( AvfxParticle p ) => new (AvfxParticleAttribute Layer, AvfxBool On)[] { (p.TC1, p.TC1.Enabled), (p.TC2, p.TC2.Enabled), (p.TC3, p.TC3.Enabled), (p.TC4, p.TC4.Enabled), (p.TP, p.TP.Enabled) }.Where( l => l.On.On() ).Select( l => l.Layer );

        private static IEnumerable<AvfxParticleAttribute> Bending( AvfxParticle p ) => new (AvfxParticleAttribute Layer, AvfxBool On)[] { (p.TN, p.TN.Enabled), (p.TR, p.TR.Enabled), (p.TD, p.TD.Enabled) }.Where( l => l.On.On() ).Select( l => l.Layer );

        private static IEnumerable<AvfxTexture> Used( IEnumerable<AvfxParticleAttribute> layers ) => layers.SelectMany( l => l.NodeSelects ).SelectMany( s => s switch {
            AvfxNodeSelect<AvfxTexture> one => [one.Selected], AvfxNodeSelectList<AvfxTexture> many => many.Selected, _ => ( IEnumerable<AvfxTexture> )[],
        } ).Where( t => t != null );

        public sealed record Image( int Width, int Height, byte[] Rgba );

        /// <summary>The path a texture node has, as paths are compared.</summary>
        internal static string PathOf( AvfxTexture texture ) => texture.PathTrimmed.Trim().Replace( '\\', '/' ).ToLowerInvariant();

        /// <summary>Colours of a picture as a few hundred samples, or nothing when it is grey.</summary>
        private static List<(Vector3 Colour, float Weight)> Samples( Image image ) {
            var found = new List<(Vector3 Colour, float Weight)>();
            int pixels = image.Width * image.Height, step = Math.Max( 1, pixels / 4096 ) | 1;
            float colour = 0, light = 0;
            for( var i = 0; i < pixels; i += step ) {
                var at = i * 4;
                var c = new Vector3( image.Rgba[at], image.Rgba[at + 1], image.Rgba[at + 2] ) / 255;
                var hsv = ToHsv( c );
                var alpha = image.Rgba[at + 3] / 255f;
                light += hsv.Z * alpha;
                colour += hsv.Y * hsv.Z * alpha;
                if( hsv.Y >= Grey && hsv.Z * alpha > 0.02f ) found.Add( (c, alpha) );
            }
            if( light <= 0 || colour / light < 0.1f ) return []; // compression alone tints grey a little
            var total = found.Sum( f => f.Weight );
            return [.. found.Select( f => (f.Colour, f.Weight / total) )];
        }

        /// <param name="load">Reads a texture by game path; null when it cannot.</param>
        public Palette ReadPalette( Func<string, Image> load ) {
            // How much there is of each hue, in steps of five degrees
            const int Steps = 72;
            var seen = new List<(Vector3 Hsv, float Weight)>();
            void See( Vector3 colour, float weight ) {
                var hsv = ToHsv( colour );
                if( hsv.Y >= Grey && hsv.Z > 0.02f ) seen.Add( (hsv, weight * hsv.Y * MathF.Min( 1, hsv.Z )) );
            }
            foreach( var spot in Spots() ) See( spot.Get(), spot.Weight );
            foreach( var used in Main.Particles.SelectMany( p => Used( Coloured( p ) ).Distinct() ).GroupBy( PathOf ) )
                if( used.Key.Length > 0 && load( used.Key ) is { } image ) foreach( var (colour, weight) in Samples( image ) ) See( colour, weight * used.Count() );
            if( seen.Sum( s => s.Weight ) < 1e-3f ) return new( Vector3.One, null, true );

            Vector3? Strongest( IEnumerable<(Vector3 Hsv, float Weight)> among, float least ) {
                var amount = new float[Steps];
                foreach( var (hsv, weight) in among ) amount[( int )( hsv.X / ( 360f / Steps ) ) % Steps] += weight;
                float Around( int i ) => Enumerable.Range( -3, 7 ).Sum( d => amount[( i + d + Steps ) % Steps] * ( 4 - Math.Abs( d ) ) );
                var peak = Enumerable.Range( 0, Steps ).MaxBy( Around );
                var middle = ( peak + 0.5f ) * 360 / Steps;
                var near = seen.Where( s => Apart( s.Hsv.X, middle ) < 20 ).ToList();
                var total = near.Sum( n => n.Weight );
                if( total <= 0 || total < least ) return null;
                var hue = middle + near.Sum( n => ( ( n.Hsv.X - middle + 540 ) % 360 - 180 ) * n.Weight ) / total;
                return FromHsv( new( hue, near.Sum( n => n.Hsv.Y * n.Weight ) / total, near.Sum( n => MathF.Min( 1, n.Hsv.Z ) * n.Weight ) / total ) );
            }
            var main = Strongest( seen, 0 )!.Value;
            var hue = ToHsv( main ).X;
            // A second colour is one that is there on purpose, not the edge of a gradient
            return new( main, Strongest( seen.Where( s => Apart( s.Hsv.X, hue ) > Different ), seen.Sum( s => s.Weight ) * 0.08f ), false );
        }

        /// <summary>Gives the effect other colours. Coloured textures become new ones.</summary>
        /// <param name="load">Reads a texture by game path; null when it cannot.</param>
        /// <param name="save">Keeps a changed texture made from a path and returns its new path.</param>
        public void Recolour( Palette from, Vector3? main, Vector3? accent, Func<string, Image> load, Func<string, Image, string> save ) {
            if( accent != null && from.Accent == null ) Warnings.Add( "这个特效只有一种颜色，第二颜色没有用上 / this effect has one colour only, the second was not used" );
            if( main == null && ( accent == null || from.Accent == null ) ) return;
            var change = from.Change( main, accent );
            if( from.Tints ) { TintAll( main!.Value ); return; }
            foreach( var spot in Spots() ) if( spot.Get() is var old && change( old ) is var next && next != old ) spot.Set( next );

            var bending = Main.Particles.SelectMany( p => Used( Bending( p ) ) ).Select( PathOf ).ToHashSet();
            foreach( var used in Main.Particles.SelectMany( p => Used( Coloured( p ) ) ).Distinct().GroupBy( PathOf ).Where( u => u.Key.Length > 0 ).ToList() ) {
                if( load( used.Key ) is not { } image ) { Warnings.Add( $"读不了这张贴图，颜色没有变 / could not read this texture, its colours stay: {used.Key}" ); continue; }
                if( Samples( image ).Count == 0 ) continue;
                if( bending.Contains( used.Key ) ) { Warnings.Add( $"这张贴图也用来扭曲或反光，颜色没有变 / also used to distort or reflect, its colours stay: {used.Key}" ); continue; }
                var pixels = ( byte[] )image.Rgba.Clone();
                var known = new Dictionary<int, (byte, byte, byte)>();
                var changed = false;
                for( var i = 0; i + 3 < pixels.Length; i += 4 ) {
                    var key = pixels[i] | pixels[i + 1] << 8 | pixels[i + 2] << 16;
                    if( !known.TryGetValue( key, out var next ) ) {
                        var c = Vector3.Clamp( change( new Vector3( pixels[i], pixels[i + 1], pixels[i + 2] ) / 255 ), Vector3.Zero, Vector3.One ) * 255 + new Vector3( 0.5f );
                        known[key] = next = (( byte )c.X, ( byte )c.Y, ( byte )c.Z);
                    }
                    changed |= next != (pixels[i], pixels[i + 1], pixels[i + 2]);
                    (pixels[i], pixels[i + 1], pixels[i + 2]) = next;
                }
                if( !changed ) continue;
                var path = save( used.Key, image with { Rgba = pixels } );
                foreach( var texture in used ) texture.Path.Value = path;
            }
        }

        /// <summary>Multiplies everything with a colour: where it starts, and once more what does not take its colour from there.</summary>
        private void TintAll( Vector3 by ) {
            var starts = Main.Timelines.SelectMany( t => t.Items ).Select( i => i.EmitterSelect.Selected ).Where( e => e != null ).ToHashSet();
            var alone = Main.Emitters.SelectMany( e => e.Particles.Concat( e.Emitters ) ).Where( i => i.ParentInfluenceColor.IsAssigned() && i.ParentInfluenceColor.Value == ParentInfluenceColorOptions.None )
                .Select( i => ( AvfxNode )i.ParticleSelect?.Selected ?? i.EmitterSelect?.Selected ).Where( n => n != null );
            var lights = Main.Effectors.Where( e => EffectBatch.ColorOf( e ) != null );
            foreach( var colour in starts.Concat( alone ).Concat( lights ).Distinct().Select( EffectBatch.ColorOf ) ) {
                if( CurveEval.Has( colour.RGB ) ) foreach( var key in colour.RGB.Keys ) key.Data.Value *= by;
                else {
                    colour.SetAssigned( true );
                    Give( colour.RGB, by );
                }
            }
        }

        /// <summary>Writes the effect's overall colour into its parts, for when they go into another effect.</summary>
        public void SettleColour() {
            static float Of( AvfxFloat value ) => value.IsAssigned() ? value.Value : 1;
            var all = new Vector3( Of( Main.RevisedValuesR ), Of( Main.RevisedValuesG ), Of( Main.RevisedValuesB ) );
            if( all == Vector3.One ) return;
            TintAll( all );
            foreach( var value in new[] { Main.RevisedValuesR, Main.RevisedValuesG, Main.RevisedValuesB } ) value.Value = 1;
        }

        private static void Give( AvfxCurveData curve, Vector3 value ) {
            curve.SetAssigned( true );
            curve.KeyList.SetAssigned( true );
            foreach( var behaviour in new[] { curve.PreBehavior, curve.PostBehavior } ) if( !behaviour.IsAssigned() ) {
                behaviour.Value = CurveBehavior.Const;
                behaviour.SetAssigned( true );
            }
            curve.Keys.Clear();
            curve.Keys.Add( new AvfxCurveKey( curve, KeyType.Linear, 0, value.X, value.Y, value.Z ) );
        }

        /// <summary>Makes everything shown that many times as bright: each particle and light by itself, since many ignore the colour of what creates them.</summary>
        public void Brighten( float by ) {
            if( by == 1 ) return;
            foreach( var colour in Main.Particles.Cast<AvfxNode>().Concat( Main.Effectors ).Select( EffectBatch.ColorOf ).Where( c => c != null ) ) {
                if( !colour.IsAssigned() ) colour.SetAssigned( true );
                if( CurveEval.Has( colour.Bri ) ) Times( colour.Bri, by );
                else Give( colour.Bri, new( 1, 1, by ) );
            }
        }

        // ===== Size =====

        private static void Times( AvfxCurveData curve, float by ) {
            if( CurveEval.Has( curve ) ) foreach( var key in curve.Keys ) key.Data.Value = key.Data.Value with { Z = key.Data.Value.Z * by };
        }

        private static void Times( float by, params AvfxCurveData[] curves ) {
            foreach( var curve in curves ) Times( curve, by );
        }

        private static void Times( float by, params AvfxFloat[] values ) {
            foreach( var value in values.Where( v => v.IsAssigned() ) ) value.Value *= by;
        }

        /// <param name="rest">What an axis without keys counts as.</param>
        private static void Times( AvfxCurve3Axis curve, float by, float rest ) {
            if( rest != 0 && !curve.IsAssigned() ) curve.SetAssigned( true );
            if( !curve.IsAssigned() ) return;
            var connect = curve.AxisConnectType.IsAssigned() ? curve.AxisConnectType.Value.ToString() : "";
            AvfxCurveData[] axes = [curve.X, curve.Y, curve.Z];
            for( var i = 0; i < 3; i++ ) {
                if( CurveEval.Has( axes[i] ) ) Times( axes[i], by );
                else if( rest != 0 && ( connect.Length < 3 || connect == "None" || !connect[2..].Contains( "XYZ"[i] ) ) ) Give( axes[i], new( 1, 1, rest * by ) );
            }
            Times( by, curve.RX, curve.RY, curve.RZ );
        }

        /// <summary>
        /// Makes everything as many times as large around the point it is bound to. Particles are scaled themselves, since many ignore the
        /// size of what creates them; emitters move apart but keep their scale, which would count twice where it is passed on.
        /// </summary>
        public void Resize( float by ) {
            if( by == 1 ) return;
            foreach( var e in Main.Emitters ) {
                Times( e.Position, by, 0 );
                Times( by, e.VelocityRandomX, e.VelocityRandomY, e.VelocityRandomZ, e.Gravity, e.GravityRandom );
                switch( e.GetData() ) {
                    case AvfxEmitterDataSphereModel d: Shape( d.Radius ); Times( by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataCylinderModel d: Shape( d.Radius ); Times( by, d.Length, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataConeModel d: Times( by, d.Radius, d.RadiusRandom, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataCone d: Times( by, d.InnerSize, d.InnerSizeRandom, d.OuterSize, d.OuterSizeRandom, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataModel d: Times( by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                }
                // A radius that is not given is 1
                void Shape( AvfxCurveData radius ) {
                    if( CurveEval.Has( radius ) ) Times( radius, by );
                    else Give( radius, new( 1, 1, by ) );
                }
            }
            // Points that emitters create from
            var points = Main.Emitters.Select( e => ( e.GetData() as AvfxEmitterDataModel )?.ModelSelect.Selected ).Where( m => m != null ).Distinct().ToList();
            var bursts = Main.Particles.Where( p => p.SimpleAnimEnable.On() ).Select( p => p.Simple.InjectionModelIdx.Value ).ToHashSet();
            foreach( var model in points ) {
                if( bursts.Contains( Main.Models.IndexOf( model ) ) ) Warnings.Add( $"{model.GetText()}：发射点同时用在两种地方，大小可能不准 / its points are used in two ways, sizes may be off" );
                else foreach( var point in model.AllEmitVertexes ) point.Vertex.Position.Value *= by;
            }
            foreach( var p in Main.Particles ) {
                Times( p.Scale, by, 1 );
                // Where the scale comes after the move, it moves it too
                if( p.CoordComputeOrderType.Value is not ( CoordComputeOrder.Translate_Scale_Rot or CoordComputeOrder.Rot_Translate_Scale or CoordComputeOrder.Translate_Rot_Scale ) ) Times( p.Position, by, 0 );
                Times( by, p.Gravity, p.GravityRandom );
                if( p.SimpleAnimEnable.On() ) {
                    // The burst's own area and speeds are in the particle's space, which has grown
                    var s = p.Simple;
                    if( !s.ScaleByParent.On() ) Times( by, s.ScaleXStart, s.ScaleYStart, s.ScaleXEnd, s.ScaleYEnd );
                    if( !s.BindParent.On() ) Times( by, s.CoordGraX, s.CoordGraY, s.CoordGraZ );
                    Times( by, s.LineLengthMin, s.LineLengthMax );
                }
            }
            foreach( var data in Main.Effectors.Select( e => e.GetData() ) ) switch( data ) {
                case AvfxEffectorDataPointLight d:
                    Times( d.Position, by, 0 );
                    if( CurveEval.Has( d.DistanceScale ) ) Times( d.DistanceScale, by );
                    else Give( d.DistanceScale, new( 1, 1, by ) );
                    break;
                case AvfxEffectorDataCameraQuake d: Times( by, d.RadiusIn, d.RadiusInRandom, d.RadiusOut, d.RadiusOutRandom ); break;
            }
            Times( by, Main.ClipBoxX, Main.ClipBoxY, Main.ClipBoxZ, Main.ClipBoxSizeX, Main.ClipBoxSizeY, Main.ClipBoxSizeZ );
        }

        // ===== Length =====

        /// <summary>The longest single stretch of time in the effect: a life, a curve or a timeline entry.</summary>
        public int LongestPart() {
            var lives = Main.Particles.Select( p => p.Life ).Concat( Main.Emitters.Select( e => e.Life ) ).Where( l => l.IsAssigned() && l.Value.IsAssigned() ).Select( l => ( int )MathF.Ceiling( l.Value.Value ) );
            var overriding = Main.Emitters.SelectMany( e => e.Particles.Concat( e.Emitters ) ).Where( i => i.OverrideLife.On() ).Select( i => i.OverrideLifeValue.Value );
            return Math.Max( 1, lives.Concat( overriding ).DefaultIfEmpty( 0 ).Max() );
        }

        /// <summary>The game has nothing that lives longer than 600 frames, so an effect with long lives stretches less.</summary>
        public float Longest => Math.Clamp( MathF.Floor( 5900f / LongestPart() ) / 10, 1, EffectTemplates.LongestLength );

        /// <summary>Plays everything as many times as long: slower, not more of it.</summary>
        public void Stretch( float by ) {
            if( by == 1 ) return;
            int Time( float t, int least = 0 ) => Math.Clamp( ( int )MathF.Round( t * by, MidpointRounding.AwayFromZero ), least, short.MaxValue );
            void Frames( params AvfxInt[] values ) {
                foreach( var value in values.Where( v => v.IsAssigned() && v.Value > 0 ) ) value.Value = Time( value.Value, 1 );
            }
            void Lives( AvfxLife life ) {
                if( !life.IsAssigned() || !life.Enabled || life.Value.Value <= 0 ) return; // -1 is forever
                life.Value.Value = MathF.Max( 1, MathF.Round( life.Value.Value * by ) );
                if( life.ValRandom.IsAssigned() ) life.ValRandom.Value *= by;
            }

            foreach( var curve in Moving.SelectMany( PartsOf ).OfType<AvfxCurveData>().Where( CurveEval.Has ).ToList() ) {
                var keys = curve.Keys.Select( k => (Key: k, Old: k.Time.Value) ).ToList();
                foreach( var (key, old) in keys ) key.Time.Value = old <= 0 ? old : Time( old );
                // Keys that were apart and now share a frame: the later one counts. Two that shared one before are a jump and stay.
                var last = keys.GroupBy( k => k.Key.Time.Value ).ToDictionary( g => g.Key, g => g.Max( k => k.Old ) );
                curve.Keys.RemoveAll( k => keys.First( x => x.Key == k ).Old < last[k.Time.Value] );
            }

            foreach( var e in Main.Emitters ) {
                Lives( e.Life );
                Frames( e.LoopStart, e.LoopEnd );
                if( !CurveEval.Has( e.CreateInterval ) ) Give( e.CreateInterval, new( 1, 1, 1 ) ); // every frame unless it says otherwise
                foreach( var key in e.CreateInterval.Keys ) if( key.Data.Value.Z > 0 ) key.Data.Value = key.Data.Value with { Z = MathF.Max( 1, MathF.Round( key.Data.Value.Z * by ) ) };
                Times( by, e.CreateIntervalRandom );
                Times( 1 / by, e.VelocityRandomX, e.VelocityRandomY, e.VelocityRandomZ );
                Times( 1 / ( by * by ), e.Gravity, e.GravityRandom );
                switch( e.GetData() ) {
                    case AvfxEmitterDataSphereModel d: Times( 1 / by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataCylinderModel d: Times( 1 / by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataConeModel d: Times( 1 / by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataCone d: Times( 1 / by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                    case AvfxEmitterDataModel d: Times( 1 / by, d.InjectionSpeed, d.InjectionSpeedRandom ); break;
                }
                foreach( var item in e.Particles.Concat( e.Emitters ) ) Frames( item.OverrideLifeValue, item.OverrideLifeRandom, item.GenerateDelay, item.StartFrame );
            }
            foreach( var p in Main.Particles ) {
                Lives( p.Life );
                Frames( p.LoopStart, p.LoopEnd );
                Times( 1 / ( by * by ), p.Gravity, p.GravityRandom );
                if( !p.SimpleAnimEnable.On() ) continue;
                var s = p.Simple;
                Frames( s.CreateIntervalVal, s.CreateIntervalRandom, s.CreateIntervalLife, s.CrLR, s.UvInterval );
                Times( 1 / by, s.VelMin, s.VelMax, s.RotXVel, s.RotYVel, s.RotZVel, s.RotXAdd, s.RotYAdd, s.RotZAdd );
                Times( 1 / ( by * by ), s.CoordGraX, s.CoordGraY, s.CoordGraZ );
                // Speed is multiplied by these ten times a frame; over more frames each has to take less
                foreach( var damping in new[] { s.CoordAccuracyX, s.CoordAccuracyY, s.CoordAccuracyZ }.Where( d => d.IsAssigned() && d.Value > 0 ) ) damping.Value = MathF.Pow( damping.Value, 1 / by );
                foreach( var frame in new[] { s.Frames.Frame1, s.Frames.Frame2, s.Frames.Frame3, s.Frames.Frame4 } ) if( frame.Value > 0 ) frame.Value = Time( frame.Value );
            }
            foreach( var effector in Main.Effectors ) Frames( effector.LoopPointStart, effector.LoopPointEnd );
            foreach( var binder in Main.Binders ) {
                Frames( binder.Life );
                foreach( var end in new[] { binder.PropStart, binder.Prop1, binder.Prop2, binder.PropGoal } ) {
                    Frames( end.GenerateDelay );
                    if( end.RingProgressTime.Value > 1 ) Frames( end.RingProgressTime );
                }
            }
            foreach( var timeline in Main.Timelines ) {
                Frames( timeline.LoopStart, timeline.LoopEnd );
                foreach( var item in timeline.Items ) {
                    Frames( item.StartTime, item.EndTime );
                    if( item.EndTime.Value > 0 && item.EndTime.Value <= item.StartTime.Value ) item.EndTime.Value = item.StartTime.Value + 1;
                }
                foreach( var clip in timeline.Clips ) if( clip.Type.Value == ClipType.Kill && clip.RawInts.Value.X > 0 ) clip.RawInts.Value = clip.RawInts.Value with { X = Time( clip.RawInts.Value.X, 1 ) }; // fading out
            }
            foreach( var item in Main.Schedulers.SelectMany( s => s.Items.Concat( s.Triggers ) ) ) Frames( item.StartTime );
            if( Main.Emitters.Any( e => e.Sound.IsAssigned() && e.Sound.Value.Trim( '\0', ' ' ).Length > 0 ) ) Warnings.Add( "声音的长短没有变 / sounds keep their length" );
        }
    }
}
