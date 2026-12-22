using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Offscreen preview renders for AI clients: the same runtime and renderer as the desktop preview, driven to a
    /// given frame deterministically (reset + step), returned as PNG with simulation statistics.
    /// </summary>
    public sealed partial class EditorSession {
        public sealed class RenderRequest {
            public int Frame = 30;
            public int Width = 640;
            public int Height = 480;
            public string View = "side";       // side | front | back | top | caster | target | custom
            public float? Yaw, Pitch, Distance;
            /// <summary>The height the camera looks at, instead of the view's own.</summary>
            public float? LookAt;
            /// <summary>The place the camera looks at, instead of the view's own.</summary>
            public Vector3? Centre;
            public float TargetDistance = 6;
            public bool ShowGrid = true;
            public bool ShowActors = true;
            /// <summary>The ground, as in the preview's Surroundings: shown, hiding what is under it, and its height.</summary>
            public bool ShowGround;
            public bool GroundOccludes = true;
            public float GroundHeight;
            /// <summary>The light whose colours effects get, as measured in the game (night); "off" shows them as they are in the file.</summary>
            public string Light;
        }

        public sealed record RenderResult( JsonObject Info, byte[] Png );

        private PreviewRenderer Renderer;

        private PreviewRenderer GetRenderer() {
            if( Renderer != null ) return Renderer;
            var device = Plugin.DirectXManager?.Device ?? throw new NotSupportedException( "No D3D11 device available for offscreen rendering / 没有可用于离屏渲染的 D3D11 设备" );
            Renderer = new PreviewRenderer( device ) { Seconds = 0 };
            return Renderer;
        }

        private static OrbitCamera MakeCamera( RenderRequest r ) {
            var camera = new OrbitCamera();
            camera.Target = new Vector3( 0, 1, r.TargetDistance / 2 );
            switch( r.View ) {
                // The caster faces +Z: "front" looks at its face from +Z (closer than the target), "back" from behind.
                case "front": camera.Yaw = 0; camera.Pitch = 0.12f; camera.Distance = Math.Min( 4, r.TargetDistance * 0.7f ); camera.Target = new Vector3( 0, 1.1f, 0 ); break;
                case "back": camera.Yaw = MathF.PI; camera.Pitch = 0.2f; camera.Distance = 7; camera.Target = new Vector3( 0, 1.1f, 0 ); break;
                case "top": camera.Yaw = 0.0001f; camera.Pitch = 1.5f; camera.Distance = Math.Max( 12, r.TargetDistance * 2 ); break;
                case "caster": camera.Yaw = 1.1f; camera.Pitch = 0.25f; camera.Distance = 5; camera.Target = new Vector3( 0, 1.1f, 0 ); break;
                case "target": camera.Yaw = 1.1f; camera.Pitch = 0.25f; camera.Distance = 5; camera.Target = new Vector3( 0, 1.1f, r.TargetDistance ); break;
                default: camera.Yaw = 1.1f; camera.Pitch = 0.3f; camera.Distance = Math.Max( 10, r.TargetDistance + 4 ); break; // side
            }
            if( r.Yaw.HasValue ) camera.Yaw = r.Yaw.Value;
            if( r.Centre is { } centre ) camera.Target = centre;
            if( r.LookAt is { } height ) camera.Target = camera.Target with { Y = height };
            if( r.Pitch.HasValue ) camera.Pitch = Math.Clamp( r.Pitch.Value, -1.5f, 1.5f );
            if( r.Distance.HasValue ) camera.Distance = Math.Clamp( r.Distance.Value, 0.5f, 300 );
            return camera;
        }

        private AvfxRuntime RunTo( Document doc, int frame, float targetDistance ) {
            if( doc.File is not AvfxFile avfx ) throw new NotSupportedException( "Only .avfx documents can be previewed / 只有 .avfx 文档可以预览" );
            var runtime = new AvfxRuntime( avfx );
            runtime.Scene.TargetDistance = targetDistance;
            for( var i = 0; i < frame; i++ ) runtime.Step();
            return runtime;
        }

        private static JsonObject Stats( AvfxRuntime runtime, PreviewRenderer renderer ) => new() {
            ["frame"] = ( int )runtime.Time,
            ["emitters"] = runtime.Emitters.Count,
            ["particles"] = runtime.Particles.Count,
            ["drawn"] = renderer.DrawnParticles,
            ["underGround"] = renderer.BelowGround.Values.Sum(),
            ["notDrawn"] = new JsonObject( renderer.Skipped.Select( x => new KeyValuePair<string, JsonNode>( x.Key.ToString(), x.Value ) ) ),
            ["particleKinds"] = new JsonObject( runtime.Particles.GroupBy( p => p.Kind ).Select( g => new KeyValuePair<string, JsonNode>( g.Key.ToString(), g.Count() ) ) ),
            ["finished"] = runtime.Finished,
            ["warning"] = runtime.Warning,
        };

        private static void Validate( RenderRequest r, int maxPixels ) {
            if( r.Frame is < 0 or > 3600 ) throw new ArgumentException( "frame 0..3600" );
            if( r.Width is < 64 or > 1920 || r.Height is < 64 or > 1080 ) throw new ArgumentException( "width 64..1920, height 64..1080" );
            if( r.Width * r.Height > maxPixels ) throw new ArgumentException( $"image too large (max {maxPixels} pixels)" );
            if( r.TargetDistance is < 0.5f or > 60 ) throw new ArgumentException( "targetDistance 0.5..60" );
        }

        /// <summary>Renders one frame of an open .avfx document.</summary>
        public RenderResult RenderFrame( string id, RenderRequest request ) => On( () => { Follow(); return RenderFrameNow( id, request ); } );

        private RenderResult RenderFrameNow( string id, RenderRequest request ) {
            lock( Lock ) {
                var doc = Get( id );
                Validate( request, 1920 * 1080 );
                var renderer = GetRenderer();
                var runtime = RunTo( doc, request.Frame, request.TargetDistance );
                renderer.Look = GameLook.Find( request.Light );
                renderer.ShowGrid = request.ShowGrid;
                (renderer.ShowGround, renderer.GroundOccludes, renderer.GroundHeight) = (request.ShowGround, request.GroundOccludes, request.GroundHeight);
                renderer.ShowCharacters = request.ShowActors;
                renderer.Resize( request.Width, request.Height );
                renderer.Render( runtime, MakeCamera( request ) );
                var png = FrameCapture.CapturePng( renderer.Device, renderer.OutputTexture );
                var info = Stats( runtime, renderer );
                info["view"] = request.View;
                info["light"] = renderer.Look?.Id ?? "off";
                info["seconds"] = request.Frame / 30.0;
                info["note"] = "Approximate preview, not the game's renderer; 30 frames per second / 近似预览，非游戏渲染；每秒 30 帧";
                return new RenderResult( info, png );
            }
        }

        /// <summary>
        /// Renders several frames into one contact sheet (row-major), so a client sees the whole effect over time in
        /// a single image.
        /// </summary>
        public RenderResult RenderSequence( string id, int start, int end, int count, int cellWidth, int cellHeight, RenderRequest view ) => On( () => { Follow(); return RenderSequenceNow( id, start, end, count, cellWidth, cellHeight, view ); } );

        private RenderResult RenderSequenceNow( string id, int start, int end, int count, int cellWidth, int cellHeight, RenderRequest view ) {
            lock( Lock ) {
                var doc = Get( id );
                count = Math.Clamp( count, 1, 16 );
                if( start < 0 || end < start || end > 3600 ) throw new ArgumentException( "0 <= start <= end <= 3600" );
                view.Width = cellWidth;
                view.Height = cellHeight;
                Validate( view, 640 * 480 );
                var columns = count <= 4 ? count : count <= 9 ? 3 : 4;
                var rows = ( count + columns - 1 ) / columns;
                var sheetWidth = columns * cellWidth;
                var sheetHeight = rows * cellHeight;
                var sheet = new byte[sheetWidth * sheetHeight * 4];
                for( var i = 0; i < sheet.Length; i += 4 ) { sheet[i] = 28; sheet[i + 1] = 29; sheet[i + 2] = 33; sheet[i + 3] = 255; } // unused cells

                var renderer = GetRenderer();
                renderer.Look = GameLook.Find( view.Light );
                renderer.ShowGrid = view.ShowGrid;
                (renderer.ShowGround, renderer.GroundOccludes, renderer.GroundHeight) = (view.ShowGround, view.GroundOccludes, view.GroundHeight);
                renderer.ShowCharacters = view.ShowActors;
                renderer.Resize( cellWidth, cellHeight );
                var camera = MakeCamera( view );

                var frames = Enumerable.Range( 0, count ).Select( i => count == 1 ? start : start + ( int )MathF.Round( ( end - start ) * i / ( float )( count - 1 ) ) ).ToList();
                var runtime = RunTo( doc, 0, view.TargetDistance );
                var cells = new JsonArray();
                for( var i = 0; i < frames.Count; i++ ) {
                    while( runtime.Time < frames[i] ) runtime.Step();
                    renderer.Render( runtime, camera );
                    var rgba = FrameCapture.ReadRgba( renderer.Device, renderer.OutputTexture, out var w, out var h );
                    int cx = i % columns * cellWidth, cy = i / columns * cellHeight;
                    for( var y = 0; y < h; y++ ) {
                        Buffer.BlockCopy( rgba, y * w * 4, sheet, ( ( cy + y ) * sheetWidth + cx ) * 4, w * 4 );
                    }
                    // 1 px separator on the right and bottom edge of each cell.
                    for( var y = 0; y < h; y++ ) SetPixel( sheet, sheetWidth, cx + w - 1, cy + y, 90 );
                    for( var x = 0; x < w; x++ ) SetPixel( sheet, sheetWidth, cx + x, cy + h - 1, 90 );
                    var stats = Stats( runtime, renderer );
                    stats["cell"] = i;
                    cells.Add( stats );
                }

                var info = new JsonObject {
                    ["layout"] = $"{columns} columns x {rows} rows, row-major, cell {cellWidth}x{cellHeight}",
                    ["frames"] = new JsonArray( frames.Select( f => ( JsonNode )f ).ToArray() ),
                    ["cells"] = cells,
                    ["view"] = view.View,
                    ["note"] = "Approximate preview, not the game's renderer; 30 frames per second / 近似预览，非游戏渲染；每秒 30 帧",
                };
                return new RenderResult( info, FrameCapture.EncodePng( sheetWidth, sheetHeight, sheet ) );
            }
        }

        /// <summary>
        /// Plays a whole skill (animation and every effect on its timeline) and returns a contact sheet, or one frame when
        /// count is 1. The path is an action timeline: chara/action/….tmb.
        /// </summary>
        public RenderResult RenderSkill( string path, int start, int end, int count, RenderRequest view ) => On( () => { Follow(); return RenderSkillNow( path, start, end, count, view ); } );

        private RenderResult RenderSkillNow( string path, int start, int end, int count, RenderRequest view ) {
            lock( Lock ) {
                Validate( view, 1920 * 1080 );
                var skill = SkillTimeline.Load( path, CharacterSetup.Current.Race );
                var player = new SkillPlayer( skill, view.TargetDistance );
                if( end <= 0 ) end = ( int )skill.Length;
                count = Math.Clamp( count, 1, 16 );
                if( start < 0 || end < start || end > 3600 ) throw new ArgumentException( "0 <= start <= end <= 3600" );
                var columns = count <= 4 ? Math.Min( 2, count ) : count <= 9 ? 3 : 4;
                var rows = ( count + columns - 1 ) / columns;
                if( ( long )columns * view.Width * rows * view.Height > 4096L * 4096 ) throw new ArgumentException( "image too large" );
                var renderer = GetRenderer();
                renderer.Look = GameLook.Find( view.Light );
                renderer.ShowGrid = view.ShowGrid;
                (renderer.ShowGround, renderer.GroundOccludes, renderer.GroundHeight) = (view.ShowGround, view.GroundOccludes, view.GroundHeight);
                renderer.ShowCharacters = view.ShowActors;
                renderer.Resize( view.Width, view.Height );
                var camera = MakeCamera( view );
                var sheet = new byte[columns * view.Width * rows * view.Height * 4];
                var frames = new JsonArray();
                for( var i = 0; i < count; i++ ) {
                    var frame = count == 1 ? start : start + ( int )MathF.Round( ( end - start ) * i / ( float )( count - 1 ) );
                    while( player.Time <= frame ) player.Step();
                    renderer.Seconds = frame / 30f;
                    renderer.Render( player.Effects, player.Scene, camera );
                    renderer.Seconds = 0;
                    var rgba = FrameCapture.ReadRgba( renderer.Device, renderer.OutputTexture, out var w, out var h );
                    for( var y = 0; y < h; y++ ) Buffer.BlockCopy( rgba, y * w * 4, sheet, ( ( i / columns * h + y ) * columns + i % columns ) * w * 4, w * 4 );
                    frames.Add( new JsonObject { ["frame"] = frame, ["effects"] = player.Effects.Count, ["particles"] = player.Effects.Sum( e => e.Particles.Count ) } );
                }
                CharacterSetup.HoldWeapon( null );
                var info = DescribeSkill( skill );
                info["frames"] = frames;
                foreach( var problem in renderer.ShaderProblems ) info["notes"]!.AsArray().Add( problem );
                return new RenderResult( info, FrameCapture.EncodePng( columns * view.Width, rows * view.Height, sheet ) );
            }
        }

        public JsonObject Skill( string path ) => Run( () => Automation.Wire.Success( DescribeSkill( SkillTimeline.Load( path, CharacterSetup.Current.Race ) ) ) );

        private static JsonObject DescribeSkill( SkillTimeline skill ) => new() {
            ["skill"] = skill.Source,
            ["length"] = skill.Length,
            ["seconds"] = Math.Round( skill.Length / SkillTimeline.FramesPerSecond, 2 ),
            ["weapon"] = skill.Weapon,
            ["animations"] = new JsonArray( skill.Motions.Select( m => ( JsonNode )new JsonObject { ["start"] = m.Start, ["length"] = m.Length, ["clip"] = m.Clip.Name } ).ToArray() ),
            ["effects"] = new JsonArray( skill.Effects.OrderBy( e => e.Start ).Select( e => ( JsonNode )new JsonObject { ["start"] = e.Start, ["path"] = e.Path, ["from"] = e.From } ).ToArray() ),
            ["notes"] = new JsonArray( skill.Notes.Distinct().Select( n => ( JsonNode )n ).ToArray() ),
        };

        private static void SetPixel( byte[] rgba, int width, int x, int y, byte value ) {
            var o = ( y * width + x ) * 4;
            rgba[o] = value; rgba[o + 1] = value; rgba[o + 2] = value; rgba[o + 3] = 255;
        }
    }
}
