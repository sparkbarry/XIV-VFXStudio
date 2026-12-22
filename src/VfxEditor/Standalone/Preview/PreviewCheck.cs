using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using SharpDX.Direct3D11;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>Checks and timings of the preview with the real renderer. They need no game files.</summary>
    public static class PreviewCheck {
        /// <summary>The preview may be this far off what was measured in the game, on each channel (0-255).</summary>
        public const float Tolerance = 10;

        private static AvfxRuntime Empty() {
            const string path = "default_vfx.avfx";
            var file = ( AvfxFile )FormatRegistry.Parse( File.ReadAllBytes( Path.Combine( Plugin.RootLocation, "Files", path ) ), path, false );
            return new AvfxRuntime( file ); // never stepped: only the particles put into it are drawn
        }

        private static ParticleState Square( Vector3 at, float size, Vector4 color, bool soft = false ) => new() {
            Kind = soft ? Enums.ParticleType.Windmill : Enums.ParticleType.Quad, Base = Enums.RotationDirectionBase.Z, Mode = Enums.DrawMode.Blend,
            Position = at, Size = new( size ), World = Matrix4x4.CreateScale( size ) * Matrix4x4.CreateTranslation( at ), Color = color,
        };

        private static PreviewRenderer Bare( Device device ) => new( device ) { ShowGrid = false, ShowGround = false, GroundOccludes = false, ShowCharacters = false, Background = new( 0, 0, 0, 1 ), Seconds = 0 };

        /// <summary>Straight from the front, so that places in the picture are easy to find.</summary>
        private static OrbitCamera Front( float distance ) => new() { Target = Vector3.Zero, Yaw = 0, Pitch = 0, Distance = distance };

        /// <summary>Colours of the file, as the preview shows them (0-255).</summary>
        public static Vector3[] Shown( Device device, GameLook look, IReadOnlyList<Vector3> colours ) {
            using var renderer = Bare( device );
            renderer.Look = look;
            renderer.Resize( 640, 480 );
            const int columns = 6;
            Vector3 Place( int i ) => new( i % columns - ( columns - 1 ) / 2f, 1.5f - i / columns, 0 );
            var runtime = Empty();
            for( var i = 0; i < colours.Count; i++ ) runtime.Particles.Add( Square( Place( i ), 0.8f, new( colours[i], 1 ) ) );
            var camera = Front( 8 );
            renderer.Render( runtime, camera );
            var picture = FrameCapture.ReadRgba( device, renderer.OutputTexture, out var width, out var height );
            var viewProjection = camera.View * camera.Projection( width / ( float )height );
            return [.. colours.Select( ( _, i ) => {
                var at = Vector4.Transform( new Vector4( Place( i ), 1 ), viewProjection );
                int x = ( int )( ( at.X / at.W + 1 ) / 2 * width ), y = ( int )( ( 1 - at.Y / at.W ) / 2 * height ), o = ( y * width + x ) * 4;
                return new Vector3( picture[o], picture[o + 1], picture[o + 2] );
            } )];
        }

        private static float Worst( Vector3 a, Vector3 b ) { var d = Vector3.Abs( a - b ); return MathF.Max( d.X, MathF.Max( d.Y, d.Z ) ); }

        /// <summary>Every check, one line each to <paramref name="say"/>; how many failed.</summary>
        public static int Run( Device device, Action<string> say ) {
            var wrong = 0;
            void Report( bool good, string text ) { if( !good ) wrong++; say( $"{( good ? "PASS" : "FAIL" )}  {text}" ); }
            static string Text( Vector3 v ) => $"({v.X:0.##}, {v.Y:0.##}, {v.Z:0.##})";

            Report( GameLook.All.Any( l => l.Id == "night" ), $"measured lights: {string.Join( ", ", GameLook.All.Select( l => l.Id ) )}" );
            foreach( var look in GameLook.All ) {
                var shown = Shown( device, look, [.. look.Samples.Select( s => s.File )] );
                for( var i = 0; i < shown.Length; i++ ) {
                    var (sample, off) = (look.Samples[i], Worst( shown[i], look.Samples[i].Game ));
                    Report( off <= Tolerance, $"{look.Id} {Text( sample.File )}: game {Text( sample.Game )}, preview {Text( shown[i] )}, off by {off:0}" );
                }
            }

            Vector3[] plain = [new( 0.2f ), new( 0.5f, 0.3f, 0.1f ), new( 0.7f, 0, 0 )];
            var untouched = Shown( device, null, plain );
            Report( plain.Zip( untouched ).All( p => Worst( p.First * 255, p.Second ) <= 1.01f ), "switched off: colours stay as they are in the file" );

            // The scene behind the effects is not what was measured, and must look the same either way
            var most = 0;
            foreach( var background in new Vector4[] { new( 0.11f, 0.115f, 0.13f, 1 ), new( 0.35f, 0.35f, 0.37f, 1 ), new( 0, 0, 0, 1 ), new( 0.45f, 0.62f, 0.85f, 1 ), new( 1, 1, 1, 1 ) } ) {
                using var renderer = Bare( device );
                (renderer.Background, renderer.ShowGround) = (background, true);
                renderer.Resize( 320, 240 );
                byte[] Picture( GameLook look ) {
                    renderer.Look = look;
                    renderer.Render( Empty(), new OrbitCamera() );
                    return FrameCapture.ReadRgba( device, renderer.OutputTexture, out _, out _ );
                }
                most = Math.Max( most, Picture( null ).Zip( Picture( GameLook.Default ) ).Max( p => Math.Abs( p.First - p.Second ) ) );
            }
            Report( most <= 2, $"the scene behind effects stays as it was (off by at most {most})" );

            {
                // A split view: each picture keeps its own size and contents while another is drawn
                using var renderer = Bare( device );
                renderer.ShowGround = renderer.ShowGrid = true;
                using var one = new PreviewRenderer.Targets();
                using var two = new PreviewRenderer.Targets();
                byte[] Read() => FrameCapture.ReadRgba( device, renderer.OutputTexture, out _, out _ );
                byte[] Draw( PreviewRenderer.Targets into, int width, int height, OrbitCamera from ) {
                    renderer.Use( into );
                    renderer.Resize( width, height );
                    renderer.Render( Empty(), from );
                    return Read();
                }
                var (first, second) = (Draw( one, 320, 240, new OrbitCamera() ), Draw( two, 200, 100, new OrbitCamera { Yaw = 0, Pitch = 1.5f, Orthographic = true } ));
                renderer.Use( one );
                var kept = first.SequenceEqual( Read() ) && (renderer.Width, renderer.Height) == (320, 240);
                Report( kept && second.Length == 200 * 100 * 4 && Draw( one, 320, 240, new OrbitCamera() ).SequenceEqual( first ), "split view: a picture stays as it was while another is drawn" );
                renderer.Use( new() );
            }

            foreach( var (good, text) in QualityChecks() ) Report( good, text );
            return wrong;
        }

        /// <summary>The automatic quality against a made-up graphics card, whose time goes with the number of pixels.</summary>
        private static IEnumerable<(bool, string)> QualityChecks() {
            static (PreviewQuality Quality, int Changes) Play( int frames, Func<int, double> full, bool automatic = true ) {
                var quality = new PreviewQuality { Automatic = automatic };
                var changes = 0;
                for( var i = 0; i < frames; i++ ) {
                    var before = quality.Scale;
                    quality.Add( full( i ) * before * before );
                    if( quality.Scale != before ) changes++;
                }
                return (quality, changes);
            }
            yield return (Play( 600, _ => 5 ) is { Quality.Scale: 1, Changes: 0 }, "quality: a fast card always draws at full size");
            yield return (Play( 600, i => i % 60 == 0 ? 40 : 5 ).Changes == 0, "quality: single slow frames change nothing");
            yield return (Play( 600, _ => 18 ) is { Quality.Scale: 0.75f, Changes: 1 }, "quality: a little too slow goes down one step and stays");
            yield return (Play( 600, _ => 60 ) is { Quality.Scale: 0.5f, Changes: 2 }, "quality: much too slow goes down to half size");
            yield return (Play( 1200, i => i < 300 ? 60 : 4 ).Quality.Scale == 1, "quality: back at full size once the heavy part is over");
            yield return (Play( 600, _ => 60, automatic: false ).Changes == 0, "quality: switched off, always full size");
            var looped = Play( 18000, i => i % 300 < 150 ? 30 : 3 ).Changes; // ten minutes of a loop, heavy half of the time
            yield return (looped <= 24, $"quality: a loop that is heavy now and then does not keep switching ({looped} changes in 60 loops)");
        }

        public sealed record Timing( string What, int Width, int Height, float Scale, double GpuMedian, double GpuWorst, double CpuMedian );

        public static string Adapter( Device device ) {
            using var dxgi = device.QueryInterface<SharpDX.DXGI.Device>();
            using var adapter = dxgi.Adapter;
            return adapter.Description.Description.TrimEnd( '\0' );
        }

        /// <summary>How long pictures take at every quality: of made-up piles of soft particles, or of an effect at its busiest.</summary>
        public static IEnumerable<Timing> Bench( Device device, IReadOnlyList<(string Name, AvfxFile File)> effects, int frames ) {
            var scenes = new List<(string Name, AvfxRuntime Runtime, OrbitCamera Camera)>();
            foreach( var (name, file) in effects ) {
                var (runtime, most, at) = (new AvfxRuntime( file ), 0, 0);
                for( var i = 1; i <= 300; i++ ) { runtime.Step(); if( runtime.Particles.Count > most ) (most, at) = (runtime.Particles.Count, i); }
                runtime.Reset();
                while( runtime.Time < at ) runtime.Step();
                scenes.Add( ($"{name} (frame {at}, {most} particles)", runtime, new OrbitCamera()) );
            }
            if( effects.Count == 0 ) foreach( var count in new[] { 100, 400, 1500 } ) {
                var (runtime, random) = (Empty(), new Random( 1 ));
                float Any( float reach ) => ( random.NextSingle() * 2 - 1 ) * reach;
                for( var i = 0; i < count; i++ ) runtime.Particles.Add( Square( new( Any( 2 ), Any( 1.2f ), Any( 2 ) ), 1, new( 1, 0.5f, 0.2f, 0.1f ), soft: true ) );
                scenes.Add( ($"{count} soft particles of 1 m", runtime, Front( 6 )) );
            }
            using var renderer = Bare( device );
            using var timer = new GpuTimer( device );
            static double Median( List<double> values ) { values.Sort(); return values.Count == 0 ? 0 : values[values.Count / 2]; }
            foreach( var (name, runtime, camera) in scenes ) foreach( var (width, height) in new[] { (1280, 720), (1920, 1080) } ) foreach( var scale in PreviewQuality.Scales ) {
                renderer.Resize( ( int )( width * scale ), ( int )( height * scale ) );
                List<double> gpu = [], cpu = [];
                for( var i = 0; i < frames + 3; i++ ) {
                    var started = Stopwatch.GetTimestamp();
                    timer.Begin();
                    renderer.Render( runtime, camera );
                    timer.End();
                    var worked = Stopwatch.GetElapsedTime( started ).TotalMilliseconds;
                    device.ImmediateContext.Flush();
                    var drawn = timer.Read( wait: true );
                    if( i < 3 ) continue; // the first ones prepare things
                    cpu.Add( worked );
                    if( drawn is { } ms ) gpu.Add( ms );
                }
                var worst = gpu.Count == 0 ? 0 : gpu.Max();
                yield return new( name, width, height, scale, Median( gpu ), worst, Median( cpu ) );
            }
        }
    }
}
