using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Change, look, change again: a whole effect made another colour, size, length or brightness as one undo step, and a look at it that
    /// puts it beside how it was, in pictures and in numbers.
    /// </summary>
    public sealed partial class EditorSession {
        /// <summary>An effect as it was at one time.</summary>
        internal sealed record Moment( byte[] Data, Dictionary<string, string> Names );

        private static Moment MomentOf( AvfxFile file ) => new( file.ToBytes(), file.GetRenamingMap() );

        private void Begin( string id ) {
            if( Get( id ) is { File: AvfxFile file } doc ) doc.Begun = MomentOf( file );
        }

        /// <summary>From now on "begun" is another effect: how it was somewhere else, such as in an earlier project.</summary>
        public void CompareWith( string id, byte[] data ) => On( () => { lock( Lock ) { Follow(); Get( id ).Begun = new( data, null ); return true; } } );

        // ===== Changing =====

        public const float DarkestTimes = 0.05f, BrightestTimes = 10;

        /// <summary>Changes an open effect as a whole, as one undo step. What is left out stays.</summary>
        /// <param name="main">What its main colour becomes. Shades of it follow, white and grey stay.</param>
        /// <param name="brightness">Times as bright.</param>
        /// <param name="delay">Frames it starts later, or earlier when less than 0.</param>
        public JsonObject Adjust( string id, Vector3? main = null, Vector3? accent = null, float size = 1, float length = 1, float brightness = 1, int delay = 0 ) => Run( () => {
            var file = Effect( id );
            var adjust = new EffectAdjust( file );
            static void Within( float value, float low, float high, string what ) {
                if( !( value >= low && value <= high ) ) throw new ArgumentException( $"{what} 应在 {low} 到 {high} 之间 / {what} out of range: {value}" );
            }
            Within( size, EffectTemplates.SmallestSize, EffectTemplates.LargestSize, "size" );
            Within( length, EffectTemplates.ShortestLength, adjust.Longest, "length" );
            Within( brightness, DarkestTimes, BrightestTimes, "brightness" );
            var starts = file.Main.Schedulers.SelectMany( s => s.Items ).Select( i => i.StartTime ).ToList();
            if( delay != 0 && ( starts.Count == 0 || starts.Min( s => s.Value ) + delay is < 0 or > 3600 ) ) throw new ArgumentException( $"delay: {delay}，现在从第 {starts.Select( s => s.Value ).DefaultIfEmpty( 0 ).Min()} 帧开始 / it starts at that frame now" );
            var from = adjust.ReadPalette( TextureOf );
            if( accent != null && from.Accent == null ) adjust.Warnings.Add( "没有找到第二色，accent 没有用上；单独改一个粒子的颜色用 vfx_batch / no second colour was found, accent was not used; vfx_batch recolours single particles" );
            var painted = new List<string>();
            bool changed;
            try {
                changed = EffectState.Change( file, () => {
                    adjust.Recolour( from, main, accent, TextureOf, ( path, image ) => {
                        var made = $"vfx/common/texture/studio/{Slug( Path.GetFileNameWithoutExtension( path ) )}_{Hash( image.Rgba )}.atex";
                        if( SkillReplace.Resolve( made ) != null ) return made;
                        var png = Path.Combine( StudioPaths.WorkTempDir, $"vfx-{Guid.NewGuid():N}.png" );
                        File.WriteAllBytes( png, FrameCapture.EncodePng( image.Width, image.Height, image.Rgba ) );
                        try { Texture( png, "", made ); }
                        finally { File.Delete( png ); }
                        painted.Add( made );
                        return made;
                    } );
                    adjust.Resize( size );
                    adjust.Stretch( length );
                    adjust.Brighten( brightness );
                    if( delay != 0 ) foreach( var start in starts ) start.Value += delay;
                    if( length != 1 ) EffectRepair.RaiseLimits( file, true ); // shorter intervals can round to more at once
                } );
            }
            catch {
                foreach( var texture in painted ) SkillReplace.Take( texture );
                throw;
            }
            var to = adjust.ReadPalette( TextureOf );
            return Wire.Success( new JsonObject {
                ["changed"] = changed, ["main"] = Named( to.Main ), ["accent"] = to.Accent is { } other ? Named( other ) : null, ["mainWas"] = Named( from.Main ), ["accentWas"] = from.Accent is { } second ? Named( second ) : null,
                ["paintedTextures"] = new JsonArray( [.. painted.Select( p => ( JsonNode )p )] ), ["warnings"] = new JsonArray( [.. adjust.Warnings.Select( w => ( JsonNode )w )] ), ["document"] = Summary( Get( id ) ),
            } );
        } );

        /// <summary>A texture's name without the mark an earlier change left on it.</summary>
        private static string Slug( string name ) => System.Text.RegularExpressions.Regex.Replace( name.ToLowerInvariant(), "(_[0-9a-f]{8})+$|[^a-z0-9_]", "" ) is { Length: > 0 } slug ? slug : "texture";

        // ===== Looking =====

        private static string Named( Vector3 colour ) => $"{EffectMeasure.Hex( colour )} {EffectMeasure.NameOf( colour )}";

        private static double Round( float value, int digits = 2 ) => Math.Round( value, digits );

        /// <summary>What an effect measures, for the results of tools and for the evaluation.</summary>
        public EffectMeasure Measure( string id, float targetDistance = 6 ) => On( () => { lock( Lock ) { Follow(); return EffectMeasure.Of( Effect( id ), TextureOf, targetDistance ); } } );

        private static JsonObject Describe( EffectMeasure m, float light ) => new() {
            ["seconds"] = Round( m.Seconds ), ["frames"] = m.Frames, ["ends"] = m.Ends, ["appearsAt"] = m.First,
            ["metres"] = Round( m.Size ), ["from"] = Numbers( MathF.Round( m.Low.X, 2 ), MathF.Round( m.Low.Y, 2 ), MathF.Round( m.Low.Z, 2 ) ), ["to"] = Numbers( MathF.Round( m.High.X, 2 ), MathF.Round( m.High.Y, 2 ), MathF.Round( m.High.Z, 2 ) ),
            ["main"] = Named( m.Main ), ["accent"] = m.Accent is { } a ? Named( a ) : null, ["light"] = Round( light, 4 ), ["mostParticles"] = m.Most,
        };

        private static JsonObject Describe( EffectMeasure.Part p, AvfxFile file ) => p.Seen ? new() {
            ["node"] = $"particle:{p.Index}", ["from"] = string.Join( ", ", file.Main.Emitters.Where( e => e.Particles.Any( i => i.ParticleSelect.Selected == file.Main.Particles[p.Index] ) ).Select( e => $"emitter:{e.GetIdx()}" ) ), ["name"] = p.Name, ["kind"] = p.Kind, ["frames"] = $"{p.First}-{p.Last}", ["colour"] = Named( p.Colour ), ["strength"] = Round( p.Strength ),
            ["metres"] = Round( p.Size ), ["height"] = Round( p.Height ), ["atOnce"] = p.Most, ["altogether"] = p.Total, ["metresPerSecond"] = Round( p.Speed ), ["degreesPerSecond"] = Round( p.Turn, 0 ),
        } : new() { ["node"] = $"particle:{p.Index}", ["name"] = p.Name, ["kind"] = p.Kind, ["seen"] = false };

        /// <summary>What became of every particle, in words; nothing for those that stayed as they were.</summary>
        public static List<string> Changes( EffectMeasure before, EffectMeasure after ) {
            var said = new List<string>();
            var left = after.Parts.ToList();
            foreach( var was in before.Parts ) {
                var now = before.Parts.Count == after.Parts.Count ? after.Parts[was.Index] : left.FirstOrDefault( p => p.Name == was.Name && p.Kind == was.Kind );
                if( now != null ) left.Remove( now );
                var about = new List<string>();
                if( now == null || was.Seen && !now.Seen ) { if( was.Seen ) said.Add( $"{was.Name}: {( now == null ? "删掉了 removed" : "看不见了 no longer visible" )}" ); continue; }
                if( !now.Seen ) continue;
                if( !was.Seen ) { said.Add( $"{now.Name}: 出现了 now visible" ); continue; }
                void Times( string what, float a, float b, float least ) {
                    if( MathF.Abs( a - b ) > least && MathF.Abs( b - a ) > 0.04f * MathF.Max( a, b ) ) about.Add( $"{what} {a:0.##} → {b:0.##}" );
                }
                if( EffectAdjust.ToHsv( was.Colour ).Y > 0.08f || EffectAdjust.ToHsv( now.Colour ).Y > 0.08f ) if( ( was.Colour - now.Colour ).Length() > 0.04f ) about.Add( $"颜色 colour {Named( was.Colour )} → {Named( now.Colour )}" );
                Times( "强度 strength", was.Strength, now.Strength, 0.02f );
                Times( "米 metres", was.Size, now.Size, 0.02f );
                Times( "高度 height", was.Height, now.Height, 0.05f );
                if( was.First != now.First || was.Last != now.Last ) about.Add( $"帧 frames {was.First}-{was.Last} → {now.First}-{now.Last}" );
                Times( "总数 altogether", was.Total, now.Total, 0.5f );
                Times( "米/秒 metres per second", was.Speed, now.Speed, 0.05f );
                Times( "度/秒 degrees per second", was.Turn, now.Turn, 2 );
                if( about.Count > 0 ) said.Add( $"{now.Name}: {string.Join( ", ", about )}" );
            }
            if( before.Parts.Count != after.Parts.Count ) said.AddRange( left.Where( p => p.Seen ).Select( p => $"{p.Name}: 新增 new" ) );
            return said;
        }

        private static string Ratio( float before, float after ) => before > 1e-6f ? $"×{after / before:0.00}" : after > 1e-6f ? "from nothing" : "×1.00";

        /// <summary>
        /// Plays an effect and says what there is to see: a row of pictures from its first frame to its last, what it measures, and what an
        /// export would complain about. With something to compare to, that is the row above, seen from the same place.
        /// </summary>
        /// <param name="compare">"begun" for how it was when it was opened or made, "last" for how it was at the last look, "none".</param>
        public RenderResult Look( string id, string compare = "begun", int count = 6, string view = "side", float targetDistance = 6, string light = null, bool parts = true ) => On( () => {
            lock( Lock ) {
                Follow();
                var doc = Get( id );
                var file = Effect( id );
                count = Math.Clamp( count, 2, 10 );
                const int Width = 320, Height = 240, Mark = 4;
                var now = MomentOf( file );
                var past = compare switch {
                    "begun" or "" or null => doc.Begun ?? ( doc.OriginalBytes.Length > 0 ? new( doc.OriginalBytes, null ) : null ),
                    "last" => doc.Looked ?? doc.Begun ?? new( doc.OriginalBytes, null ),
                    "none" => null,
                    _ => throw new ArgumentException( "compare: begun, last or none" ),
                };
                if( past != null && past.Data.AsSpan().SequenceEqual( now.Data ) ) past = null; // nothing to compare
                var earlier = past == null ? null : Pass( past );
                try {
                    var after = EffectMeasure.Of( file, TextureOf, targetDistance );
                    var before = earlier == null ? null : EffectMeasure.Of( ( AvfxFile )earlier.File, TextureOf, targetDistance );

                    // One camera for both, far enough away for the larger one
                    var (low, high) = before is { Visible: true } ? after.Visible ? (Vector3.Min( before.Low, after.Low ), Vector3.Max( before.High, after.High )) : (before.Low, before.High) : after.Visible ? (after.Low, after.High) : (new( -1, 0, -1 ), new Vector3( 1, 2, 1 ));
                    var request = new RenderRequest { Width = Width, Height = Height, View = view, TargetDistance = targetDistance, Light = light, Centre = ( low + high ) / 2, Distance = Math.Clamp( ( high - low ).Length() * 0.75f + 0.8f, 2.5f, 80 ) };
                    Validate( request, 640 * 480 );

                    var rows = new List<(Document Doc, EffectMeasure Measure)>();
                    if( earlier != null ) rows.Add( (earlier, before) );
                    rows.Add( (doc, after) );
                    int sheetWidth = count * Width, sheetHeight = rows.Count * ( Height + Mark );
                    var sheet = new byte[sheetWidth * sheetHeight * 4];
                    var lights = new List<float>();
                    var frames = new JsonArray();
                    for( var row = 0; row < rows.Count; row++ ) {
                        var (shown, measure) = rows[row];
                        var last = Math.Max( count - 1, measure.Frames - 1 );
                        var times = Enumerable.Range( 0, count ).Select( i => ( int )MathF.Round( Math.Max( 0, measure.First ) + ( last - Math.Max( 0, measure.First ) ) * i / ( float )( count - 1 ) ) ).ToList();
                        lights.Add( Row( shown, times, request, sheet, sheetWidth, row * ( Height + Mark ) + Mark ) );
                        // A stripe over each row: grey for how it was, green for how it is
                        for( var y = 0; y < Mark; y++ ) for( var x = 0; x < sheetWidth; x++ ) {
                            var o = ( ( row * ( Height + Mark ) + y ) * sheetWidth + x ) * 4;
                            (sheet[o], sheet[o + 1], sheet[o + 2], sheet[o + 3]) = row == rows.Count - 1 ? (( byte )70, ( byte )200, ( byte )90, ( byte )255) : (( byte )130, ( byte )130, ( byte )130, ( byte )255);
                        }
                        frames.Add( new JsonArray( [.. times.Select( t => ( JsonNode )t )] ) );
                    }

                    var info = new JsonObject {
                        ["document"] = doc.Id,
                        ["picture"] = earlier != null ? "上排（灰条）是之前，下排（绿条）是现在，同一镜头，各自从头到尾 / upper row (grey stripe) before, lower row (green stripe) now; same camera, each from its own beginning to its end" : "一排，从头到尾 / one row, from beginning to end",
                        ["frames"] = frames, ["now"] = Describe( after, lights[^1] ),
                    };
                    if( before != null ) {
                        info["before"] = Describe( before, lights[0] );
                        info["change"] = new JsonObject {
                            ["length"] = Ratio( before.Frames - before.First, after.Frames - after.First ), ["size"] = Ratio( before.Size, after.Size ), ["light"] = Ratio( lights[0], lights[^1] ), ["startsLaterByFrames"] = after.First - before.First,
                            ["main"] = Same( before.Main, after.Main ), ["accent"] = Same( before.Accent, after.Accent ), ["parts"] = new JsonArray( [.. Changes( before, after ).Select( c => ( JsonNode )c )] ),
                        };
                    }
                    if( parts ) info["parts"] = new JsonArray( [.. after.Parts.Select( p => ( JsonNode )Describe( p, file ) )] );
                    info["problems"] = new JsonArray( [.. Problems( doc, now.Data, before, after ).Select( p => ( JsonNode )p )] );
                    info["view"] = view;
                    info["light"] = GameLook.Find( light )?.Id ?? "off";
                    info["note"] = "近似预览，每秒 30 帧；颜色只按夜晚校准过，白天和室内会有差别。light 是画面里的总光量，变大也会增加；随机摆放的粒子每次略有不同 / approximate preview, 30 frames a second; its colours are matched to the game at night only. light is all of it in the picture, so a larger effect has more; what is placed at random differs a little after a change";
                    doc.Looked = now;
                    return new RenderResult( info, FrameCapture.EncodePng( sheetWidth, sheetHeight, sheet ) );
                }
                finally { if( earlier != null ) { Documents.Remove( earlier.Id ); earlier.File.Dispose(); } }
            }
        } );

        private static string Same( Vector3? before, Vector3? after ) => (before, after) switch {
            (null, null) => "没有 none", (null, { } b) => $"没有 none → {Named( b )}", ({ } a, null) => $"{Named( a )} → 没有 none", ({ } a, { } b) => ( a - b ).Length() < 0.03f ? "没变 same" : $"{Named( a )} → {Named( b )}",
        };

        /// <summary>An earlier state as a document of its own that nobody sees.</summary>
        private Document Pass( Moment moment ) {
            var file = ( AvfxFile )FormatRegistry.Parse( moment.Data, PresetMain, false );
            if( moment.Names is { Count: > 0 } ) file.ReadRenamingMap( moment.Names );
            var doc = new Document { Id = $"avfx:before-{Guid.NewGuid():N}", SourcePath = PresetMain, Origin = "local", Format = "avfx", File = file, OriginalBytes = [], OpenedUtc = DateTime.UtcNow, Private = true };
            return Documents[doc.Id] = doc;
        }

        /// <summary>Draws frames of an effect beside each other and returns how much light it gives on average: 1 would be a white picture throughout.</summary>
        private float Row( Document doc, List<int> times, RenderRequest request, byte[] sheet, int sheetWidth, int top ) {
            var renderer = GetRenderer();
            renderer.Look = GameLook.Find( request.Light );
            (renderer.ShowGround, renderer.GroundHeight) = (false, 0);
            renderer.Resize( request.Width, request.Height );
            var camera = MakeCamera( request );
            byte[] Draw( AvfxRuntime runtime, bool scene ) {
                renderer.ShowGrid = renderer.ShowCharacters = scene;
                renderer.Render( runtime, camera );
                return FrameCapture.ReadRgba( renderer.Device, renderer.OutputTexture, out _, out _ );
            }
            var runtime = RunTo( doc, 0, request.TargetDistance );
            var empty = Draw( runtime, false );
            double light = 0;
            for( var i = 0; i < times.Count; i++ ) {
                while( runtime.Time <= times[i] ) runtime.Step();
                var alone = Draw( runtime, false );
                for( var o = 0; o < alone.Length; o += 4 ) light += Math.Max( 0, alone[o] - empty[o] ) * 0.299 + Math.Max( 0, alone[o + 1] - empty[o + 1] ) * 0.587 + Math.Max( 0, alone[o + 2] - empty[o + 2] ) * 0.114;
                var picture = Draw( runtime, true );
                for( var y = 0; y < request.Height; y++ ) Buffer.BlockCopy( picture, y * request.Width * 4, sheet, ( ( top + y ) * sheetWidth + i * request.Width ) * 4, request.Width * 4 );
                for( var y = 0; y < request.Height; y++ ) SetPixel( sheet, sheetWidth, ( i + 1 ) * request.Width - 1, top + y, 90 );
            }
            return ( float )( light / 255 / times.Count / request.Width / request.Height );
        }

        /// <summary>What would go wrong in the game, and what is likely not meant.</summary>
        private static List<string> Problems( Document doc, byte[] data, EffectMeasure before, EffectMeasure after ) {
            var said = new List<string>();
            var path = doc.Target is { Length: > 0 } target ? target : doc.Origin == "local" ? "vfx/custom/local/local.avfx" : doc.SourcePath;
            foreach( var issue in ModChecks.Check( path, data, p => EffectMod.Resolve( p ) != null || Dalamud.GameFileExists( p ) ) ) said.Add( $"{( issue.Error ? "错误 error" : "警告 warning" )}: {issue.Message}" );
            if( !after.Visible ) said.Add( "什么也看不见 / nothing can be seen" );
            else {
                if( !after.Ends && before is { Ends: true } ) said.Add( "它不会自己结束了 / it no longer ends by itself" );
                if( after.High.Y < 0 ) said.Add( "全部在地面以下 / all of it is under the ground" );
                if( after.Most >= AvfxRuntime.MaxParticles ) said.Add( "粒子太多 / too many particles" );
            }
            return said;
        }
    }
}
