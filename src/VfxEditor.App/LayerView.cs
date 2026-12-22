using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Data.Command;
using VfxEditor.Parsing;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VFXEditor.Formats.AvfxFormat.Curve;
using VfxEditor.Formats.AvfxFormat.Curve;
using VfxEditor.Localization;
using static VfxEditor.AvfxFormat.Enums;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The effect as After Effects lays out a composition: every row of the timeline is a layer with a bar from its start to its
/// end; a layer opens to show its emitter's animated properties and the particles and emitters it makes, each property a
/// row with its keyframes. Bars are moved and trimmed and keyframes moved in time by dragging; the switches at the left
/// show, solo and lock a layer.
/// </summary>
internal sealed class LayerView( EffectSelection selection ) {
    /// <summary>Asks for the graph, with a node chosen (a double click on one of its keyframes).</summary>
    public Action<AvfxNode>? ShowGraph;

    private float PixelsPerFrame, FirstFrame = -2;
    private bool Zoomed, OnlyAnimated;
    /// <summary>The work area (B / N): playback stays between these frames.</summary>
    private int? WorkStart, WorkEnd;
    private int LastFile;
    private readonly HashSet<object> Open = new( ReferenceEqualityComparer.Instance );
    private readonly HashSet<AvfxCurveKey> Picked = new( ReferenceEqualityComparer.Instance );

    private enum Drag { None, Move, Start, End, Keys, Ruler, Pan }
    private Drag Doing;
    private AvfxTimelineItem? Dragged;
    private float DragFrom;

    /// <summary>
    /// One line: a timeline's heading, a layer (a row of a timeline), a particle or emitter it makes, or one of their curves.
    /// Base is the frame their own time counts from.
    /// </summary>
    private sealed record Row( int Depth, string Label, AvfxNode? Node, AvfxTimelineItem Owner, float Base, AvfxTimelineItem? Layer = null, AvfxCurveData? Curve = null, object? Opens = null, bool Heading = false, AvfxCurveBase? Unset = null, string Unit = "", uint Kind = 0, List<(int Time, List<AvfxCurveKey> Keys)>? Summary = null, bool Bold = false, AvfxBase? TargetItem = null );

    // Cached row hierarchy: rebuilt only when file, edits, open state, filter, or language changes.
    private AvfxFile? CachedFile;
    private int CachedChanges = -1, CachedSelectionVersion = -1;
    private bool CachedOnlyAnimated, CachedChinese, RowsDirty = true;
    private List<Row> CachedRows = [];
    private List<float> CachedAllKeys = [];
    private float CachedLength = 30;

    private List<Row> GetRows( AvfxFile file ) {
        var changes = file.Command.Changes;
        if( !RowsDirty && ReferenceEquals( CachedFile, file ) && CachedChanges == changes
            && CachedSelectionVersion == selection.Version && CachedOnlyAnimated == OnlyAnimated && CachedChinese == Gui.Chinese ) {
            return CachedRows;
        }
        CachedFile = file;
        CachedChanges = changes;
        CachedSelectionVersion = selection.Version;
        CachedOnlyAnimated = OnlyAnimated;
        CachedChinese = Gui.Chinese;
        RowsDirty = false;
        Kinds.Clear();
        CachedRows = RowsOf( file );
        CachedAllKeys = [];
        float content = 0;
        foreach( var r in CachedRows ) {
            if( r.Layer != null ) content = MathF.Max( content, r.Base + Math.Max( r.Layer.StartTime.Value, r.Layer.EndTime.Value ) );
            if( r.Curve is { Keys.Count: > 0 } curve ) {
                foreach( var k in curve.Keys ) {
                    var t = r.Base + k.Time.Value;
                    CachedAllKeys.Add( t );
                    if( t > content ) content = t;
                }
            }
        }
        CachedLength = Math.Max( 30, content * 1.15f + 5 );
        return CachedRows;
    }

    private static List<(int Time, List<AvfxCurveKey> Keys)>? GroupSummary( List<AvfxCurveData> curves ) {
        if( curves.Count == 0 ) return null;
        var map = new Dictionary<int, List<AvfxCurveKey>>();
        foreach( var c in curves ) {
            foreach( var k in c.Keys ) {
                var t = ( int )k.Time.Value;
                if( !map.TryGetValue( t, out var list ) ) map[t] = list = [];
                list.Add( k );
            }
        }
        if( map.Count == 0 ) return null;
        var result = new List<(int Time, List<AvfxCurveKey> Keys)>( map.Count );
        foreach( var (t, list) in map ) result.Add( (t, list) );
        return result;
    }

    // ===== Rows =====

    private List<Row> RowsOf( AvfxFile file ) {
        var rows = new List<Row>();
        var timelines = file.Main.Timelines.Where( t => t.Items.Count > 0 ).ToList();
        foreach( var timeline in timelines ) {
            var start = Playback.StartOf( timeline );
            if( timelines.Count > 1 ) rows.Add( new( 0, $"{EffectSelection.NameOf( timeline )}  ·  {Gui.T( "从第¦starts at frame" )} {start}", timeline, timeline.Items[0], start, Heading: true ) );
            foreach( var item in timeline.Items ) {
                AvfxNode? node = ( AvfxNode? )item.EmitterSelect.Selected ?? item.EffectorSelect.Selected;
                var opens = node is AvfxEmitter || node is AvfxEffector && CurveGraph.Sections( node ).Count > 0;
                rows.Add( new( 0, node == null ? Gui.T( "（空）¦(empty)" ) : EffectSelection.NameOf( node ), node, item, start, Layer: item, Opens: opens ? item : null ) );
                if( node is AvfxEmitter emitter && Open.Contains( item ) ) Children( rows, emitter, item, start + item.StartTime.Value, 1, [] );
                else if( node is AvfxEffector && Open.Contains( item ) ) Properties( rows, node, item, start + item.StartTime.Value, 1 );
            }
        }
        return rows;
    }

    private void Children( List<Row> rows, AvfxEmitter emitter, AvfxTimelineItem owner, float start, int depth, HashSet<AvfxNode> seen ) {
        if( depth > 6 || !seen.Add( emitter ) ) return;
        Properties( rows, emitter, owner, start, depth );
        foreach( var entry in emitter.Particles ) {
            if( entry.ParticleSelect.Selected is not { } particle ) continue;
            if( OnlyAnimated && !HasAnimatedCurve( particle ) ) continue;
            rows.Add( new( depth, EffectSelection.NameOf( particle ), particle, owner, start, Opens: particle ) );
            if( Open.Contains( particle ) ) Properties( rows, particle, owner, start, depth + 1 );
        }
        foreach( var entry in emitter.Emitters ) {
            if( entry.EmitterSelect.Selected is not { } child || OnlyAnimated && !Animated( child, depth ) ) continue;
            rows.Add( new( depth, EffectSelection.NameOf( child ), child, owner, start, Opens: child ) );
            if( Open.Contains( child ) ) Children( rows, child, owner, start, depth + 1, seen );
        }
    }

    private static bool HasAnimatedCurve( AvfxNode node ) {
        foreach( var section in CurveGraph.Sections( node ) ) {
            foreach( var item in section.Items ) {
                if( item is AvfxCurveData d ) {
                    if( d.IsAssigned() && d.Keys.Count > 1 ) return true;
                }
                else {
                    foreach( var part in EffectBatch.Children( item ).OfType<AvfxCurveData>() ) {
                        if( part.IsAssigned() && part.Keys.Count > 1 ) return true;
                    }
                }
            }
        }
        return false;
    }

    private readonly Dictionary<AvfxCurveData, uint> Kinds = new( ReferenceEqualityComparer.Instance );


    /// <summary>
    /// Nested property hierarchy matching Data -> Animation -> UV Sets (UV0..3) -> Textures (Color/Normal/Reflection/Distortion/Palette)
    /// with sub-groups for colour (RGB / Brightness / Scale / Random) and multi-axis curves (Value / Random) (#21, #22).
    /// </summary>
    private void Properties( List<Row> rows, AvfxNode node, AvfxTimelineItem owner, float start, int depth ) {
        var sections = CurveGraph.Sections( node );
        CurveGraph.FillColours( node, sections, Kinds );
        var i = 0;
        while( i < sections.Count ) {
            var sec = sections[i];
            if( sec.Category == null ) {
                AddSectionRows( rows, node, sec, owner, start, depth, bold: true );
                i++;
                continue;
            }
            // Group consecutive sections sharing a Category (e.g. "UV 集" or "贴图") under one bold parent row
            var cat = sec.Category;
            var group = new List<CurveGraph.Section>();
            var groupLit = new List<List<AvfxCurveData>>();
            var allLit = new List<AvfxCurveData>();
            while( i < sections.Count && sections[i].Category == cat ) {
                var sub = sections[i++];
                var subLit = SectionLitCurves( sub );
                group.Add( sub );
                groupLit.Add( subLit );
                allLit.AddRange( subLit );
            }
            if( OnlyAnimated && allLit.Count == 0 ) continue;
            var catKey = KeyOf( node, "cat:" + cat );
            if( FirstSeen.Add( catKey ) && allLit.Count > 0 ) Open.Add( catKey );
            if( OnlyAnimated ) Open.Add( catKey );
            rows.Add( new( depth, $"{cat}{( allLit.Count > 0 ? $"  {allLit.Count}" : "" )}", node, owner, start, Opens: catKey, Heading: true, Summary: GroupSummary( allLit ), Bold: true ) );
            if( !Open.Contains( catKey ) ) continue;
            for( var g = 0; g < group.Count; g++ ) AddSectionRows( rows, node, group[g], owner, start, depth + 1, bold: false, precomputedLit: groupLit[g] );
        }
    }

    private List<AvfxCurveData> SectionLitCurves( CurveGraph.Section section ) {
        var list = new List<AvfxCurveData>();
        foreach( var item in section.Items ) CollectLit( item, list );
        return list;
    }

    private void CollectLit( AvfxCurveBase item, List<AvfxCurveData> list ) {
        if( item is AvfxCurveData d ) {
            if( CurveEval.Has( d ) && ( !OnlyAnimated || d.Keys.Count > 1 ) ) list.Add( d );
            return;
        }
        foreach( var child in EffectBatch.Children( item ).OfType<AvfxCurveData>() ) {
            if( CurveEval.Has( child ) && ( !OnlyAnimated || child.Keys.Count > 1 ) ) list.Add( child );
        }
    }

    private void AddSectionRows( List<Row> rows, AvfxNode node, CurveGraph.Section section, AvfxTimelineItem owner, float start, int depth, bool bold, List<AvfxCurveData>? precomputedLit = null ) {
        var lit = precomputedLit ?? SectionLitCurves( section );
        if( OnlyAnimated && lit.Count == 0 ) return;
        var secKey = KeyOf( node, "sec:" + ( section.Category ?? "" ) + "/" + section.Title );
        if( FirstSeen.Add( secKey ) && lit.Count > 0 ) Open.Add( secKey );
        if( OnlyAnimated ) Open.Add( secKey );
        var countLabel = lit.Count > 0 ? $"  {lit.Count} / {section.Items.Count}" : $"  {section.Items.Count}";
        rows.Add( new( depth, section.Title + countLabel, node, owner, start, Opens: secKey, Heading: true, Summary: GroupSummary( lit ), Bold: bold ) );
        if( !Open.Contains( secKey ) ) return;

        foreach( var item in section.Items ) {
            AddCurveItem( rows, node, section, item, owner, start, depth + 1 );
        }
    }

    private void AddCurveItem( List<Row> rows, AvfxNode node, CurveGraph.Section section, AvfxCurveBase item, AvfxTimelineItem owner, float start, int depth ) {
        // Single-axis curve (AvfxCurve1Axis / AvfxCurveData)
        if( item is AvfxCurveData single ) {
            AddLeafCurve( rows, node, single, UiText.Text( single.Name ), owner, start, depth, item );
            return;
        }

        var itemLit = new List<AvfxCurveData>();
        CollectLit( item, itemLit );
        if( OnlyAnimated && itemLit.Count == 0 ) return;

        // Composite curves: AvfxCurveColor, AvfxCurve3Axis, AvfxCurve2Axis (#22)
        var itemKey = KeyOf( node, $"item:{section.Title}/{item.Name}" );
        if( OnlyAnimated ) Open.Add( itemKey );
        rows.Add( new( depth, UiText.Text( item.Name ), node, owner, start, Opens: itemKey, Heading: true, Summary: GroupSummary( itemLit ), TargetItem: item ) );
        if( !Open.Contains( itemKey ) ) return;

        if( item is AvfxCurveColor col ) {
            AddLeafCurve( rows, node, col.RGB, "RGB", owner, start, depth + 1, col );
            AddSubGroup( rows, node, itemKey, "亮度¦Brightness", [(col.A, "A"), (col.Bri, Gui.T( "亮度¦Brightness" ))], owner, start, depth + 1, col );
            AddSubGroup( rows, node, itemKey, "缩放¦Scale", [(col.SclR, "R"), (col.SclG, "G"), (col.SclB, "B"), (col.SclA, "A")], owner, start, depth + 1, col );
            AddSubGroup( rows, node, itemKey, "随机¦Random", [
                (col.RanR, Gui.T( "随机 R¦Random R" )), (col.RanG, Gui.T( "随机 G¦Random G" )), (col.RanB, Gui.T( "随机 B¦Random B" )),
                (col.RanA, Gui.T( "随机 A¦Random A" )), (col.RBri, Gui.T( "随机亮度¦Random Bright" )),
            ], owner, start, depth + 1, col );
        }
        else if( item is AvfxCurve3Axis c3 ) {
            AddSubGroup( rows, node, itemKey, "值¦Value", [(c3.X, "X"), (c3.Y, "Y"), (c3.Z, "Z")], owner, start, depth + 1, c3 );
            AddSubGroup( rows, node, itemKey, "随机¦Random", [(c3.RX, Gui.T( "随机 X¦Random X" )), (c3.RY, Gui.T( "随机 Y¦Random Y" )), (c3.RZ, Gui.T( "随机 Z¦Random Z" ))], owner, start, depth + 1, c3 );
        }
        else if( item is AvfxCurve2Axis c2 ) {
            AddSubGroup( rows, node, itemKey, "值¦Value", [(c2.X, "X"), (c2.Y, "Y")], owner, start, depth + 1, c2 );
            AddSubGroup( rows, node, itemKey, "随机¦Random", [(c2.RX, Gui.T( "随机 X¦Random X" )), (c2.RY, Gui.T( "随机 Y¦Random Y" ))], owner, start, depth + 1, c2 );
        }
        else {
            foreach( var child in EffectBatch.Children( item ).OfType<AvfxCurveData>() ) {
                AddLeafCurve( rows, node, child, UiText.Text( child.Name ), owner, start, depth + 1, item );
            }
        }
    }

    private void AddSubGroup( List<Row> rows, AvfxNode node, object parentKey, string title, (AvfxCurveData Curve, string Label)[] children, AvfxTimelineItem owner, float start, int depth, AvfxBase parentItem ) {
        var lit = new List<AvfxCurveData>();
        foreach( var (c, _) in children ) if( CurveEval.Has( c ) && ( !OnlyAnimated || c.Keys.Count > 1 ) ) lit.Add( c );
        if( OnlyAnimated && lit.Count == 0 ) return;
        var subKey = KeyOf( node, $"{parentKey.GetHashCode()}/{title}" );
        if( OnlyAnimated ) Open.Add( subKey );
        rows.Add( new( depth, Gui.T( title ), node, owner, start, Opens: subKey, Heading: true, Summary: GroupSummary( lit ) ) );
        if( !Open.Contains( subKey ) ) return;
        foreach( var (curve, label) in children ) AddLeafCurve( rows, node, curve, label, owner, start, depth + 1, parentItem );
    }

    private void AddLeafCurve( List<Row> rows, AvfxNode node, AvfxCurveData curve, string label, AvfxTimelineItem owner, float start, int depth, AvfxBase parentItem ) {
        var lit = CurveEval.Has( curve );
        if( OnlyAnimated && ( !lit || curve.Keys.Count <= 1 ) ) return;
        if( lit ) {
            rows.Add( new( depth, label, node, owner, start, Curve: curve, Unit: CurveGraph.UnitOf( curve, parentItem as AvfxCurveBase ).Trim(), TargetItem: parentItem ) );
        }
        else {
            rows.Add( new( depth, label, node, owner, start, Unset: curve, TargetItem: parentItem ) );
        }
    }

    private int SeenJumpSeq;
    private AvfxBase? JumpHighlight;
    private bool ScrollToJump;

    /// <summary>Opens every layer, category, section and composite parent leading to a curve picked in the right editor (#12).</summary>
    private void JumpToItem( AvfxFile file, AvfxNode node, AvfxBase item ) {
        OnlyAnimated = false;
        Reveal( file, node );
        foreach( var section in CurveGraph.Sections( node ) ) {
            var match = section.Items.FirstOrDefault( c => ReferenceEquals( c, item ) || EffectBatch.Children( c ).Contains( item ) );
            if( match == null ) continue;
            if( section.Category != null ) Open.Add( KeyOf( node, "cat:" + section.Category ) );
            Open.Add( KeyOf( node, "sec:" + ( section.Category ?? "" ) + "/" + section.Title ) );
            if( match is not AvfxCurveData ) {
                var itemKey = KeyOf( node, $"item:{section.Title}/{match.Name}" );
                Open.Add( itemKey );
                if( match is AvfxCurveColor ) {
                    Open.Add( KeyOf( node, $"{itemKey.GetHashCode()}/亮度¦Brightness" ) );
                    Open.Add( KeyOf( node, $"{itemKey.GetHashCode()}/缩放¦Scale" ) );
                    Open.Add( KeyOf( node, $"{itemKey.GetHashCode()}/随机¦Random" ) );
                }
                else if( match is AvfxCurve3Axis or AvfxCurve2Axis ) {
                    Open.Add( KeyOf( node, $"{itemKey.GetHashCode()}/值¦Value" ) );
                    Open.Add( KeyOf( node, $"{itemKey.GetHashCode()}/随机¦Random" ) );
                }
            }
            break;
        }
        JumpHighlight = item;
        PickedRow = item as AvfxCurveData;
        ScrollToJump = true;
        RowsDirty = true;
    }

    private object KeyOf( AvfxNode node, string name ) {
        if( !UnsetKeys.TryGetValue( (node, name), out var key ) ) UnsetKeys[(node, name)] = key = new object();
        return key;
    }

    private readonly HashSet<object> FirstSeen = new( ReferenceEqualityComparer.Instance );
    private readonly Dictionary<(AvfxNode, string), object> UnsetKeys = [];

    /// <summary>A row locked here (its layer) or in the outliner (its node).</summary>
    private bool IsLocked( Row row ) => selection.LockedLayers.Contains( row.Owner ) || row.Node != null && selection.Locked.Contains( row.Node );

    // ===== Following the selection =====

    private AvfxNode? Revealed;
    /// <summary>The property whose settings (before and after its keys, random type) the right-click menu shows.</summary>
    private AvfxCurveData? OptionsFor;
    private AvfxCurveData? PickedRow;

    /// <summary>Opens the layers and emitters on the way to a node, and the node itself, so its rows are in sight.</summary>
    private void Reveal( AvfxFile file, AvfxNode target ) {
        if( target is not ( AvfxParticle or AvfxEmitter ) ) return;
        foreach( var timeline in file.Main.Timelines ) foreach( var item in timeline.Items ) {
            if( item.EmitterSelect.Selected is not { } root ) continue;
            var path = new List<AvfxEmitter>();
            if( !Find( root, target, path, 0 ) ) continue;
            Open.Add( item );
            foreach( var emitter in path ) Open.Add( emitter );
            Open.Add( target );
            OnlyAnimated = false; // a node without keys yet would be hidden
            RowsDirty = true;
        }
    }

    private static bool Find( AvfxEmitter emitter, AvfxNode target, List<AvfxEmitter> path, int depth ) {
        if( emitter == target ) return true;
        if( depth > 6 ) return false;
        if( emitter.Particles.Any( p => p.ParticleSelect.Selected == target ) ) return true;
        foreach( var entry in emitter.Emitters ) {
            if( entry.EmitterSelect.Selected is not { } child || child == emitter ) continue;
            path.Add( child );
            if( Find( child, target, path, depth + 1 ) ) return true;
            path.RemoveAt( path.Count - 1 );
        }
        return false;
    }

    // ===== Drawing =====

    public void Draw( AvfxFile file ) {
        var id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( file );
        if( id != LastFile ) {
            (LastFile, Zoomed) = (id, false);
            Open.Clear();
            FirstSeen.Clear();
            UnsetKeys.Clear();
            Picked.Clear();
            (WorkStart, WorkEnd) = (null, null);
            Revealed = null;
            RowsDirty = true;
            // Auto-expand the first few emitter/effector layers so the AE timeline shows particle bars immediately on open.
            var expanded = 0;
            foreach( var tl in file.Main.Timelines ) {
                foreach( var item in tl.Items ) {
                    if( item.EmitterSelect.Selected != null || item.EffectorSelect.Selected != null ) {
                        Open.Add( item );
                        if( ++expanded >= 4 ) break;
                    }
                }
                if( expanded >= 4 ) break;
            }
        }
        // The node picked in the outliner, the graph or the preview: its layer opens down to it
        if( selection.Active is { } active && !ReferenceEquals( active, Revealed ) ) {
            Revealed = active;
            Reveal( file, active );
        }
        // A property picked in the right-side Data/Animation/UV/Texture editor jumps straight to its row (#12)
        if( Playback.JumpToTimelineSeq != SeenJumpSeq ) {
            SeenJumpSeq = Playback.JumpToTimelineSeq;
            if( Playback.JumpToTimeline is { } jump ) JumpToItem( file, jump.Node, jump.Item );
        }
        KeepInWorkArea();
        var io = ImGui.GetIO();
        var scale = ImGuiHelpers.GlobalScale;
        var rows = GetRows( file );
        if( rows.Count == 0 ) { Gui.TextDisabled( "这个特效的时间轴是空的¦This effect's timeline is empty" ); return; }
        var length = CachedLength;

        Header( file, rows );

        var head = MathF.Min( 380 * scale, MathF.Max( 300 * scale, ImGui.GetContentRegionAvail().X * 0.32f ) );
        var ruler = ImGui.GetFrameHeight();
        var line = ImGui.GetFrameHeight();
        var corner = ImGui.GetCursorScreenPos();
        var size = Vector2.Max( ImGui.GetContentRegionAvail(), new Vector2( 300, 100 ) );
        if( !Zoomed || PixelsPerFrame <= 0 ) (PixelsPerFrame, FirstFrame) = (( size.X - head - 16 ) / ( length + 4 ), -2);
        float X( float frame ) => corner.X + head + ( frame - FirstFrame ) * PixelsPerFrame;
        float FrameAt( float x ) => FirstFrame + ( x - corner.X - head ) / PixelsPerFrame;
        var draw = ImGui.GetWindowDrawList();

        // The ruler: click or drag to move the time; the wheel zooms
        ImGui.InvisibleButton( "##ruler", new Vector2( size.X, ruler ), ImGuiButtonFlags.MouseButtonLeft );
        var overRuler = ImGui.IsItemHovered();
        if( ImGui.IsItemActive() ) Playback.Host?.Seek( Math.Max( 0, ( int )MathF.Round( FrameAt( io.MousePos.X ) ) ) );
        draw.AddRectFilled( corner, corner + new Vector2( size.X, ruler ), Playback.AutoKey ? 0xFF281C24 : 0xFF1D1D1D ); // AE topbar graphite / dark red while recording
        draw.AddLine( corner + new Vector2( 0, ruler - 1 ), corner + new Vector2( size.X, ruler - 1 ), 0xFF343434 );
        var step = Playback.RulerStep( PixelsPerFrame );
        // Small ticks between the numbered ones: every frame when there is room, else a fifth or a half of a step
        var minor = PixelsPerFrame >= 6 ? 1 : new[] { step / 5, step / 3, step / 2 }.FirstOrDefault( m => m >= 1 && step % m == 0 && m * PixelsPerFrame >= 6 );
        draw.PushClipRect( new Vector2( corner.X + head, corner.Y ), corner + new Vector2( size.X, ruler ), true );
        if( minor > 0 && minor < step )
            for( var f = ( int )MathF.Floor( FirstFrame / minor ) * minor; X( f ) < corner.X + size.X; f += minor ) {
                if( f % step == 0 ) continue;
                var tall = step % 2 == 0 && f % ( step / 2 ) == 0 && step / 2 > minor;
                draw.AddLine( new Vector2( X( f ), corner.Y + ruler * ( tall ? 0.62f : 0.76f ) ), new Vector2( X( f ), corner.Y + ruler ), tall ? 0xFF555555 : 0xFF3E3E3E );
            }
        for( var f = ( int )MathF.Floor( FirstFrame / step ) * step; X( f ) < corner.X + size.X; f += step ) {
            draw.AddLine( new Vector2( X( f ), corner.Y + ruler * 0.45f ), new Vector2( X( f ), corner.Y + ruler ), 0xFF707070 );
            draw.AddText( new Vector2( X( f ) + 3, corner.Y + 1 ), 0xFF989898, Playback.Tick( f ) );
        }
        if( WorkStart != null || WorkEnd != null ) {
            var w0 = X( WorkStart ?? 0 );
            var w1 = X( WorkEnd ?? length );
            draw.AddRectFilled( new Vector2( w0, corner.Y + ruler * 0.68f ), new Vector2( w1, corner.Y + ruler ), 0xB0EB8026 );
        }
        draw.PopClipRect();
        draw.AddText( new Vector2( corner.X + 8, corner.Y + 2 ), 0xFF909090, Gui.T( OnlyAnimated ? "只显示有动画的属性 (U)¦Animated only (U)" : "👁 ● 🔒   图层、绑定与属性¦Layers & properties" ) );

        // The rows, scrolling under the ruler
        ImGui.BeginChild( "##rows", new Vector2( size.X, 0 ), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollWithMouse );
        var rowsDraw = ImGui.GetWindowDrawList();
        var top = ImGui.GetCursorScreenPos();
        var areaHeight = ImGui.GetContentRegionAvail().Y;
        var scrollY = ImGui.GetScrollY();
        var visTop = top.Y + scrollY - line;
        var visBottom = top.Y + scrollY + areaHeight + line;
        var moved = Doing is Drag.Move or Drag.Start or Drag.End or Drag.Keys && ImGui.IsMouseDown( ImGuiMouseButton.Left ) ? MathF.Round( ( io.MousePos.X - DragFrom ) / PixelsPerFrame ) : 0;
        var hoverAny = false;
        var allKeys = CachedAllKeys;
        KeyAt.Clear();
        for( var r = 0; r < rows.Count; r++ ) {
            var row = rows[r];
            var y = ImGui.GetCursorScreenPos().Y;
            var isJump = JumpHighlight != null && ( ReferenceEquals( row.TargetItem, JumpHighlight ) || ReferenceEquals( row.Curve, JumpHighlight ) || ReferenceEquals( row.Unset, JumpHighlight ) );
            if( ScrollToJump && isJump ) {
                ImGui.SetScrollHereY( 0.35f );
                ScrollToJump = false;
            }
            if( ( y + line < visTop || y > visBottom ) && !isJump && Typing != row.Curve && Dragged != row.Layer ) {
                ImGui.Dummy( new Vector2( size.X, line ) );
                continue;
            }
            ImGui.PushID( r );
            ImGui.InvisibleButton( "##row", new Vector2( size.X, line ), ImGuiButtonFlags.MouseButtonLeft );
            var hovered = ImGui.IsItemHovered();
            var clicked = ImGui.IsItemClicked( ImGuiMouseButton.Left );
            var twice = hovered && ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left );
            ImGui.PopID();
            hoverAny |= hovered;
            if( hovered && row.Curve != null && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) ) { OptionsFor = row.Curve; ImGui.OpenPopup( "##curveoptions" ); }

            var a = new Vector2( corner.X, y );
            var chosen = row.Node != null && selection.Has( row.Node ) && row.Curve == null && row.Unset == null && !row.Heading;
            // AE Dark row palette (ABGR): Selected #1F3B5C, Bold heading #1D1D1D, alternating #212121 / #252525
            uint background = isJump ? 0xFF5C421F : row.Heading ? ( row.Bold ? 0xFF1D1D1D : 0xFF282828 ) : chosen || row.Curve != null && row.Curve == PickedRow ? 0xFF5C3B1F : r % 2 == 0 ? 0xFF212121 : 0xFF252525;
            rowsDraw.AddRectFilled( a, a + new Vector2( size.X, line ), background );
            var shown = row.Owner.Enabled.Value != false || !row.Owner.Enabled.IsAssigned();
            var locked = IsLocked( row );
            var textColour = shown ? row.Curve != null ? 0xFFCCCCCC : 0xFFEFEFEF : 0xFF707070;

            // Switches: show, solo, lock (layers only) + AE Layer Label Color Square
            var icon = line;
            if( row.Layer != null ) {
                Switch( rowsDraw, a, 0, FontAwesomeIcon.Eye, shown, 0xFFE0E0E0 );
                Switch( rowsDraw, a, 1, FontAwesomeIcon.DotCircle, AvfxRuntime.Soloed.Contains( row.Layer ), 0xFFF59C4B );
                Switch( rowsDraw, a, 2, FontAwesomeIcon.Lock, locked, 0xFFE0E0E0 );
            }
            var indent = a.X + icon * 3 + 6 + row.Depth * 14 * scale;
            if( row.Opens != null ) rowsDraw.AddText( new Vector2( indent, y + 2 ), 0xFFA0A0A0, ( Open.Contains( row.Opens ) ? FontAwesomeIcon.CaretDown : FontAwesomeIcon.CaretRight ).ToIconString() );
            var labelX = indent + 14 * scale;
            // Draw AE colored layer label square for Node rows (Emitter=amber, Particle=cyan, Effector=orchid, Timeline=lavender)
            if( row.Node != null && row.Curve == null && row.Unset == null && !row.Heading ) {
                var sqCol = row.Node switch {
                    AvfxEmitter => 0xFF5A9FE0u,   // #E09F5A AE Sandstone
                    AvfxParticle => 0xFFE8A84Fu,  // #4FA8E8 AE Aqua
                    AvfxEffector => 0xFFCE6BC7u,  // #C76BCE AE Orchid
                    AvfxTimeline => 0xFFE88C8Fu,  // #8F8CE8 AE Lavender
                    _ => 0xFF7EB338u,             // #38B37E AE Seafoam
                };
                var sqSize = 8 * scale;
                var sqPos = new Vector2( labelX, y + ( line - sqSize ) / 2 );
                rowsDraw.AddRectFilled( sqPos, sqPos + new Vector2( sqSize, sqSize ), shown ? sqCol : 0xFF505050, 2 );
                labelX += sqSize + 5 * scale;
            }
            var labelAt = new Vector2( labelX, y + ( line - ImGui.GetTextLineHeight() ) / 2 );
            rowsDraw.PushClipRect( a, new Vector2( a.X + head - 4, y + line ), true );
            if( row.Curve != null ) {
                // The value now, as After Effects shows it beside the property
                var now = Playback.Host?.Frame ?? 0;
                var current = Shown( row.Curve, CurveEval.Eval( row.Curve, now - row.Base, 0 ) );
                var scrubbing = Scrub?.Curve == row.Curve;
                var value = row.Curve.IsColor ? "" : $"{( scrubbing ? Scrub!.Value.Now : current ):0.###}";
                rowsDraw.AddText( labelAt, textColour, row.Label );
                var unitText = row.Curve.IsColor ? "" : row.Unit;
                var unitWidth = unitText.Length == 0 ? 0 : ImGui.CalcTextSize( unitText ).X + 3 * scale;
                if( unitText.Length > 0 ) rowsDraw.AddText( new Vector2( a.X + head - 26 * scale - ImGui.CalcTextSize( unitText ).X, labelAt.Y ), 0xFF707070, unitText );
                var valueRight = a.X + head - 26 * scale - unitWidth;
                var valueLeft = valueRight - MathF.Max( ImGui.CalcTextSize( value ).X, 36 * scale );
                var overValue = !row.Curve.IsColor && hovered && io.MousePos.X >= valueLeft && io.MousePos.X <= valueRight && !locked;
                if( overValue || scrubbing ) ImGui.SetMouseCursor( ImGuiMouseCursor.ResizeEw );
                if( Typing == row.Curve ) Typed( file, row, new Vector2( valueLeft - 20 * scale, y + 1 ), valueRight - valueLeft + 20 * scale, line - 2 );
                else {
                    rowsDraw.AddText( new Vector2( valueRight - ImGui.CalcTextSize( value ).X, labelAt.Y ), overValue || scrubbing ? 0xFF8AD0FF : 0xFF5AB4F0, value );
                    if( overValue || scrubbing ) rowsDraw.AddLine( new Vector2( valueRight - ImGui.CalcTextSize( value ).X, labelAt.Y + ImGui.GetTextLineHeight() ), new Vector2( valueRight, labelAt.Y + ImGui.GetTextLineHeight() ), 0x808AD0FF );
                }
                if( overValue && Scrub == null && Doing == Drag.None ) Gui.SetTooltip( Gui.T( "左右拖动改数值，按住 Shift 变快、按住 Ctrl 变慢，单击输入。没有动画时改整条的值；有动画时改当前帧的关键帧，没有就加一个¦Drag left or right to change (hold Shift for faster, Ctrl for slower), click to type. Not animated: the one value; animated: the key at the current frame, added if needed" ) + ( CurveGraph.UnitNote( unitText ) is { } note ? "\n" + note : "" ) );
                if( clicked && overValue && Doing == Drag.None && Scrub == null ) { Scrub = (row.Curve, row.Base, current, current, io.MousePos.X, false); clicked = false; }
                if( row.Curve.IsColor ) {
                    // A colour: a swatch of the colour now; a click opens the picker
                    var colourNow = CurveEval.EvalColor( row.Curve, now - row.Base, Vector3.One );
                    var s0 = new Vector2( valueRight - 40 * scale, y + 4 );
                    var s1 = new Vector2( valueRight, y + line - 4 );
                    var overSwatch = hovered && io.MousePos.X >= s0.X && io.MousePos.X <= s1.X && !locked;
                    var shownColour = Vector3.Clamp( colourNow, Vector3.Zero, Vector3.One );
                    rowsDraw.AddRectFilled( s0, s1, ImGui.ColorConvertFloat4ToU32( new Vector4( shownColour, 1 ) ), 2 );
                    rowsDraw.AddRect( s0, s1, overSwatch ? 0xFFFFFFFF : 0xFF808080, 2 );
                    if( overSwatch && Doing == Drag.None ) Gui.SetTooltip( Gui.T( "点击打开取色器：改当前帧的颜色（没有关键帧就加一个）¦Click for the colour picker: the colour at the current frame (a key is added if needed)" ) );
                    if( clicked && overSwatch && Doing == Drag.None ) {
                        Colour = (row.Curve, row.Base, Snapshot( row.Curve ), colourNow, colourNow);
                        ImGui.OpenPopup( "##colour" );
                        clicked = false;
                    }
                }
                // After Effects' keyframe button: filled when there is a key at the current frame
                var button = new Vector2( a.X + head - 13 * scale, y + line / 2 );
                var here = row.Curve.Keys.Any( k => k.Time.Value == now - ( int )row.Base );
                var overButton = hovered && Vector2.Distance( button, io.MousePos ) < 8 * scale;
                if( here ) Diamond( rowsDraw, button, 5 * scale, overButton ? 0xFFFFFFFF : 0xFF40C8FF );
                else rowsDraw.AddQuad( button - new Vector2( 0, 5 * scale ), button + new Vector2( 5 * scale, 0 ), button + new Vector2( 0, 5 * scale ), button - new Vector2( 5 * scale, 0 ), overButton ? 0xFFFFFFFF : 0xFF909090, 1.5f );
                if( overButton && Doing == Drag.None ) Gui.SetTooltip( here ? "删除当前帧的关键帧¦Remove the key at the current frame" : "在当前帧加关键帧（值不变）¦Add a key at the current frame (keeping the value)" );
            }
            else if( row.Unset != null ) {
                rowsDraw.AddText( labelAt, 0xFF808080, row.Label );
                rowsDraw.AddText( new Vector2( a.X + head - 20 * scale, labelAt.Y ), hovered ? 0xFF40C8FF : 0xFF606060, FontAwesomeIcon.Stopwatch.ToIconString() );
                if( hovered && Doing == Drag.None ) Gui.SetTooltip( "单击开始给这个属性 K 帧（在开头加一个不改变效果的关键帧）¦Click to start keying this property (a key at the start that changes nothing)" );
            }
            else if( row.Bold ) {
                rowsDraw.AddText( labelAt, 0xFFF59C4B, row.Label );
                rowsDraw.AddText( labelAt + new Vector2( 0.7f, 0 ), 0xFFF59C4B, row.Label );
            }
            else {
                rowsDraw.AddText( labelAt, row.Heading ? 0xFFE8A84F : textColour, row.Label );
                // Show AE-style Parent / Binder link tag on right side of layer column
                if( row.Layer is { BinderSelect.Selected: { } binder } ) {
                    var bTag = EffectSelection.NameOf( binder );
                    var bw = ImGui.CalcTextSize( bTag ).X;
                    var bx = a.X + head - bw - 10 * scale;
                    if( bx > labelAt.X + ImGui.CalcTextSize( row.Label ).X + 12 * scale ) {
                        rowsDraw.AddRectFilled( new Vector2( bx - 4, y + 2 ), new Vector2( bx + bw + 4, y + line - 2 ), 0xFF161616, 3 );
                        rowsDraw.AddText( new Vector2( bx, labelAt.Y ), 0xFF7EB338, bTag );
                    }
                }
            }
            rowsDraw.PopClipRect();
            // Vertical splitter between layer columns and track area
            rowsDraw.AddLine( new Vector2( corner.X + head - 1, y ), new Vector2( corner.X + head - 1, y + line ), 0xFF333333 );

            // Bars and keyframes
            rowsDraw.PushClipRect( new Vector2( corner.X + head, y ), new Vector2( corner.X + size.X, y + line ), true );
            AvfxCurveKey? keyUnder = null;
            var barPart = Drag.None;
            if( row.Layer is { } layer ) {
                var (start, end) = (( float )layer.StartTime.Value, ( float )layer.EndTime.Value);
                var endless = end < 0;
                if( endless ) end = length + 10;
                if( Dragged == layer ) {
                    if( Doing == Drag.Move ) (start, end) = (Math.Max( 0, start + moved ), endless ? end : end + moved);
                    else if( Doing == Drag.Start ) start = Math.Clamp( start + moved, 0, end - 1 );
                    else if( Doing == Drag.End ) end = Math.Max( start + 1, end + moved );
                }
                // AE pastel-saturated layer duration bars (ABGR): Emitter=Sandstone, Effector=Orchid, Particle=Aqua
                var colour = row.Node != null && selection.LabelOf( row.Node ) is var label and not 0 ? label : row.Node is AvfxEffector ? 0xDD642E5Eu : 0xDD305B82u;
                var border = row.Node is AvfxEffector ? 0xFFCE6BC7u : 0xFF5A9FE0u;
                if( !shown ) { colour = 0xFF3A3A3A; border = 0xFF505050; }
                var b0 = new Vector2( X( row.Base + start ), y + 2 );
                var b1 = new Vector2( X( row.Base + end ), y + line - 2 );
                rowsDraw.AddRectFilled( b0, b1, colour, 3 );
                rowsDraw.AddRect( b0, b1, chosen ? 0xFFFFFFFFu : border, 3, 0, chosen ? 1.5f : 1f );
                if( endless ) rowsDraw.AddText( new Vector2( b1.X - 40, y + 2 ), 0xA0FFFFFF, "→ ∞" );
                rowsDraw.AddRectFilled( b0, new Vector2( b0.X + 3, b1.Y ), 0x70FFFFFF );
                if( !endless ) rowsDraw.AddRectFilled( new Vector2( b1.X - 3, b0.Y ), b1, 0x70FFFFFF );
                if( hovered && io.MousePos.X > corner.X + head && !locked ) {
                    if( MathF.Abs( io.MousePos.X - b0.X ) < 5 ) barPart = Drag.Start;
                    else if( !endless && MathF.Abs( io.MousePos.X - b1.X ) < 5 ) barPart = Drag.End;
                    else if( io.MousePos.X > b0.X && io.MousePos.X < b1.X ) barPart = Drag.Move;
                    if( barPart is Drag.Start or Drag.End ) ImGui.SetMouseCursor( ImGuiMouseCursor.ResizeEw );
                    else if( barPart == Drag.Move ) ImGui.SetMouseCursor( ImGuiMouseCursor.Hand );
                    if( barPart != Drag.None && Doing == Drag.None )
                        Gui.SetTooltip( $"{row.Label}  ·  {layer.StartTime.Value} – {( layer.EndTime.Value < 0 ? "∞" : layer.EndTime.Value )}\n" + Gui.T( "拖动移动，拖两端裁剪；Alt+[ / Alt+] 把开始 / 结束设到当前帧¦Drag to move, drag an end to trim; Alt+[ / Alt+] set the start / end to the current frame" ) );
                }
            }
            else if( row.Summary is { Count: > 0 } summary ) {
                // A part's keys together, as Spine's dopesheet sums up a bone: one small mark at each frame any of them has a key
                var r0 = MathF.Min( 4, line / 2 - 3 );
                var half = new Vector2( r0 * 0.6f, r0 );
                foreach( var (time, keys) in summary ) {
                    var cx = X( row.Base + time );
                    if( cx < corner.X + head - 8 || cx > corner.X + size.X + 8 ) continue;
                    var centre = new Vector2( cx, y + line / 2 );
                    var allPicked = true;
                    foreach( var k in keys ) if( !Picked.Contains( k ) ) { allPicked = false; break; }
                    rowsDraw.AddRectFilled( centre - half, centre + half, allPicked ? 0xFF40C8FF : 0xFFB0B0B0, 1 );
                }
            }
            else if( row.Curve != null ) {
                // The layer's span, faintly, behind the keys
                var span0 = X( row.Base );
                rowsDraw.AddRectFilled( new Vector2( span0, y + line / 2 - 1 ), new Vector2( corner.X + size.X, y + line / 2 + 1 ), 0x30FFFFFF );
                foreach( var key in row.Curve.Keys ) {
                    var at = row.Base + key.Time.Value + ( Picked.Contains( key ) && Doing == Drag.Keys ? moved : 0 );
                    var centre = new Vector2( X( at ), y + line / 2 );
                    var near = hovered && Vector2.Distance( centre, io.MousePos ) < 7;
                    if( near ) keyUnder = key;
                    KeyMark( rowsDraw, centre, MathF.Min( 6, line / 2 - 2 ), key, Kinds.GetValueOrDefault( row.Curve, 0xFFC8C8C8 ), Picked.Contains( key ), near );
                    if( !locked ) KeyAt.Add( (centre, key) );
                }
                if( keyUnder != null && Doing == Drag.None ) Gui.SetTooltip( $"{row.Label}  ·  {Gui.T( "帧¦frame" )} {keyUnder.Time.Value}  ·  {( row.Curve.IsColor ? $"{keyUnder.Data.Value.X:0.##}, {keyUnder.Data.Value.Y:0.##}, {keyUnder.Data.Value.Z:0.##}" : $"{Shown( row.Curve, keyUnder.Data.Value.Z ):0.###}" )}\n" + Gui.T( "拖动改时间，Shift 多选，双击在图表里打开¦Drag to move in time, Shift picks more, double click opens the graph" ) );
            }
            rowsDraw.PopClipRect();

            // What a click does where
            if( clicked && Doing == Drag.None ) {
                var x = io.MousePos.X - a.X;
                if( row.Layer != null && x < icon * 3 ) Toggle( file, row.Layer, ( int )( x / icon ) );
                else if( row.Curve != null && !IsLocked( row ) && MathF.Abs( io.MousePos.X - ( a.X + head - 13 * scale ) ) < 8 * scale ) KeyHere( file, row, Playback.Host?.Frame ?? 0 );
                else if( row.Unset != null && !IsLocked( row ) ) {
                    if( x < head ) { Stopwatches.Toggle( file, row.Unset, false, selection ); if( row.Node != null ) selection.Set( [row.Node] ); }
                }
                else if( x < head ) {
                    if( row.Opens != null && ( io.MousePos.X < indent + 14 * scale || row.Heading ) ) { if( !Open.Remove( row.Opens ) ) Open.Add( row.Opens ); RowsDirty = true; }
                    else if( row.Node != null && row.Heading == false ) {
                        selection.Click( row.Node, io.KeyCtrl || io.KeyShift );
                        if( !io.KeyCtrl && !io.KeyShift ) file.SelectItem( row.Node );
                        if( row.Curve != null ) { Playback.JumpTo( row.Node, row.Curve ); PickedRow = row.Curve; } // the settings on the right go to it
                    }
                    if( row.Opens != null && twice && !row.Heading ) { if( !Open.Remove( row.Opens ) ) Open.Add( row.Opens ); RowsDirty = true; }
                }
                else if( keyUnder != null && !IsLocked( row ) ) {
                    if( io.KeyShift ) { if( !Picked.Remove( keyUnder ) ) Picked.Add( keyUnder ); }
                    else if( !Picked.Contains( keyUnder ) ) { Picked.Clear(); Picked.Add( keyUnder ); }
                    (Doing, DragFrom) = (Drag.Keys, io.MousePos.X);
                    if( row.Node != null && !selection.Has( row.Node ) ) selection.Set( [row.Node] );
                }
                else if( barPart != Drag.None ) {
                    (Doing, Dragged, DragFrom) = (barPart, row.Layer, io.MousePos.X);
                    if( row.Node != null ) { selection.Set( [row.Node] ); file.SelectItem( row.Node ); }
                }
                else {
                    var frame = Math.Max( 0, ( int )MathF.Round( FrameAt( io.MousePos.X ) ) );
                    if( twice ) Playback.Host?.Seek( frame );
                    else (BoxFrom, BoxFrame) = (io.MousePos, frame); // a click moves the time when let go; a drag picks keys with a box
                    // A double click on a property's row adds a key there
                    if( twice && row.Curve != null && !IsLocked( row ) && frame >= row.Base ) KeyHere( file, row, frame, add: true );
                }
            }
            if( twice && keyUnder != null && row.Node != null ) ShowGraph?.Invoke( row.Node );
        }
        DrawColourPicker( file );
        UpdateBox( rowsDraw );
        if( ImGui.BeginPopup( "##curveoptions" ) ) {
            if( OptionsFor != null ) Stopwatches.Options( OptionsFor );
            ImGui.EndPopup();
        }
        UpdateScrub( file );
        var contentBottom = ImGui.GetCursorScreenPos().Y;
        {
            // Faint lines down from the numbered ticks, so keys can be read against the time
            var y0 = top.Y + ImGui.GetScrollY();
            var y1 = MathF.Max( contentBottom, y0 + areaHeight );
            rowsDraw.PushClipRect( new Vector2( corner.X + head, y0 ), new Vector2( corner.X + size.X, y1 ), true );
            for( var f = ( int )MathF.Floor( FirstFrame / step ) * step; X( f ) < corner.X + size.X; f += step ) rowsDraw.AddLine( new Vector2( X( f ), y0 ), new Vector2( X( f ), y1 ), 0x18FFFFFF );
            rowsDraw.PopClipRect();
        }

        // The time (AE Classic Spectrum Blue CTI Playhead #2680EB -> ABGR 0xFFEB8026)
        if( Playback.Host is { } host && X( host.Frame ) >= corner.X + head ) {
            var x = X( host.Frame );
            rowsDraw.AddLine( new Vector2( x, top.Y + ImGui.GetScrollY() - line ), new Vector2( x, MathF.Max( contentBottom, top.Y + ImGui.GetScrollY() + areaHeight ) ), 0xFFEB8026, 1.75f );
        }
        // The wheel scrolls the rows; with Alt (or over the ruler) it zooms in time
        var overRows = ImGui.IsWindowHovered();
        if( overRows && io.MouseWheel != 0 && !io.KeyAlt ) ImGui.SetScrollY( ImGui.GetScrollY() - io.MouseWheel * line * 3 );
        ImGui.EndChild();
        if( Playback.Host is { } h && X( h.Frame ) >= corner.X + head ) {
            var x = X( h.Frame );
            draw.AddTriangleFilled( new Vector2( x - 6, corner.Y ), new Vector2( x + 6, corner.Y ), new Vector2( x, corner.Y + ruler * 0.65f ), 0xFFEB8026 );
        }
        if( Playback.AutoKey ) draw.AddRect( corner, corner + size, Playback.RecordColor, 0, 0, 2 * scale ); // auto key on: a red frame round it all
        if( ( overRuler || overRows && io.KeyAlt ) && io.MouseWheel != 0 && io.MousePos.X > corner.X + head ) {
            var frame = FrameAt( io.MousePos.X );
            PixelsPerFrame = Math.Clamp( PixelsPerFrame * MathF.Pow( 1.2f, io.MouseWheel ), 0.2f, 80 );
            FirstFrame = frame - ( io.MousePos.X - corner.X - head ) / PixelsPerFrame;
            Zoomed = true;
        }
        if( ( overRows || overRuler ) && ImGui.IsMouseDragging( ImGuiMouseButton.Middle ) ) { FirstFrame -= io.MouseDelta.X / PixelsPerFrame; Zoomed = true; }

        // Letting go: the change, as one undo step
        if( Doing != Drag.None && !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
            var frames = ( int )MathF.Round( ( io.MousePos.X - DragFrom ) / PixelsPerFrame );
            if( frames != 0 ) {
                if( Doing == Drag.Keys ) MoveKeys( file, frames );
                else if( Dragged != null ) MoveLayer( file, Dragged, Doing, frames );
            }
            (Doing, Dragged) = (Drag.None, null);
        }

        if( overRows || overRuler || ImGui.IsWindowFocused( ImGuiFocusedFlags.ChildWindows ) ) Keys( file, rows, allKeys, length );
    }

    private void Header( AvfxFile file, List<Row> rows ) {
        if( Gui.Tool( FontAwesomeIcon.AngleDoubleDown, "全部展开¦Open all" ) ) { foreach( var r in rows ) if( r.Opens != null ) Open.Add( r.Opens ); RowsDirty = true; }
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.AngleDoubleUp, "全部收起¦Close all" ) ) { Open.Clear(); RowsDirty = true; }
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.Key, "只显示有动画的属性（U）¦Animated properties only (U)", OnlyAnimated ) ) ToggleAnimated( rows );
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.Expand, "显示全部时间（F）¦Fit the whole time (F)" ) ) Zoomed = false;
        ImGui.SameLine();
        if( WorkStart != null || WorkEnd != null ) {
            if( Gui.SmallButton( $"{Gui.T( "清除工作区¦Clear work area" )} ({WorkStart ?? 0}–{( WorkEnd is { } e ? e.ToString() : "…" )})" ) ) (WorkStart, WorkEnd) = (null, null);
            ImGui.SameLine();
        }
        if( AvfxRuntime.Soloed.Count > 0 ) {
            if( Gui.SmallButton( $"{Gui.T( "取消独奏¦Unsolo" )} ({AvfxRuntime.Soloed.Count})" ) ) foreach( var item in AvfxRuntime.Soloed.ToList() ) selection.ToggleLayerSolo( item );
            ImGui.SameLine();
        }
        KeyTools( file, rows );
        ImGui.SameLine();
        Gui.TextDisabled( Picked.Count > 0 ? $"{Picked.Count} {Gui.T( "个关键帧选中 · F9 缓动 · Ctrl+Alt+H 定格 · Delete 删除 · J / K 跳关键帧¦keys picked · F9 eases · Ctrl+Alt+H holds · Delete removes · J / K jump between keys" )}"
            : Gui.T( "点 ▶ 展开图层；空白处拖动框选关键帧；右键属性看循环设置；拖条移动或裁剪，拖关键帧改时间，双击属性行加关键帧；B / N 设工作区；Alt+滚轮缩放，中键平移¦Click ▶ to open a layer; drag on empty space to box keys; right click a property for its loop settings; drag bars to move or trim, keys to move them, double click a property's row to add a key; B / N set the work area; Alt+wheel zooms, middle drag pans" ) );
    }

    private void ToggleAnimated( List<Row> rows ) {
        OnlyAnimated = !OnlyAnimated;
        RowsDirty = true;
        if( !OnlyAnimated ) return;
        // As After Effects' U: open everything that has keys
        foreach( var r in rows.Where( r => r.Layer != null && r.Node is AvfxEmitter ) ) Open.Add( r.Opens! );
        foreach( var node in EffectBatch.All( selection.File! ).Where( n => n is AvfxParticle or AvfxEmitter ) ) if( Animated( node, 0 ) ) Open.Add( node );
    }

    /// <summary>Whether a node, or something it makes, has a curve with keys that change.</summary>
    private static bool Animated( AvfxNode node, int depth ) =>
        HasAnimatedCurve( node ) || depth < 6 && node is AvfxEmitter e &&
        ( e.Particles.Any( i => i.ParticleSelect.Selected is { } p && Animated( p, depth + 1 ) ) || e.Emitters.Any( i => i.EmitterSelect.Selected is { } c && Animated( c, depth + 1 ) ) );

    private static void Switch( ImDrawListPtr draw, Vector2 a, int index, FontAwesomeIcon icon, bool on, uint colour ) {
        var line = ImGui.GetFrameHeight();
        var at = new Vector2( a.X + index * line + ( line - ImGui.CalcTextSize( icon.ToIconString() ).X ) / 2, a.Y + ( line - ImGui.GetTextLineHeight() ) / 2 );
        draw.AddText( at, on ? colour : 0x40FFFFFF, icon.ToIconString() );
    }

    private static void Diamond( ImDrawListPtr draw, Vector2 c, float r, uint colour ) {
        draw.AddQuadFilled( c - new Vector2( 0, r ), c + new Vector2( r, 0 ), c + new Vector2( 0, r ), c - new Vector2( r, 0 ), colour );
        draw.AddQuad( c - new Vector2( 0, r ), c + new Vector2( r, 0 ), c + new Vector2( 0, r ), c - new Vector2( r, 0 ), 0xFF101010 );
    }

    /// <summary>
    /// A key: its colour is its curve's in the graph, its shape how the curve goes into it: a diamond for linear,
    /// a circle for smooth (spline), a square for a hold (step). Picked keys are outlined in white.
    /// </summary>
    private static void KeyMark( ImDrawListPtr draw, Vector2 c, float r, AvfxCurveKey key, uint colour, bool picked, bool near ) {
        if( near && !picked ) colour = 0xFFFFFFFF;
        var edge = picked ? 0xFFFFFFFF : 0xFF101010;
        var thick = picked ? 2f : 1f;
        switch( key.Type.Value ) {
            case KeyType.Spline: draw.AddCircleFilled( c, r * 0.85f, colour ); draw.AddCircle( c, r * 0.85f, edge, 0, thick ); break;
            case KeyType.Step: draw.AddRectFilled( c - new Vector2( r * 0.75f ), c + new Vector2( r * 0.75f ), colour ); draw.AddRect( c - new Vector2( r * 0.75f ), c + new Vector2( r * 0.75f ), edge, 0, 0, thick ); break;
            default:
                draw.AddQuadFilled( c - new Vector2( 0, r ), c + new Vector2( r, 0 ), c + new Vector2( 0, r ), c - new Vector2( r, 0 ), colour );
                draw.AddQuad( c - new Vector2( 0, r ), c + new Vector2( r, 0 ), c + new Vector2( 0, r ), c - new Vector2( r, 0 ), edge, thick );
                break;
        }
    }

    /// <summary>The box being drawn round keys: Shift adds to what is picked, Ctrl takes away; a plain click moves the time.</summary>
    private void UpdateBox( ImDrawListPtr draw ) {
        if( BoxFrom is not { } from ) return;
        var io = ImGui.GetIO();
        var to = io.MousePos;
        var dragging = Vector2.Distance( from, to ) > 4;
        var (a, b) = (Vector2.Min( from, to ), Vector2.Max( from, to ));
        if( dragging ) {
            draw.AddRectFilled( a, b, 0x30FFB040 );
            draw.AddRect( a, b, 0xC0FFB040 );
        }
        if( ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) return;
        BoxFrom = null;
        if( !dragging ) {
            if( !io.KeyShift && !io.KeyCtrl ) Picked.Clear();
            Playback.Host?.Seek( BoxFrame );
            return;
        }
        if( !io.KeyShift && !io.KeyCtrl ) Picked.Clear();
        foreach( var (at, key) in KeyAt ) {
            if( at.X < a.X || at.X > b.X || at.Y < a.Y || at.Y > b.Y ) continue;
            if( io.KeyCtrl ) Picked.Remove( key );
            else Picked.Add( key );
        }
        selection.Say( $"{Picked.Count} {Gui.T( "个关键帧选中：Ctrl+C 复制 · Ctrl+X 剪切 · Ctrl+V 粘贴到当前帧 · Delete 删除 · 拖动改时间¦keys picked: Ctrl+C copy · Ctrl+X cut · Ctrl+V paste at the current frame · Delete removes · drag to move" )}" );
    }

    // ===== Copy, cut, paste, shift and offset (Spine's dopesheet) =====

    /// <summary>Copied keys: the curve each came from, and its time from the first copied key.</summary>
    private static List<(AvfxCurveData Curve, KeyType Type, int Time, Vector3 Data)> Clipboard = [];

    private void Copy( AvfxFile file ) {
        var keys = PickedCurves( file ).SelectMany( c => c.Keys.Where( Picked.Contains ).Select( k => (Curve: c, Type: k.Type.Value, Time: ( int )k.Time.Value, Data: k.Data.Value) ) ).ToList();
        if( keys.Count == 0 ) return;
        var first = keys.Min( k => k.Time );
        Clipboard = [.. keys.Select( k => (k.Curve, k.Type, k.Time - first, k.Data) )];
        selection.Say( $"{Gui.T( "已复制¦Copied" )} {keys.Count} {Gui.T( "个关键帧，Ctrl+V 粘贴到当前帧¦keys, Ctrl+V pastes them at the current frame" )}" );
    }

    /// <summary>The copied keys at the current frame, each back on its own curve (a key already there is replaced).</summary>
    private void Paste( AvfxFile file, List<Row> rows ) {
        if( Clipboard.Count == 0 ) { selection.Say( "没有复制的关键帧¦No keys copied" ); return; }
        var frame = Playback.Host?.Frame ?? 0;
        var changes = new List<(AvfxCurveData, List<(KeyType, int, Vector3)>)>();
        var wanted = new List<(AvfxCurveData Curve, int Time)>();
        foreach( var group in Clipboard.GroupBy( k => k.Curve ) ) {
            var curve = group.Key;
            var rowBase = rows.FirstOrDefault( r => r.Curve == curve )?.Base ?? 0;
            var at = Math.Max( 0, frame - ( int )rowBase );
            var pasted = group.Select( k => (k.Type, at + k.Time, k.Data) ).ToList();
            var times = pasted.Select( p => p.Item2 ).ToHashSet();
            var kept = curve.Keys.Where( k => !times.Contains( k.Time.Value ) ).Select( k => (k.Type.Value, ( int )k.Time.Value, k.Data.Value) );
            changes.Add( (curve, [.. kept.Concat( pasted )]) );
            wanted.AddRange( times.Select( t => (curve, t) ) );
        }
        EffectBatch.SetKeys( file, changes );
        selection.Touch();
        Picked.Clear();
        foreach( var (curve, time) in wanted ) if( curve.Keys.FirstOrDefault( k => k.Time.Value == time ) is { } key ) Picked.Add( key );
        selection.Say( $"{Gui.T( "已粘贴¦Pasted" )} {Picked.Count} {Gui.T( "个关键帧¦keys" )}" );
    }

    /// <summary>
    /// Spine's shift: the picked keys move by some frames, and every key after them on the same curve moves with them, so the
    /// rest of the animation keeps its timing relative to them.
    /// </summary>
    private void ShiftKeys( AvfxFile file, int frames ) {
        EditPicked( file, ( curve, keys, picked ) => {
            if( picked.Count == 0 ) return;
            var from = keys[picked.Min()].Time;
            for( var i = 0; i < keys.Count; i++ ) if( keys[i].Time >= from ) keys[i] = keys[i] with { Time = Math.Max( 0, keys[i].Time + frames ) };
        } );
        selection.Say( $"{Gui.T( "移位¦Shifted" )} {frames:+0;-0} {Gui.T( "帧（后面的关键帧一起移）¦frames (the keys after them along with them)" )}" );
    }

    /// <summary>
    /// Spine's offset: the picked keys' values move along by some places, wrapping round between the first and last picked
    /// key, so a loop starts at another point of itself. The key times stay where they are.
    /// </summary>
    private void OffsetKeys( AvfxFile file, int frames ) {
        EditPicked( file, ( curve, keys, picked ) => {
            if( picked.Count < 2 ) return;
            var values = picked.Select( i => (keys[i].Type, keys[i].Data) ).ToList();
            var n = values.Count;
            var steps = ( ( frames % n ) + n ) % n;
            for( var j = 0; j < n; j++ ) {
                var (type, data) = values[( j - steps + n ) % n];
                keys[picked[j]] = keys[picked[j]] with { Type = type, Data = data };
            }
        } );
        selection.Say( $"{Gui.T( "偏移¦Offset" )} {frames:+0;-0} {Gui.T( "格（数值在选中的关键帧之间循环挪动）¦places (values moved round the picked keys)" )}" );
    }

    private int ShiftBy = 5;

    /// <summary>The bar of what can be done with picked keys.</summary>
    private void KeyTools( AvfxFile file, List<Row> rows ) {
        var any = Picked.Count > 0;
        using( new DisabledIf( !any ) ) {
            if( Gui.Tool( FontAwesomeIcon.Copy, "复制选中的关键帧（Ctrl+C）¦Copy the picked keys (Ctrl+C)" ) ) Copy( file );
            ImGui.SameLine();
            if( Gui.Tool( FontAwesomeIcon.Cut, "剪切（Ctrl+X）¦Cut (Ctrl+X)" ) ) { Copy( file ); RemoveKeys( file ); }
        }
        ImGui.SameLine();
        using( new DisabledIf( Clipboard.Count == 0 ) ) {
            if( Gui.Tool( FontAwesomeIcon.Paste, "粘贴到当前帧（Ctrl+V）¦Paste at the current frame (Ctrl+V)" ) ) Paste( file, rows );
        }
        ImGui.SameLine();
        using( new DisabledIf( !any ) ) {
            if( Gui.Tool( FontAwesomeIcon.Trash, "删除（Delete）¦Remove (Delete)" ) ) RemoveKeys( file );
            ImGui.SameLine();
            ImGui.SetNextItemWidth( 80 * ImGuiHelpers.GlobalScale );
            ImGui.InputInt( "##shiftby", ref ShiftBy );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "移位 / 偏移的帧数（负数往前）¦Frames to shift / offset by (negative is earlier)" );
            ImGui.SameLine();
            if( Gui.SmallButton( "移位¦Shift" ) ) ShiftKeys( file, ShiftBy );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "选中的关键帧连同它们后面的关键帧一起挪动这么多帧¦Move the picked keys, and every key after them, by this many frames" );
            ImGui.SameLine();
            if( Gui.SmallButton( "偏移¦Offset" ) ) OffsetKeys( file, ShiftBy );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "关键帧时间不变，数值在选中的关键帧之间循环挪动这么多格（让循环动画从另一处开始）¦Keep the times, move the values round the picked keys by this many places (a loop starts elsewhere)" );
            ImGui.SameLine();
            if( Gui.SmallButton( "平滑¦Smooth" ) ) SetType( file, KeyType.Spline );
            ImGui.SameLine();
            if( Gui.SmallButton( "直线¦Linear" ) ) SetType( file, KeyType.Linear );
            ImGui.SameLine();
            if( Gui.SmallButton( "阶梯¦Step" ) ) SetType( file, KeyType.Step );
        }
    }

    private void SetType( AvfxFile file, KeyType type ) {
        EditPicked( file, ( curve, keys, picked ) => { foreach( var i in picked ) keys[i] = keys[i] with { Type = type }; } );
        selection.Say( type switch { KeyType.Spline => "平滑¦Smooth", KeyType.Step => "阶梯¦Step", _ => "直线¦Linear" } );
    }

    private readonly struct DisabledIf : IDisposable {
        private readonly bool On;
        public DisabledIf( bool on ) { On = on; if( on ) ImGui.BeginDisabled(); }
        public void Dispose() { if( On ) ImGui.EndDisabled(); }
    }

    /// <summary>Where each key was drawn this frame, for picking them with a box.</summary>
    private readonly List<(Vector2 At, AvfxCurveKey Key)> KeyAt = [];
    /// <summary>A press on empty space: a click there moves the time, a drag draws a box round keys.</summary>
    private Vector2? BoxFrom;
    private int BoxFrame;

    private static float Shown( AvfxCurveData curve, float raw ) => curve.Type == CurveType.Angle ? raw * 180 / MathF.PI : raw;

    // ===== Changes =====

    private void Toggle( AvfxFile file, AvfxTimelineItem layer, int which ) {
        switch( which ) {
            case 0: {
                var on = layer.Enabled.Value != false || !layer.Enabled.IsAssigned();
                var commands = new List<ICommand>();
                if( !layer.Enabled.IsAssigned() ) commands.Add( new VfxEditor.Formats.AvfxFormat.Assign.AvfxAssignCommand( layer.Enabled, true ) );
                commands.Add( new ParsedSimpleCommand<bool?>( layer.Enabled.Parsed, !on ) );
                file.Command.AddAndExecute( new CompoundCommand( commands ) );
                selection.Touch();
                break;
            }
            case 1: selection.ToggleLayerSolo( layer ); break;
            case 2: selection.ToggleLayerLock( layer ); break;
        }
    }

    private void MoveLayer( AvfxFile file, AvfxTimelineItem layer, Drag how, int frames ) {
        int start = layer.StartTime.Value, end = layer.EndTime.Value;
        var endless = end < 0;
        (int Start, int End) next = how switch {
            Drag.Move => (Math.Max( 0, start + frames ), endless ? end : Math.Max( 0, start + frames ) + ( end - start )),
            Drag.Start => (Math.Clamp( start + frames, 0, endless ? short.MaxValue : end - 1 ), end),
            _ => (start, Math.Max( start + 1, end + frames )),
        };
        SetTimes( file, layer, next.Start, next.End );
    }

    private void SetTimes( AvfxFile file, AvfxTimelineItem layer, int start, int end ) {
        var commands = new List<ICommand>();
        if( start != layer.StartTime.Value ) commands.Add( new ParsedSimpleCommand<int>( layer.StartTime.Parsed, start ) );
        if( end != layer.EndTime.Value ) commands.Add( new ParsedSimpleCommand<int>( layer.EndTime.Parsed, end ) );
        if( commands.Count == 0 ) return;
        file.Command.AddAndExecute( new CompoundCommand( commands ) );
        selection.Touch();
    }

    private void MoveKeys( AvfxFile file, int frames ) {
        var changes = new List<(AvfxCurveData, List<(KeyType, int, Vector3)>)>();
        foreach( var curve in EffectBatch.All( file ).SelectMany( n => CurveGraph.ChannelsOf( n ) ).Select( c => c.Curve ).Distinct() ) {
            if( !curve.Keys.Any( Picked.Contains ) ) continue;
            var moved = curve.Keys.Where( Picked.Contains ).Select( k => (k.Type.Value, Math.Max( 0, k.Time.Value + frames ), k.Data.Value) ).ToList();
            var times = moved.Select( m => m.Item2 ).ToHashSet();
            // A key moved onto another one takes its place
            var kept = curve.Keys.Where( k => !Picked.Contains( k ) && !times.Contains( k.Time.Value ) ).Select( k => (k.Type.Value, ( int )k.Time.Value, k.Data.Value) );
            changes.Add( (curve, [.. kept.Concat( moved )]) );
        }
        if( changes.Count == 0 ) return;
        var wanted = Picked.Select( k => k.Time.Value + frames ).ToHashSet();
        EffectBatch.SetKeys( file, changes );
        selection.Touch();
        // The keys are new objects now: pick them again where the moved ones went
        Picked.Clear();
        foreach( var (curve, keys) in changes ) foreach( var key in curve.Keys ) if( wanted.Contains( key.Time.Value ) && keys.Any( k => k.Item2 == key.Time.Value ) ) Picked.Add( key );
    }

    private IEnumerable<AvfxCurveData> PickedCurves( AvfxFile file ) =>
        EffectBatch.All( file ).SelectMany( n => CurveGraph.ChannelsOf( n ) ).Select( c => c.Curve ).Distinct().Where( c => c.Keys.Any( Picked.Contains ) );

    /// <summary>Changes the picked keys' curves as one undo step, and picks the same keys (by time) again afterwards.</summary>
    private void EditPicked( AvfxFile file, Action<AvfxCurveData, List<(KeyType Type, int Time, Vector3 Data)>, List<int>> edit ) {
        var changes = new List<(AvfxCurveData, List<(KeyType, int, Vector3)>)>();
        var again = new List<(AvfxCurveData Curve, HashSet<int> Times)>();
        foreach( var curve in PickedCurves( file ).ToList() ) {
            var keys = curve.Keys.Select( k => (k.Type.Value, ( int )k.Time.Value, k.Data.Value) ).ToList();
            var picked = Enumerable.Range( 0, curve.Keys.Count ).Where( i => Picked.Contains( curve.Keys[i] ) ).ToList();
            edit( curve, keys, picked );
            changes.Add( (curve, keys) );
            again.Add( (curve, picked.Select( i => keys[i].Item2 ).ToHashSet()) );
            // A key moved onto another keeps one of them
            var seen = new HashSet<int>();
            for( var i = keys.Count - 1; i >= 0; i-- ) if( !seen.Add( keys[i].Item2 ) ) keys.RemoveAt( i );
        }
        if( changes.Count == 0 ) return;
        EffectBatch.SetKeys( file, changes );
        selection.Touch();
        Picked.Clear();
        foreach( var (curve, times) in again ) foreach( var key in curve.Keys ) if( times.Contains( key.Time.Value ) ) Picked.Add( key );
    }

    /// <summary>
    /// F9, After Effects' easy ease: the curve is level at each picked key, and the way into and out of it is smooth.
    /// The format keeps one slope per key, so ease in and ease out are the same here.
    /// </summary>
    private void Ease( AvfxFile file ) {
        EditPicked( file, ( curve, keys, picked ) => {
            foreach( var i in picked ) {
                var (type, time, data) = keys[i];
                if( i > 0 ) type = KeyType.Spline;
                keys[i] = (type, time, curve.IsColor ? data : data with { X = 0, Y = 0 });
                if( i + 1 < keys.Count ) keys[i + 1] = keys[i + 1] with { Item1 = KeyType.Spline };
            }
        } );
        selection.Say( "缓动：曲线在选中的关键帧处放平¦Eased: level at the picked keys" );
    }

    /// <summary>Ctrl+Alt+H, a hold: the value stays put from each picked key until the next one (again to undo it).</summary>
    private void Hold( AvfxFile file ) {
        var held = PickedCurves( file ).All( c => c.Keys.Select( ( k, i ) => (k, i) ).Where( p => Picked.Contains( p.k ) && p.i + 1 < c.Keys.Count ).All( p => c.Keys[p.i + 1].Type.Value == KeyType.Step ) );
        EditPicked( file, ( curve, keys, picked ) => {
            foreach( var i in picked ) if( i + 1 < keys.Count ) keys[i + 1] = keys[i + 1] with { Item1 = held ? KeyType.Linear : KeyType.Step };
        } );
        selection.Say( held ? "取消定格¦No longer held" : "定格：到下一个关键帧前保持不变¦Held until the next key" );
    }

    // ===== Changing a value where it is shown =====

    private (AvfxCurveData Curve, float Base, float From, float Now, float X, bool Moved)? Scrub;
    private AvfxCurveData? Typing;
    private float TypingBase;
    private string TypedText = "";
    private bool TypingFocus;

    /// <summary>While the value is dragged: how far the mouse went gives the value (Shift ten times faster, Ctrl ten times finer); let go, it is kept.</summary>
    private void UpdateScrub( AvfxFile file ) {
        if( Scrub is not { } s ) return;
        var io = ImGui.GetIO();
        var delta = io.MousePos.X - s.X;
        var moved = s.Moved || MathF.Abs( delta ) > 3;
        var step = MathF.Max( 0.01f, MathF.Abs( s.From ) * 0.01f ) * ( io.KeyShift ? 10 : io.KeyCtrl ? 0.1f : 1 );
        var whole = s.Curve.Keys.All( k => MathF.Abs( k.Data.Value.Z - MathF.Round( k.Data.Value.Z ) ) < 1e-4f ) && MathF.Abs( s.From - MathF.Round( s.From ) ) < 1e-4f && s.Curve.Type != CurveType.Angle;
        var now = moved ? s.From + delta * ( whole ? MathF.Max( 1, MathF.Round( step ) ) : step ) : s.From;
        if( whole ) now = MathF.Round( now );
        Scrub = s with { Now = now, Moved = moved };
        if( ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
            // Shown while dragging: the keys change in place (no undo step yet), and the preview works the frame out again
            if( moved && now != s.Now ) {
                ScrubOriginal ??= Snapshot( s.Curve );
                Write( s.Curve, KeysWith( s.Curve, ScrubOriginal, s.Base, now ) );
                selection.Touch();
            }
            return;
        }
        Scrub = null;
        if( ScrubOriginal != null ) { Write( s.Curve, ScrubOriginal ); ScrubOriginal = null; } // back as it was, then once more as one undo step
        if( moved ) SetValue( file, s.Curve, s.Base, now );
        else { (Typing, TypingBase, TypedText, TypingFocus) = (s.Curve, s.Base, $"{s.From:0.###}", true); }
    }

    /// <summary>The box for typing a value: Enter or clicking away keeps it, Escape does not.</summary>
    private void Typed( AvfxFile file, Row row, Vector2 at, float width, float height ) {
        var back = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos( at );
        ImGui.SetNextItemWidth( width );
        if( TypingFocus ) { ImGui.SetKeyboardFocusHere(); TypingFocus = false; }
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 4, MathF.Max( 0, ( height - ImGui.GetTextLineHeight() ) / 2 ) ) );
        var enter = ImGui.InputText( "##typed", ref TypedText, 32, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.CharsScientific );
        ImGui.PopStyleVar();
        var done = enter || ImGui.IsItemDeactivated();
        if( ImGui.IsKeyPressed( ImGuiKey.Escape ) ) { Typing = null; done = false; }
        ImGui.SetCursorScreenPos( back );
        if( !done ) return;
        Typing = null;
        if( float.TryParse( TypedText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) ) SetValue( file, row.Curve!, TypingBase, value );
    }

    private List<(KeyType Type, int Time, Vector3 Data)>? ScrubOriginal;

    /// <summary>The colour being picked: its curve, the layer's start, the keys before, the colour before and now.</summary>
    private (AvfxCurveData Curve, float Base, List<(KeyType Type, int Time, Vector3 Data)> Before, Vector3 From, Vector3 Now)? Colour;

    /// <summary>
    /// Spine's slot colour dialog: hue, saturation and brightness, red, green and blue, and hex; what is picked shows in the
    /// preview at once. OK (or clicking away) keeps it as one undo step, Cancel puts it back.
    /// </summary>
    private void DrawColourPicker( AvfxFile file ) {
        if( Colour is not { } c ) return;
        var open = ImGui.BeginPopup( "##colour" );
        var keep = !open; // clicked away: kept
        var cancel = false;
        if( open ) {
            ImGui.TextUnformatted( Gui.T( "设置颜色¦Set the colour" ) + $"  ·  {Gui.T( "第¦frame" )} {Playback.Host?.Frame ?? 0} {Gui.T( "帧¦" )}" );
            var colour = c.Now;
            ImGui.SetNextItemWidth( 260 * ImGuiHelpers.GlobalScale );
            if( ImGui.ColorPicker3( "##picker", ref colour, ImGuiColorEditFlags.DisplayRgb | ImGuiColorEditFlags.DisplayHsv | ImGuiColorEditFlags.DisplayHex
                | ImGuiColorEditFlags.PickerHueBar | ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr ) ) {
                Colour = c with { Now = colour };
                Write( c.Curve, ColourKeys( c.Curve, c.Before, c.Base, colour ) );
                selection.Touch();
            }
            Gui.TextDisabled( "游戏里颜色可以大于 1（更亮）¦Colours can go above 1 in the game (brighter)" );
            if( Gui.Button( "确定¦OK" ) || ImGui.IsKeyPressed( ImGuiKey.Enter ) ) { keep = true; ImGui.CloseCurrentPopup(); }
            ImGui.SameLine();
            if( Gui.Button( "取消¦Cancel" ) || ImGui.IsKeyPressed( ImGuiKey.Escape ) ) { cancel = true; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if( !keep && !cancel ) return;
        var now = Colour!.Value.Now;
        Colour = null;
        Write( c.Curve, c.Before ); // as it was; kept as one undo step below
        if( keep && now != c.From ) {
            EffectBatch.SetKeys( file, [(c.Curve, ColourKeys( c.Curve, c.Before, c.Base, now ))] );
            selection.Say( Gui.T( "颜色已改，Ctrl+Z 撤销¦Colour changed, Ctrl+Z to undo" ) );
        }
        selection.Touch();
    }

    /// <summary>The colour at the current frame becomes this, as a number is set: the key there, the one key, or a new key.</summary>
    private static List<(KeyType Type, int Time, Vector3 Data)> ColourKeys( AvfxCurveData curve, List<(KeyType Type, int Time, Vector3 Data)> from, float rowBase, Vector3 colour ) {
        var time = Math.Max( 0, ( Playback.Host?.Frame ?? 0 ) - ( int )rowBase );
        var keys = from.ToList();
        var there = keys.FindIndex( k => k.Time == time );
        if( keys.Count == 0 ) keys.Add( (KeyType.Linear, time, colour) );
        else if( there >= 0 ) keys[there] = keys[there] with { Data = colour };
        else if( keys.Count == 1 && !Playback.AutoKey ) keys[0] = keys[0] with { Data = colour };
        else {
            var next = keys.FindIndex( k => k.Time > time );
            keys.Add( (next >= 0 ? keys[next].Type : keys[^1].Type, time, colour) );
        }
        return keys;
    }

    private static List<(KeyType Type, int Time, Vector3 Data)> Snapshot( AvfxCurveData curve ) =>
        [.. curve.Keys.Select( k => (k.Type.Value, ( int )k.Time.Value, k.Data.Value) )];

    /// <summary>Puts keys straight into a curve, with no undo step: only for what is shown while a drag is going on.</summary>
    private static void Write( AvfxCurveData curve, List<(KeyType Type, int Time, Vector3 Data)> keys ) {
        curve.Keys.Clear();
        foreach( var (type, time, data) in keys.OrderBy( k => k.Time ) ) curve.Keys.Add( new AvfxCurveKey( curve, type, time, data.X, data.Y, data.Z ) );
    }

    /// <summary>The value at the current frame becomes this: the key there changes, or a key is added there.</summary>
    private void SetValue( AvfxFile file, AvfxCurveData curve, float rowBase, float shown ) {
        var keys = KeysWith( curve, Snapshot( curve ), rowBase, shown );
        EffectBatch.SetKeys( file, [(curve, keys)] );
        selection.Touch();
        selection.Say( $"{Gui.T( "第¦frame" )} {Math.Max( 0, ( Playback.Host?.Frame ?? 0 ) - ( int )rowBase ) + ( int )rowBase} {Gui.T( "帧¦" )} = {shown:0.###}" );
    }

    private static List<(KeyType Type, int Time, Vector3 Data)> KeysWith( AvfxCurveData curve, List<(KeyType Type, int Time, Vector3 Data)> from, float rowBase, float shown ) {
        var raw = curve.Type == CurveType.Angle ? shown * MathF.PI / 180 : shown;
        var time = Math.Max( 0, ( Playback.Host?.Frame ?? 0 ) - ( int )rowBase );
        var keys = from.ToList();
        var there = keys.FindIndex( k => k.Time == time );
        if( keys.Count == 0 ) keys.Add( (KeyType.Linear, time, new Vector3( 1, 1, raw )) );
        else if( there >= 0 ) keys[there] = keys[there] with { Data = keys[there].Data with { Z = raw } };
        else if( keys.Count == 1 && !Playback.AutoKey ) keys[0] = keys[0] with { Data = keys[0].Data with { Z = raw } }; // not animated yet: the one value changes (as After Effects without its stopwatch); auto key keys it
        else {
            var next = keys.FindIndex( k => k.Time > time );
            keys.Add( (next >= 0 ? keys[next].Type : keys[^1].Type, time, new Vector3( 1, 1, raw )) );
        }
        return keys;
    }

    /// <summary>The keyframe button: a key at a frame keeping the curve's value there, or (from the button) removing the one that is there.</summary>
    private void KeyHere( AvfxFile file, Row row, int frame, bool add = false ) {
        var curve = row.Curve!;
        var time = frame - ( int )row.Base;
        if( time < 0 ) { selection.Say( "这一帧在图层开始之前¦That frame is before the layer starts" ); return; }
        var keys = curve.Keys.Select( k => (Type: k.Type.Value, Time: ( int )k.Time.Value, Data: k.Data.Value) ).ToList();
        var there = keys.FindIndex( k => k.Time == time );
        if( there >= 0 ) {
            if( add ) { Picked.Clear(); Picked.Add( curve.Keys[there] ); return; }
            if( keys.Count == 1 ) { selection.Say( "曲线至少要留一个关键帧¦A curve keeps at least one key" ); return; }
            keys.RemoveAt( there );
        }
        else {
            // The way to it is that of the key it splits, so a smooth curve stays smooth
            var next = keys.FindIndex( k => k.Time > time );
            var type = next >= 0 ? keys[next].Type : keys.Count > 0 ? keys[^1].Type : KeyType.Linear;
            var data = curve.IsColor ? CurveEval.EvalColor( curve, time, Vector3.One ) : new Vector3( 1, 1, CurveEval.Eval( curve, time, 0 ) );
            keys.Add( (type, time, data) );
        }
        EffectBatch.SetKeys( file, [(curve, keys)] );
        selection.Touch();
        Picked.Clear();
        if( there < 0 && curve.Keys.FirstOrDefault( k => k.Time.Value == time ) is { } made ) Picked.Add( made );
    }

    /// <summary>While playing, the time stays in the work area: back to its start after its end, or stopping there when not looping.</summary>
    private void KeepInWorkArea() {
        if( Playback.Host is not { Playing: true } host || WorkStart == null && WorkEnd == null ) return;
        var (start, end) = (WorkStart ?? 0, WorkEnd ?? int.MaxValue);
        if( host.Frame > end ) {
            if( host.Loop ) host.Seek( start );
            else { host.Playing = false; host.Seek( end ); }
        }
        else if( host.Frame < start ) host.Seek( start );
    }

    private void RemoveKeys( AvfxFile file ) {
        var changes = new List<(AvfxCurveData, List<(KeyType, int, Vector3)>)>();
        foreach( var curve in EffectBatch.All( file ).SelectMany( n => CurveGraph.ChannelsOf( n ) ).Select( c => c.Curve ).Distinct() ) {
            if( !curve.Keys.Any( Picked.Contains ) ) continue;
            var left = curve.Keys.Where( k => !Picked.Contains( k ) ).Select( k => (k.Type.Value, ( int )k.Time.Value, k.Data.Value) ).ToList();
            if( left.Count == 0 ) { selection.Say( "曲线至少要留一个关键帧¦A curve keeps at least one key" ); continue; }
            changes.Add( (curve, left) );
        }
        if( changes.Count == 0 ) return;
        EffectBatch.SetKeys( file, changes );
        selection.Touch();
        Picked.Clear();
    }

    /// <summary>After Effects' keys: Space, U, J / K, Alt+[ / Alt+], B / N, F9, Ctrl+Alt+H, F, Delete, Home / End; and Ctrl+Z / Ctrl+Y.</summary>
    private void Keys( AvfxFile file, List<Row> rows, List<float> keys, float length ) {
        if( ImGui.GetIO().WantTextInput || Playback.Host is not { } host ) return;
        var frame = ImGui.GetFrameCount();
        if( EffectSelection.Key( ImGuiKey.Z, ctrl: true ) && Playback.LastUndoFrame != frame ) { Playback.LastUndoFrame = frame; selection.Say( file.Command.TryUndo() ? "撤销¦Undo" : "没有可撤销的¦Nothing to undo" ); }
        else if( ( EffectSelection.Key( ImGuiKey.Y, ctrl: true ) || EffectSelection.Key( ImGuiKey.Z, ctrl: true, shift: true ) ) && Playback.LastUndoFrame != frame ) { Playback.LastUndoFrame = frame; selection.Say( file.Command.TryRedo() ? "重做¦Redo" : "没有可重做的¦Nothing to redo" ); }
        if( EffectSelection.Key( ImGuiKey.Space ) ) host.Playing = !host.Playing;
        if( EffectSelection.Key( ImGuiKey.K, shift: true ) ) Playback.AutoKey = !Playback.AutoKey;
        if( EffectSelection.Key( ImGuiKey.U ) ) ToggleAnimated( rows );
        if( EffectSelection.Key( ImGuiKey.F ) ) Zoomed = false;
        if( EffectSelection.Key( ImGuiKey.Home ) ) host.Seek( 0 );
        if( EffectSelection.Key( ImGuiKey.End ) ) host.Seek( ( int )length );
        if( EffectSelection.Key( ImGuiKey.J ) && keys.Where( k => k < host.Frame - 0.5f ).DefaultIfEmpty( -1 ).Max() is var back and >= 0 ) host.Seek( ( int )back );
        if( EffectSelection.Key( ImGuiKey.K ) && keys.Where( k => k > host.Frame + 0.5f ).DefaultIfEmpty( -1 ).Min() is var next and >= 0 ) host.Seek( ( int )next );
        if( EffectSelection.Key( ImGuiKey.Delete ) && Picked.Count > 0 ) RemoveKeys( file );
        if( EffectSelection.Key( ImGuiKey.C, ctrl: true ) && Picked.Count > 0 ) Copy( file );
        if( EffectSelection.Key( ImGuiKey.X, ctrl: true ) && Picked.Count > 0 ) { Copy( file ); RemoveKeys( file ); }
        if( EffectSelection.Key( ImGuiKey.V, ctrl: true ) ) Paste( file, rows );
        if( EffectSelection.Key( ImGuiKey.F9 ) && Picked.Count > 0 ) Ease( file );
        if( EffectSelection.Key( ImGuiKey.H, ctrl: true, alt: true ) && Picked.Count > 0 ) Hold( file );
        if( EffectSelection.Key( ImGuiKey.B ) ) {
            WorkStart = host.Frame;
            if( WorkEnd <= WorkStart ) WorkEnd = null;
            selection.Say( $"工作区从第 {host.Frame} 帧开始¦Work area starts at frame {host.Frame}" );
        }
        if( EffectSelection.Key( ImGuiKey.N ) ) {
            WorkEnd = host.Frame;
            if( WorkStart >= WorkEnd ) WorkStart = null;
            selection.Say( $"工作区到第 {host.Frame} 帧结束¦Work area ends at frame {host.Frame}" );
        }
        // Trimming the chosen layer to the time
        var layer = rows.FirstOrDefault( r => r.Layer != null && r.Node != null && selection.Has( r.Node ) );
        if( layer?.Layer is { } item && !IsLocked( layer ) ) {
            var at = Math.Max( 0, host.Frame - ( int )layer.Base );
            if( EffectSelection.Key( ImGuiKey.LeftBracket, alt: true ) ) SetTimes( file, item, item.EndTime.Value >= 0 ? Math.Min( at, item.EndTime.Value - 1 ) : at, item.EndTime.Value );
            if( EffectSelection.Key( ImGuiKey.RightBracket, alt: true ) ) SetTimes( file, item, item.StartTime.Value, Math.Max( at, item.StartTime.Value + 1 ) );
        }
    }
}
