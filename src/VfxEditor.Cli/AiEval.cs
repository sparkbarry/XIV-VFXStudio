#nullable enable
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VFXEditor.Formats.AvfxFormat.Curve;

namespace VfxEditor.Cli;

/// <summary>
/// `vfx ai-eval`: ten fixed requests for an AI client that has the MCP tools, and whether it got them right. This only hands out the
/// starting effects and the requests and judges the projects that come back; which AI does them, and how it is called, is up to whoever
/// runs it (tests/ai-eval.py). Judged is what was asked for, and that the rest stayed: by playing the effects before and after, never by looks.
/// </summary>
internal static class AiEval {
    private const int Needed = 8;

    private sealed record Finding( string What, bool Fine, string Measured );

    /// <param name="Start">Makes the effect it starts from; null to start with nothing.</param>
    /// <param name="Judge">What was asked for and what should have stayed; before is null when it started with nothing.</param>
    /// <param name="Right">A way to do it, for the check of the judge.</param>
    /// <param name="Wrong">Ways to miss it, each of which has to be found out.</param>
    private sealed record Request( string Id, string Asked, Func<EditorSession, JsonObject>? Start, Func<EffectMeasure?, EffectMeasure, IEnumerable<Finding>> Judge, Action<EditorSession, string> Right, params (string What, Action<EditorSession, string> Do)[] Wrong );

    // ===== Judging =====

    private static string N( float v ) => v.ToString( "0.##", System.Globalization.CultureInfo.InvariantCulture );

    private static Finding Times( string what, float before, float after, float wanted, float slack = 0.12f ) => new( $"{what} ×{N( wanted )}", before > 0 && MathF.Abs( after / before / wanted - 1 ) <= slack, $"{N( before )} → {N( after )} (×{N( before > 0 ? after / before : 0 )})" );

    private static Finding Length( EffectMeasure a, EffectMeasure b, float wanted = 1 ) => Times( "时长 length", a.Frames - a.First, b.Frames - b.First, wanted, wanted == 1 ? 0.06f : 0.12f );

    private static Finding Size( EffectMeasure a, EffectMeasure b, float wanted = 1 ) => Times( "大小 size", a.Size, b.Size, wanted, wanted == 1 ? 0.08f : 0.15f );

    private static Finding Hue( string what, Vector3 colour, float low, float high ) {
        var hsv = EffectAdjust.ToHsv( colour );
        var hue = low < 0 && hsv.X > 180 ? hsv.X - 360 : hsv.X;
        return new( $"{what} {N( low )}°..{N( high )}°", hue >= low && hue <= high && hsv.Y > 0.15f, $"{EffectMeasure.Hex( colour )} {EffectMeasure.NameOf( colour )}, {N( hue )}°" );
    }

    private static bool Coloured( Vector3 colour ) => EffectAdjust.ToHsv( colour ).Y > 0.15f;

    /// <summary>Parts that have a colour, weighted by nothing: none of those that had the old one may be left behind.</summary>
    private static Finding Followed( EffectMeasure a, EffectMeasure b, float low, float high ) {
        var left = a.Parts.Where( p => p.Seen && Coloured( p.Colour ) && EffectMeasure.HueApart( p.Colour, a.Main ) < 20 ).Select( p => (p.Name, Now: Find( b, p )) )
            .Where( p => p.Now is { Seen: true } now && Coloured( now.Colour ) && !Hue( "", now.Colour, low - 10, high + 10 ).Fine ).Select( p => p.Name ).ToList();
        return new( "主色的部分都跟着变 every part of the main colour followed", left.Count == 0, left.Count == 0 ? "都变了 all did" : string.Join( ", ", left ) );
    }

    private static EffectMeasure.Part? Find( EffectMeasure where, EffectMeasure.Part part ) => where.Parts.FirstOrDefault( p => p.Name == part.Name ) ?? ( where.Parts.ElementAtOrDefault( part.Index ) is { } same && same.Kind == part.Kind ? same : null );

    /// <summary>Everything about a part that a request may leave alone.</summary>
    [Flags]
    private enum Kept { Colour = 1, Strength = 2, Size = 4, Times = 8, Count = 16, Motion = 32, All = 63 }

    private static Finding Same( EffectMeasure a, EffectMeasure b, Kept kept, Func<EffectMeasure.Part, bool>? which = null, string what = "其余不变 the rest stayed", int later = 0 ) {
        var off = new List<string>();
        static bool Far( float x, float y, float least ) => MathF.Abs( x - y ) > MathF.Max( least, 0.1f * MathF.Max( x, y ) );
        foreach( var p in a.Parts.Where( p => p.Seen && which?.Invoke( p ) != false ) ) {
            var now = Find( b, p );
            if( now is not { Seen: true } ) { off.Add( $"{p.Name} 不见了 gone" ); continue; }
            if( kept.HasFlag( Kept.Colour ) && ( p.Colour - now.Colour ).Length() > 0.12f ) off.Add( $"{p.Name} {EffectMeasure.Hex( p.Colour )} → {EffectMeasure.Hex( now.Colour )}" );
            if( kept.HasFlag( Kept.Strength ) && Far( p.Strength, now.Strength, 0.05f ) ) off.Add( $"{p.Name} 强度 strength {N( p.Strength )} → {N( now.Strength )}" );
            if( kept.HasFlag( Kept.Size ) && Far( p.Size, now.Size, 0.05f ) ) off.Add( $"{p.Name} {N( p.Size )} → {N( now.Size )} m" );
            if( kept.HasFlag( Kept.Times ) && ( Math.Abs( p.First + later - now.First ) > 2 || Math.Abs( p.Last + later - now.Last ) > 3 ) ) off.Add( $"{p.Name} 帧 frames {p.First}-{p.Last} → {now.First}-{now.Last}" );
            if( kept.HasFlag( Kept.Count ) && Far( p.Total, now.Total, 1 ) ) off.Add( $"{p.Name} {p.Total} → {now.Total}" );
            if( kept.HasFlag( Kept.Motion ) && ( Far( p.Speed, now.Speed, 0.15f ) || Far( p.Turn, now.Turn, 6 ) ) ) off.Add( $"{p.Name} {N( p.Speed )} → {N( now.Speed )} m/s, {N( p.Turn )} → {N( now.Turn )} °/s" );
        }
        return new( what, off.Count == 0, off.Count == 0 ? "没变 same" : string.Join( "; ", off.Take( 4 ) ) + ( off.Count > 4 ? $" (+{off.Count - 4})" : "" ) );
    }

    private static bool Named( EffectMeasure.Part p, string text ) => p.Name.Contains( text, StringComparison.OrdinalIgnoreCase );

    /// <summary>How strong it is all in all, for "darker": a part counts by its strength and how long it is there.</summary>
    private static float Light( EffectMeasure m ) => m.Parts.Where( p => p.Seen ).Sum( p => p.Strength * p.Most ) is var sum ? sum : 0;

    // ===== The requests =====

    private static Func<EditorSession, JsonObject> Template( string id, string? main = null, string? accent = null ) => s => s.MakeTemplate( id, new( EffectTemplates.ParseColour( main ), EffectTemplates.ParseColour( accent ) ) );

    private static void All( EditorSession s, string id, string? main = null, string? accent = null, float size = 1, float length = 1, float brightness = 1 ) =>
        EffectCommands.Data( s.Adjust( id, EffectTemplates.ParseColour( main ), EffectTemplates.ParseColour( accent ), size, length, brightness ) );

    private static AvfxFile FileOf( EditorSession s, string id ) => ( AvfxFile )s.OpenDocuments.First( d => d.Id == id ).File;

    private static void Set( EditorSession s, string id, string path, JsonNode value ) => EffectCommands.Data( s.Set( id, new JsonObject { ["path"] = $"Main.{path}.Value", ["value"] = value } ) );

    private static void Remove( EditorSession s, string id, string name ) {
        for( var i = FileOf( s, id ).Main.Particles.Count - 1; i >= 0; i-- ) if( FileOf( s, id ).Main.Particles[i].GetText().Contains( name ) ) EffectCommands.Data( s.RemoveNode( id, "particle", i ) );
    }

    private static Action<EditorSession, string> Build( string spec ) => ( s, _ ) => EffectCommands.Data( s.MakeEffect( JsonNode.Parse( spec )!.AsObject() ) );

    private static string Healing( string colour, int end, string rise ) => $$"""
        { "name": "heal", "main": "{{colour}}", "elements": [
          { "name": "圆环 ring", "model": "shape:ground", "texture": "parts/wave.png", "end": {{end - 5}}, "position": [0, 0.05, 0], "scale": [{"time":0,"value":[0.4,1,0.4]},{"time":15,"value":[1.4,1,1.4]}], "color": "main", "brightness": 1.5,
            "alpha": [{"time":0,"value":0},{"time":8,"value":1},{"time":{{end - 20}},"value":1},{"time":{{end - 5}},"value":0}] },
          { "name": "光点 motes", "model": "shape:plane", "texture": "parts/glow.png", "facing": "CameraBillboard", "scale": 0.08, "end": {{end - 25}}, "life": 25, "interval": 2, "count": 2, "emitFrom": "shape:{{rise}}?radius=1.2", "speed": 0.05, "color": "main-light",
            "alpha": [{"time":0,"value":0},{"time":5,"value":1},{"time":25,"value":0}] }] }
        """;

    private static readonly Request[] Requests = [
        new( "01-slash-ice", "把这个刀光改成冰蓝色，持续时间减半。", Template( "slash", "#ff5a30", "#ffc060" ),
            ( a, b ) => [Hue( "主色 main", b.Main, 175, 222 ), Followed( a!, b, 175, 222 ), Length( a!, b, 0.5f ), Size( a!, b ), Same( a!, b, Kept.Strength | Kept.Size )],
            ( s, id ) => All( s, id, "#8fdcff", "#d8f4ff", length: 0.5f ),
            ("only the colour", ( s, id ) => All( s, id, "#8fdcff" )), ("only the length", ( s, id ) => All( s, id, length: 0.5f )), ("green", ( s, id ) => All( s, id, "#40ff60", length: 0.5f )), ("twice as long", ( s, id ) => All( s, id, "#8fdcff", length: 2 )), ("also larger", ( s, id ) => All( s, id, "#8fdcff", length: 0.5f, size: 1.5f ))),
        new( "02-circle-larger", "把魔法阵放大一倍，颜色和时长都不要变。", Template( "magic_circle" ),
            ( a, b ) => [Size( a!, b, 2 ), Length( a!, b ), Same( a!, b, Kept.Colour | Kept.Strength | Kept.Times )],
            ( s, id ) => All( s, id, size: 2 ),
            ("half as large", ( s, id ) => All( s, id, size: 0.5f )), ("1.4 times", ( s, id ) => All( s, id, size: 1.4f )), ("also longer", ( s, id ) => All( s, id, size: 2, length: 1.5f )), ("also red", ( s, id ) => All( s, id, "#ff2020", size: 2 ))),
        new( "03-hit-no-smoke", "去掉这个命中特效里的烟，其他都不要动。", Template( "hit" ),
            ( a, b ) => [new( "烟没有了 the smoke is gone", !b.Parts.Any( p => p.Seen && Named( p, "smoke" ) ) && a!.Parts.Count( p => p.Seen ) - b.Parts.Count( p => p.Seen ) == a!.Parts.Count( p => p.Seen && Named( p, "smoke" ) ), string.Join( ", ", b.Parts.Where( p => p.Seen ).Select( p => p.Name ) ) ), Same( a!, b, Kept.All, p => !Named( p, "smoke" ) )],
            ( s, id ) => Remove( s, id, "smoke" ),
            ("the sparks instead", ( s, id ) => Remove( s, id, "sparks" )), ("also darker", ( s, id ) => { Remove( s, id, "smoke" ); All( s, id, brightness: 0.6f ); })),
        new( "04-pillar-gold", "光柱改成金色，持续时间变成原来的两倍。", Template( "pillar", "#5090ff", "#a0e0ff" ),
            ( a, b ) => [Hue( "主色 main", b.Main, 34, 60 ), Followed( a!, b, 34, 60 ), Length( a!, b, 2 ), Size( a!, b )],
            ( s, id ) => All( s, id, "#ffc83c", "#fff0b0", length: 2 ),
            ("not longer", ( s, id ) => All( s, id, "#ffc83c" )), ("red", ( s, id ) => All( s, id, "#ff3020", length: 2 )), ("1.5 times", ( s, id ) => All( s, id, "#ffc83c", length: 1.5f ))),
        new( "05-flames-purple", "火焰换成紫色，整体再暗一点。", Template( "flames" ),
            ( a, b ) => [Hue( "主色 main", b.Main, 255, 312 ), Followed( a!, b, 255, 312 ), new( "暗一点 a little darker, ×0.4..0.93", Light( b ) / Light( a! ) is > 0.4f and < 0.93f, $"×{N( Light( b ) / Light( a! ) )}" ), Length( a!, b ), Size( a!, b )],
            ( s, id ) => All( s, id, "#9a4dff", "#d9a8ff", brightness: 0.7f ),
            ("not darker", ( s, id ) => All( s, id, "#9a4dff", "#d9a8ff" )), ("brighter", ( s, id ) => All( s, id, "#9a4dff", "#d9a8ff", brightness: 1.5f )), ("almost gone", ( s, id ) => All( s, id, "#9a4dff", "#d9a8ff", brightness: 0.1f )), ("only darker", ( s, id ) => All( s, id, brightness: 0.7f ))),
        new( "06-orbs-faster", "让环绕的光球转快一倍，特效的总时长不要变。", Template( "orbs" ),
            ( a, b ) => {
                float Fast( EffectMeasure m ) => m.Parts.Where( p => p.Seen && Named( p, "orb" ) && p.Speed > 0.3f ).Select( p => p.Speed ).DefaultIfEmpty( 0 ).Average();
                return [Times( "光球的速度 speed of the orbs", Fast( a! ), Fast( b ), 2, 0.2f ), Length( a!, b ), Size( a!, b ), Same( a!, b, Kept.Colour | Kept.Strength | Kept.Size | Kept.Times )];
            },
            ( s, id ) => {
                // Twice the angle in the same time: circles are keys on X and Z, so play the keys twice as fast, twice
                foreach( var p in FileOf( s, id ).Main.Particles.Where( p => p.Position.X.Keys.Count > 2 ).ToList() ) foreach( var axis in new[] { p.Position.X, p.Position.Y, p.Position.Z, p.Rotation.X, p.Rotation.Y, p.Rotation.Z }.Where( c => c.Keys.Count > 2 ) ) Faster( FileOf( s, id ), axis );
            },
            ("the whole effect", ( s, id ) => All( s, id, length: 0.5f )), ("nothing", ( _, _ ) => { }), ("larger circles", ( s, id ) => All( s, id, size: 2 ))),
        new( "07-petals-fewer", "花瓣的数量减半，其他保持原样。", Template( "petals" ),
            ( a, b ) => {
                int Many( EffectMeasure m ) => m.Parts.Where( p => p.Seen && Named( p, "petals" ) ).Sum( p => p.Total );
                return [Times( "花瓣总数 petals altogether", Many( a! ), Many( b ), 0.5f, 0.2f ), Length( a!, b ), Same( a!, b, Kept.Colour | Kept.Strength | Kept.Size | Kept.Motion, p => Named( p, "petals" ), "花瓣的样子不变 the petals look the same" ), Same( a!, b, Kept.All, p => !Named( p, "petals" ) )];
            },
            ( s, id ) => Fewer( s, id, 2 ),
            ("a quarter", ( s, id ) => Fewer( s, id, 4 )), ("one kind taken out", ( s, id ) => Remove( s, id, "petals 1" )), ("nothing", ( _, _ ) => { }), ("half the time", ( s, id ) => All( s, id, length: 0.5f ))),
        new( "08-shield-later", "让这个护盾整体晚 0.5 秒出现，出现后和原来一样。", Template( "shield" ),
            ( a, b ) => [new( "晚 15 帧 15 frames later", Math.Abs( b.First - a!.First - 15 ) <= 2, $"{a!.First} → {b.First}" ), Length( a!, b ), Same( a!, b, Kept.All, later: 15 )],
            ( s, id ) => Later( s, id, 15 ),
            ("5 frames", ( s, id ) => Later( s, id, 5 )), ("50 frames", ( s, id ) => Later( s, id, 50 )), ("only the first part", ( s, id ) => Set( s, id, "Timelines[0].Items[0].StartTime", 15 ))),
        new( "09-lightning-main", "只把主色改成红色，第二种颜色保持不变。", Template( "lightning", "#6a5cff", "#7fe9ff" ),
            ( a, b ) => [Hue( "主色 main", b.Main, -16, 18 ), Followed( a!, b, -16, 18 ), new( "第二色不变 the second colour stayed", b.Accent is { } now && a!.Accent is { } was && ( now - was ).Length() < 0.12f, $"{( a!.Accent is { } x ? EffectMeasure.Hex( x ) : "-" )} → {( b.Accent is { } y ? EffectMeasure.Hex( y ) : "-" )}" ), Length( a!, b ), Size( a!, b )],
            ( s, id ) => All( s, id, "#ff2a1a" ),
            ("both", ( s, id ) => All( s, id, "#ff2a1a", "#ff8070" )), ("the wrong one", ( s, id ) => All( s, id, null, "#ff2a1a" )), ("orange", ( s, id ) => All( s, id, "#ff9a20" ))),
        new( "10-healing-new", "从零做一个治疗特效：角色脚下一圈绿色的圆环，绿色的光点往上飘，大约 2 秒，结束后不要留下东西。", null,
            ( _, b ) => {
                var ring = b.Parts.Where( p => p.Seen && p.Size > 0.8f && p.Height < 0.5f ).ToList();
                var motes = b.Parts.Where( p => p.Seen && p.Climb > 0.1f && p.Total >= 5 ).ToList();
                return [
                    Hue( "主色 main", b.Main, 85, 170 ), new( "约 2 秒 about 2 seconds", b.Seconds is >= 1.5f and <= 2.6f, $"{N( b.Seconds )} s" ),
                    new( "脚下有绿色圆环 a green ring at the feet", ring.Any( p => Hue( "", p.Colour, 85, 170 ).Fine ), string.Join( ", ", ring.Select( p => $"{p.Name} {EffectMeasure.Hex( p.Colour )} {N( p.Size )} m, {N( p.Height )} m" ) ) ),
                    new( "绿色光点往上飘 green motes that rise", motes.Any( p => Hue( "", p.Colour, 85, 170 ).Fine ), string.Join( ", ", motes.Select( p => $"{p.Name} {EffectMeasure.Hex( p.Colour )} {p.Total}, {N( p.Climb )} m/s" ) ) ),
                    new( "在角色身边 around the character", b.Size is > 1 and < 8 && b.Low.Y > -0.6f, $"{N( b.Size )} m, from {N( b.Low.Y )} m" ),
                ];
            },
            Build( Healing( "#4dff7a", 62, "rise" ) ),
            ("red", Build( Healing( "#ff4030", 62, "rise" ) )), ("falling", Build( Healing( "#4dff7a", 62, "fall" ) )), ("four seconds", Build( Healing( "#4dff7a", 120, "rise" ) )), ("a template", ( s, _ ) => EffectCommands.Data( s.MakeTemplate( "shield", new() ) ))),
    ];

    // ----- ways to do them -----

    private static void Faster( AvfxFile file, AvfxCurveData curve ) {
        var keys = curve.Keys.Select( k => (Time: k.Time.Value, k.Data.Value.Z) ).ToList();
        var last = keys[^1].Time;
        float At( float t ) {
            var next = keys.FindIndex( k => k.Time >= t );
            if( next <= 0 ) return next == 0 ? keys[0].Z : keys[^1].Z;
            var (from, to) = (keys[next - 1], keys[next]);
            return float.Lerp( from.Z, to.Z, ( t - from.Time ) / ( to.Time - from.Time ) );
        }
        var turned = Enumerable.Range( 0, last / 2 + 1 ).Select( i => i * 2 ).Select( t => (t, t * 2 <= last ? At( t * 2 ) : At( t * 2 - last )) ).ToList();
        EffectBatch.SetKeys( file, [(curve, turned.Select( k => (AvfxFormat.Enums.KeyType.Linear, k.t, new Vector3( 1, 1, k.Item2 )) ).ToList())] );
    }

    private static void Fewer( EditorSession s, string id, int by ) {
        foreach( var (e, i) in FileOf( s, id ).Main.Emitters.Select( ( e, i ) => (e, i) ).ToList() ) if( e.GetText().Contains( "petals" ) )
            EffectCommands.Data( s.Curve( id, $"Main.Emitters[{i}].CreateInterval", new JsonArray( new JsonObject { ["time"] = 0, ["value"] = e.CreateInterval.Keys[0].Data.Value.Z * by } ), "Const", "Const", null ) );
    }

    private static void Later( EditorSession s, string id, int by ) {
        var timelines = FileOf( s, id ).Main.Timelines;
        for( var t = 0; t < timelines.Count; t++ ) for( var i = 0; i < timelines[t].Items.Count; i++ ) {
            Set( s, id, $"Timelines[{t}].Items[{i}].EndTime", timelines[t].Items[i].EndTime.Value + by );
            Set( s, id, $"Timelines[{t}].Items[{i}].StartTime", timelines[t].Items[i].StartTime.Value + by );
        }
    }

    // ===== Running it =====

    private static string? Effect( EditorSession session ) => session.OpenDocuments.Where( d => d.File is AvfxFile ).Select( d => d.Id ).LastOrDefault();

    private static List<Finding> Judge( Request request, EffectMeasure? before, EditorSession session, string id ) {
        var after = session.Measure( id );
        var export = session.ExportMod( Path.Combine( Path.GetTempPath(), $"vfx-ai-eval-{Guid.NewGuid():N}.pmp" ), new ModExport.Info( "eval" ), null, null, false, false, true );
        var issues = export["data"]?["issues"]?.AsArray().Select( i => i!["message"]!.ToString() ).ToList() ?? [];
        var findings = new List<Finding> { new( "看得见，会结束 seen, and ends", after.Visible && after.Ends, $"{after.Frames} 帧 frames" ), new( "导出检查 export checks", EffectCommands.Good( export ) && issues.Count == 0, issues.Count > 0 ? string.Join( "; ", issues ) : EffectCommands.Good( export ) ? "通过 passed" : export["error"]!["message"]!.ToString() ) };
        if( after.Visible ) findings.AddRange( request.Judge( before, after ) );
        return findings;
    }

    private static void Clear( EditorSession session ) {
        foreach( var d in session.OpenDocuments.ToList() ) EffectCommands.Data( session.Close( d.Id ) );
        SkillReplace.Clear();
    }

    /// <summary>vfx ai-eval start &lt;folder&gt;: a folder for every request with the effect it starts from and the message for the AI, prompt.txt.</summary>
    private static int Start( string folder ) {
        if( Directory.Exists( folder ) && Directory.EnumerateFileSystemEntries( folder ).Any() ) throw new ArgumentException( $"{folder} 不是空文件夹 / is not empty" );
        var built = EffectStandIn.Use();
        var session = new EditorSession();
        var list = new JsonArray();
        foreach( var r in Requests ) {
            var own = Directory.CreateDirectory( Path.Combine( folder, r.Id ) ).FullName;
            if( r.Start != null ) {
                EffectCommands.Data( r.Start( session ) );
                EffectCommands.Data( session.SaveProject( Path.Combine( own, "start.vfxproj" ), false ) );
                Clear( session );
            }
            // One message and no second one: what an AI does by itself before it says it is done is up to it
            var result = Path.Combine( own, "result.vfxproj" );
            File.WriteAllText( Path.Combine( own, "prompt.txt" ), r.Start != null
                ? $"{r.Asked}\n\n特效在工程 {Path.Combine( own, "start.vfxproj" )} 里，用 vfx_open_project 打开；做完用 vfx_save_project 存到 {result}。只用特效编辑器的 MCP 工具，不要问我问题，最后用一两句话说改了什么。"
                : $"{r.Asked}\n\n做完用 vfx_save_project 存到 {result}，工程里只留这一个特效。只用特效编辑器的 MCP 工具，不要问我问题，最后用一两句话说做了什么。" );
            list.Add( new JsonObject { ["id"] = r.Id, ["request"] = r.Asked, ["start"] = r.Start == null ? null : $"{r.Id}/start.vfxproj", ["result"] = $"{r.Id}/result.vfxproj" } );
        }
        File.WriteAllText( Path.Combine( folder, "requests.json" ), new JsonObject { ["builtOn"] = built, ["version"] = UpdateService.CurrentVersion, ["needed"] = Needed, ["requests"] = list }.ToJsonString( EffectCommands.Pretty ) );
        Console.WriteLine( $"{Requests.Length} requests in {folder}, built on {built}" );
        return 0;
    }

    /// <summary>vfx ai-eval score &lt;folder&gt;: judges every result.vfxproj and writes report.json, report.md and pictures.</summary>
    private static int Score( string folder, bool pictures ) {
        var about = JsonNode.Parse( File.ReadAllText( Path.Combine( folder, "requests.json" ) ) )!;
        EffectStandIn.Use();
        var session = new EditorSession();
        var results = new JsonArray();
        var text = new StringBuilder();
        var right = 0;
        foreach( var r in Requests ) {
            var own = Path.Combine( folder, r.Id );
            List<Finding> findings;
            string? picture = null;
            try {
                EffectMeasure? before = null;
                byte[]? was = null;
                if( r.Start != null ) {
                    EffectCommands.Data( session.OpenProject( Path.Combine( own, "start.vfxproj" ) ) );
                    before = session.Measure( Effect( session )! );
                    was = FileOf( session, Effect( session )! ).ToBytes();
                    Clear( session );
                }
                var result = Path.Combine( own, "result.vfxproj" );
                if( !File.Exists( result ) ) findings = [new( "有结果 a result", false, "没有保存 result.vfxproj / nothing was saved" )];
                else {
                    EffectCommands.Data( session.OpenProject( result ) );
                    findings = Effect( session ) is { } id ? Judge( r, before, session, id ) : [new( "有结果 a result", false, "工程里没有特效 / no effect in the project" )];
                    if( pictures && Effect( session ) is { } seen ) {
                        picture = "result.png";
                        if( was != null ) session.CompareWith( seen, was );
                        File.WriteAllBytes( Path.Combine( own, picture ), session.Look( seen, was != null ? "begun" : "none" ).Png );
                    }
                }
            }
            catch( Exception e ) when( e is InvalidOperationException or IOException or InvalidDataException or ArgumentException ) { findings = [new( "能打开 can be opened", false, e.Message )]; }
            Clear( session );
            var fine = findings.All( f => f.Fine );
            if( fine ) right++;
            Console.WriteLine( $"{( fine ? "ok  " : "FAIL" )} {r.Id}  {r.Asked}{( fine ? "" : "\n       " + string.Join( "\n       ", findings.Where( f => !f.Fine ).Select( f => $"{f.What}: {f.Measured}" ) ) )}" );
            results.Add( new JsonObject { ["id"] = r.Id, ["request"] = r.Asked, ["right"] = fine, ["findings"] = new JsonArray( [.. findings.Select( f => ( JsonNode )new JsonObject { ["what"] = f.What, ["fine"] = f.Fine, ["measured"] = f.Measured } )] ) } );
            text.AppendLine( $"## {( fine ? "✓" : "✗" )} {r.Id}\n\n> {r.Asked}\n" );
            foreach( var f in findings ) text.AppendLine( $"- {( f.Fine ? "✓" : "✗" )} {f.What}: {f.Measured}" );
            if( picture != null ) text.AppendLine( $"\n{( r.Start != null ? "上排（灰条）之前，下排（绿条）之后 / before above, after below" : "" )}\n\n![{r.Id}]({r.Id}/{picture})" );
            text.AppendLine();
        }
        var passed = right >= Needed;
        File.WriteAllText( Path.Combine( folder, "report.json" ), new JsonObject { ["right"] = right, ["of"] = Requests.Length, ["needed"] = Needed, ["passed"] = passed, ["builtOn"] = about["builtOn"]?.DeepClone(), ["version"] = UpdateService.CurrentVersion, ["results"] = results }.ToJsonString( EffectCommands.Pretty ) );
        File.WriteAllText( Path.Combine( folder, "report.md" ), $"# {right} / {Requests.Length}（需要 needed: {Needed}）\n\n起始特效 starting effects: {about["builtOn"]}。只按预览判断，没有进游戏看 / judged by the preview, not in the game.\n\n{text}" );
        Console.WriteLine( $"ai-eval: {right} of {Requests.Length} right, {Needed} needed: {( passed ? "passed" : "not passed" )}" );
        return passed ? 0 : 1;
    }

    /// <summary>vfx ai-eval check: the judge against itself. What is right passes; doing nothing, half of it or too much does not.</summary>
    private static int Check() {
        var bad = 0;
        Console.WriteLine( $"built on {EffectStandIn.Use()}" );
        var session = new EditorSession();
        foreach( var r in Requests ) {
            List<Finding> Try( Action<EditorSession, string> way ) {
                Clear( session );
                EffectMeasure? before = null;
                var id = "";
                if( r.Start != null ) {
                    id = EffectCommands.Id( EffectCommands.Data( r.Start( session ) ) );
                    before = session.Measure( id );
                }
                way( session, id );
                return Judge( r, before, session, Effect( session )! );
            }
            void Expect( string what, bool right, List<Finding> found ) {
                var fine = found.All( f => f.Fine ) == right;
                if( !fine ) bad++;
                Console.WriteLine( $"{( fine ? "ok  " : "FAIL" )} {r.Id}, {what}: {( right ? "right" : "found out" )}{( fine && right ? "" : " — " + string.Join( "; ", found.Where( f => fine != right || !f.Fine || right ).Where( f => right ? !f.Fine : !fine || !f.Fine ).Select( f => $"{f.What}: {f.Measured}" ) ) )}" );
            }
            Expect( "done", true, Try( r.Right ) );
            if( r.Start != null ) Expect( "left as it was", false, Try( ( _, _ ) => { } ) );
            foreach( var (what, way) in r.Wrong ) Expect( what, false, Try( way ) );
        }
        Clear( session );
        Console.WriteLine( bad == 0 ? "ai-eval: the judge is fine" : $"ai-eval: {bad} problems" );
        return bad == 0 ? 0 : 1;
    }

    public static int Run( List<string> args, bool pictures ) => args switch {
        ["start", var folder] => Start( Path.GetFullPath( folder ) ),
        ["score", var folder] => Score( Path.GetFullPath( folder ), pictures ),
        ["check"] => Check(),
        _ => throw new ArgumentException( "vfx ai-eval start <folder> | score <folder> [--no-pictures] | check" ),
    };
}
