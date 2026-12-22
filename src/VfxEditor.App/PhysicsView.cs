using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.Parsing;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Collision.Capsule;
using VfxEditor.PhybFormat.Collision.NormalPlane;
using VfxEditor.PhybFormat.Collision.Sphere;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// A physics file (.phyb) at work on a character, where its chains and collision shapes are also made and changed. This is the picture;
/// the list beside it and the page of settings are in Rig/PhysicsView.*.cs.
/// </summary>
internal sealed partial class PhysicsView {
    private static readonly uint[] Colors = [0xFF60D0FF, 0xFF70E070, 0xFFFFB060, 0xFFE080FF, 0xFFFFE070, 0xFF8080FF];
    private const uint White = 0xFFFFFFFF, Bright = 0xFFFFB45A, Beside = 0xFF52B8F2; // chosen: light blue; what goes with it: amber, as in the list

    public string Path { get; private set; } = "";
    private PhybFile? File;
    private SkillPlayer? Player;
    private List<(string Label, string Pap, int Clip)> Motions = [];
    private int Motion;
    private bool Strands = true, Solids = true, Bones = true;
    private float Shake = 0.4f;
    private bool Shaking = true;
    private SplitView? View;

    // ===== The file =====

    /// <summary>The physics file in front in the editor, and the name that says whose it is.</summary>
    public static (PhybFile File, string Path)? Open() {
        var managers = Plugin.PhybManager?.Managers;
        if( managers == null ) return null;
        foreach( var manager in managers.OrderBy( m => m != Plugin.PhybManager!.LastFocusedManager ) ) if( manager.ActiveDocument is { File: { } file } doc ) {
            var about = doc.AutomationSummary();
            string? source = about["source"]?.ToString(), replace = about["replace"]?.ToString();
            return (file, PhysicsStage.Knows( source ) || !PhysicsStage.Knows( replace ) ? source ?? "" : replace!);
        }
        return null;
    }

    /// <summary>Dresses the character for a file and returns what it is to do.</summary>
    public SkillTimeline Start( string path ) {
        if( path != Path ) {
            CharacterSetup.GiveBack();
            PhysicsStage.Dress( path );
            // A file the game's naming does not place (a mod's own) moves bones of a skeleton open in the editor
            if( !PhysicsStage.Knows( path ) ) CharacterSetup.Current.Apply();
            (Path, Motion) = (path, 0);
        }
        // The game's idle and walks, then the animations of every .pap open in the editor (a mod's own included)
        var label = Motions.ElementAtOrDefault( Motion ).Label;
        Motions = [.. PhysicsStage.Motions( path ), .. OpenAnimations()];
        Motion = Math.Max( 0, Motions.FindIndex( m => m.Label == label ) );
        if( Motions.Count == 0 && PreviewScene.ActorSkeleton != null ) return SkillTimeline.Still( System.IO.Path.GetFileName( path ), 120 ); // standing still, it can be swung all the same
        if( Motions.Count == 0 ) throw new InvalidOperationException( Gui.T( "找不到可以播放的动作¦No animation to play" ) );
        var (_, pap, clip) = Motions[Motion];
        var data = Editing.TryGetValue( pap, out var open ) ? open.ToBytes() : Dalamud.DataManager.GetFile( pap ).Data;
        return SkillTimeline.OfClip( data, clip, CharacterSetup.Current.Race, System.IO.Path.GetFileName( path ) );
    }

    private readonly Dictionary<string, VfxEditor.PapFormat.PapFile> Editing = [];

    private List<(string, string, int)> OpenAnimations() {
        Editing.Clear();
        var found = new List<(string, string, int)>();
        foreach( var doc in Plugin.PapManager?.Managers.SelectMany( m => m.Documents ) ?? [] ) {
            if( doc.File is not { } file || file.Animations.Count == 0 ) continue;
            var key = $"open:{doc.AutomationId}";
            Editing[key] = file;
            var name = System.IO.Path.GetFileName( doc.AutomationSummary()["source"]?.ToString() ?? "" );
            for( var i = 0; i < file.Animations.Count; i++ ) found.Add( ($"{name}: {file.Animations[i].GetName()}", key, i) );
        }
        return found;
    }

    public void Show( SkillPlayer player, PhybFile file, SplitView view, bool look ) {
        (Player, File, View) = (player, file, view);
        player.Sway?.Add( Path, file );
        player.Pose( 0, true );
        // Looks at what moves.
        if( !look || player.Sway?.Shapes( Path ).Strands.SelectMany( s => s.Points ).ToList() is not { Count: > 0 } points ) return;
        Vector3 low = points.Aggregate( Vector3.Min ), high = points.Aggregate( Vector3.Max );
        foreach( var camera in view.Free ) (camera.Target, camera.Distance) = (( low + high ) / 2, Math.Clamp( Vector3.Distance( low, high ) * 2.2f, 0.7f, 30 ));
    }

    public void Close() {
        if( Path.Length > 0 ) CharacterSetup.GiveBack();
        (Path, Player, File, Drag) = ("", null, null, null);
    }

    // ===== Toolbar =====

    /// <summary>Its part of the toolbar. True when another animation was picked.</summary>
    /// <param name="parts">With what to draw of the file in the picture.</param>
    public bool Controls( SkillPlayer player, bool parts = true ) {
        var changed = false;
        ImGui.SetNextItemWidth( 90 * ImGuiHelpers.GlobalScale );
        if( Motions.Count > 0 && Gui.BeginCombo( "##motion", Motions[Motion].Label ) ) {
            if( ImGui.IsWindowAppearing() ) { // a .pap opened since: its animations too
                var label = Motions[Motion].Label;
                Motions = [.. PhysicsStage.Motions( Path ), .. OpenAnimations()];
                Motion = Math.Max( 0, Motions.FindIndex( m => m.Label == label ) );
            }
            for( var i = 0; i < Motions.Count; i++ ) if( Gui.Selectable( Motions[i].Label, i == Motion ) ) (Motion, changed) = (i, true);
            ImGui.EndCombo();
        }
        if( Motions.Count > 0 ) ImGui.SameLine();
        Gui.Checkbox( "晃一晃¦Shake", ref Shaking );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "让身体左右晃，看甩动效果¦Swings the body to show the physics" );
        player.Shake = Drag == null && Shaking ? Shake : 0; // holds still while something is placed
        if( Shaking ) {
            ImGui.SameLine();
            ImGui.SetNextItemWidth( 70 * ImGuiHelpers.GlobalScale );
            Gui.SliderFloat( "##shake", ref Shake, 0, 1, "%.1f" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "晃得多用力¦How hard" );
        }
        Modern.Flow( 90 * ImGuiHelpers.GlobalScale );
        ImGui.SetNextItemWidth( 90 * ImGuiHelpers.GlobalScale );
        var wind = MathF.Abs( PhysicsSway.Steady.Z );
        if( Gui.SliderFloat( "##wind", ref wind, 0, 20, "风 %.0f¦wind %.0f" ) ) PhysicsSway.Steady = new Vector3( 0, 0, -wind );
        if( !parts ) return changed;
        Modern.Flow( "骨链¦Chains" );
        Gui.Checkbox( "骨链¦Chains", ref Strands );
        Modern.Flow( "碰撞体¦Collision" );
        Gui.Checkbox( "碰撞体¦Collision", ref Solids );
        Modern.Flow( "骨骼¦Bones" );
        Gui.Checkbox( "骨骼¦Bones", ref Bones );
        return changed;
    }

    // ===== Picture =====

    private sealed record Grip( object Part, int Where, Vector2 Screen, Vector3 World ); // a chain's point, or 0 start, 1 end, 2 middle, 3 rim of a shape
    private sealed record Held( Grip Grip, Vector2 From, List<(ParsedBase Value, object Before)> Values ) { public bool Moved; }

    private Held? Drag;
    private Vector2? RightFrom;
    private int MenuBone = -1;
    private object? MenuPart;

    /// <summary>The mouse is moving something, not the camera.</summary>
    public bool Busy => Drag != null;

    /// <summary>How far under the top left corner messages start, where a picture has its name there.</summary>
    public float Below;

    /// <param name="passive">Another picture of the same scene: only draws, the mouse and keys are not for it.</param>
    public void Draw( OrbitCamera camera, Vector2 corner, Vector2 size, bool hovered, bool focused, bool passive = false ) {
        if( Player?.Sway is not { } sway || File == null ) return;
        var view = camera.View * camera.Projection( size.X / size.Y );
        Vector2? At( Vector3 world ) {
            var p = Vector4.Transform( new Vector4( world, 1 ), view );
            return p.W < 0.01f ? null : corner + new Vector2( p.X / p.W * 0.5f + 0.5f, 0.5f - p.Y / p.W * 0.5f ) * size;
        }
        Vector3 right = new( camera.View.M11, camera.View.M21, camera.View.M31 ), up = new( camera.View.M12, camera.View.M22, camera.View.M32 );
        float Pixels( Vector3 at, float radius ) => At( at ) is { } a && At( at + right * radius ) is { } b ? Vector2.Distance( a, b ) : 0;

        var (strands, solids) = sway.Shapes( Path );
        var state = Of( File );
        var chosen = state.Lit;
        var related = state.Related;
        var focus = chosen.Count > 0 || state.Bones.Count > 0;
        var draw = ImGui.GetWindowDrawList();
        var mouse = ImGui.GetMousePos();
        var grips = new List<Grip>();
        var lit = Under;
        if( !passive ) Under = null;
        draw.PushClipRect( corner, corner + size, true );

        var skeleton = Player.Scene.Caster.Skeleton!;
        var bone = -1;
        // Bones what is chosen hangs on, and the one under the mouse in a list
        var held = chosen.Where( p => p is not PhybChain ).SelectMany( PhybParts.Bones ).Select( b => b.Value ).Concat( state.Bones ).Append( BonePick.Shown ?? "" ).ToHashSet();
        if( Bones || BonePick.Waiting ) {
            var nearest = BonePick.Waiting ? 16f : 9f;
            for( var i = 0; i < skeleton.Count; i++ ) {
                if( At( sway.Bone( skeleton.Names[i] ).Translation ) is not { } at ) continue;
                if( skeleton.Parents[i] is >= 0 and var parent && At( sway.Bone( skeleton.Names[parent] ).Translation ) is { } from ) draw.AddLine( from, at, BonePick.Waiting ? 0x80FFFFFF : 0x30FFFFFF );
                draw.AddCircleFilled( at, BonePick.Waiting ? 3.5f : 2, BonePick.Waiting ? 0xE0FFFFFF : 0x70FFFFFF );
                if( Vector2.Distance( at, mouse ) is var away && away < nearest && ( !BonePick.Waiting || BonePick.Fits( skeleton.Names[i] ) ) ) (nearest, bone) = (away, i);
            }
        }
        // What is chosen comes last, over the rest; what goes with it just before
        int Rank( object? part ) => part == null ? 0 : chosen.Contains( part ) || part == lit ? 2 : related.Contains( part ) ? 1 : 0;
        if( Solids || chosen.Count > 0 ) foreach( var (name, part, shape, own) in solids.OrderBy( s => Rank( s.Part ) ) ) {
            var rank = Rank( part );
            if( rank < 2 && ( !Solids || part != null && !state.Shows( part ) || part == null && state.Solo.Count > 0 ) ) continue;
            if( At( shape.A ) is not { } a || At( shape.B ) is not { } b ) continue;
            var color = rank == 2 ? Bright : rank == 1 ? Beside : !own ? 0x50A0A0A0 : shape.Inside ? 0xB0FFC060 : 0xB06060FF;
            if( rank == 0 && focus ) color = color & 0xFFFFFF | 0x38000000;
            var width = rank == 2 ? 2.5f : 1.5f;
            var fill = rank == 0 ? 0 : color & 0xFFFFFF | ( rank == 2 ? 0x60000000u : 0x28000000u );
            float one = Pixels( shape.A, shape.Radius ), two = Pixels( shape.B, shape.Radius );
            if( shape.Normal is { } normal ) {
                // A plane: a square and which way it pushes.
                var side = Vector3.Normalize( Vector3.Cross( normal, MathF.Abs( normal.Y ) < 0.9f ? Vector3.UnitY : Vector3.UnitX ) ) * 0.12f;
                var across = Vector3.Cross( normal, side );
                Vector2?[] edge = [At( shape.A + side + across ), At( shape.A + side - across ), At( shape.A - side - across ), At( shape.A - side + across )];
                if( edge.All( e => e != null ) ) {
                    if( fill != 0 ) draw.AddQuadFilled( edge[0]!.Value, edge[1]!.Value, edge[2]!.Value, edge[3]!.Value, fill );
                    draw.AddQuad( edge[0]!.Value, edge[1]!.Value, edge[2]!.Value, edge[3]!.Value, color, width );
                }
                if( At( shape.A + normal * 0.08f ) is { } tip ) draw.AddLine( a, tip, color, width );
            }
            else Capsule( draw, a, one, b, two, fill, color, width );
            if( part == null ) continue;
            grips.Add( new( part, 2, ( a + b ) / 2, ( shape.A + shape.B ) / 2 ) );
            if( !chosen.Contains( part ) || BonePick.Waiting ) continue;
            if( part is PhybCapsule ) {
                grips.Add( new( part, 0, a, shape.A ) );
                grips.Add( new( part, 1, b, shape.B ) );
            }
            if( shape.Normal == null ) grips.Add( new( part, 3, a + new Vector2( 0, -one ), shape.A + up * shape.Radius ) );
            foreach( var grip in grips.Where( g => g.Part == part ) ) draw.AddCircleFilled( grip.Screen, 5, grip.Where == 3 ? 0xFF50E0FF : White );
        }
        if( Strands || chosen.Count > 0 ) foreach( var s in Enumerable.Range( 0, strands.Count ).OrderBy( i => Rank( strands[i].Chain ) ) ) {
            var (_, chain, points) = strands[s];
            var rank = Rank( chain );
            if( rank < 2 && ( !Strands || !state.Shows( chain ) ) ) continue;
            var color = rank == 2 ? Bright : rank == 1 ? Beside : focus ? Colors[s % Colors.Length] & 0xFFFFFF | 0x48000000 : Colors[s % Colors.Length];
            for( var i = 0; i < points.Length; i++ ) {
                if( At( points[i] ) is not { } at ) continue;
                if( i > 0 && At( points[i - 1] ) is { } last ) draw.AddLine( last, at, color, rank == 2 ? 4 : rank == 1 ? 3 : 2 );
                draw.AddCircleFilled( at, i == 0 ? 4 : 3, color );
                if( i < chain.Nodes.Count && chain.Nodes[i].Radius.Value > 0 ) draw.AddCircle( at, Pixels( points[i], chain.Nodes[i].Radius.Value ), color & 0xFFFFFF | ( rank == 2 ? 0xA0000000 : rank == 0 && focus ? 0x20000000u : 0x50000000 ), 16 );
                grips.Add( new( chain, i, at, points[i] ) );
            }
        }
        var heldAt = held.Where( n => skeleton.IndexOf( n ) >= 0 ).Select( n => At( sway.Bone( n ).Translation ) ).OfType<Vector2>().ToList();
        var centre = heldAt.Count > 0 ? heldAt.Average( p => p.X ) : 0;
        foreach( var name in held ) if( skeleton.IndexOf( name ) >= 0 && At( sway.Bone( name ).Translation ) is { } at ) {
            draw.AddCircleFilled( at, 5, 0xFF000000 );
            draw.AddCircleFilled( at, 4, state.Bones.Contains( name ) || name == BonePick.Shown ? Bright : Beside );
            // Names go outwards, so that those of a pair do not run into each other
            Words( draw, at + new Vector2( at.X < centre - 1 ? -9 - ImGui.CalcTextSize( name ).X : 9, -9 ), name, state.Bones.Contains( name ) || name == BonePick.Shown ? Bright : Beside );
        }
        if( passive ) { draw.PopClipRect(); return; }
        if( BonePick.Waiting ) {
            var hint = Gui.T( "点一根骨骼，Esc 取消¦Click a bone, Esc to stop" );
            Banner( draw, corner, hint );
            if( hovered && bone >= 0 && At( sway.Bone( skeleton.Names[bone] ).Translation ) is { } over ) {
                draw.AddCircle( over, 9, Bright, 0, 2.5f );
                Words( draw, over + new Vector2( 12, -9 ), $"{skeleton.Names[bone]}  {RigUi.Meaning( skeleton.Names[bone] )}", Bright );
                if( ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) BonePick.Offer( skeleton.Names[bone] );
            }
            draw.PopClipRect();
            return;
        }

        var grab = Drag == null && hovered ? grips.Where( g => Vector2.Distance( g.Screen, mouse ) < 11 ).OrderBy( g => Vector2.Distance( g.Screen, mouse ) - ( chosen.Contains( g.Part ) ? 5 : 0 ) ).FirstOrDefault() : null;
        if( grab != null ) Under = grab.Part;
        else if( hovered && Drag == null && bone >= 0 ) {
            draw.AddCircle( At( sway.Bone( skeleton.Names[bone] ).Translation ) ?? mouse, 6, White, 0, 2 );
            ImGui.SetTooltip( $"{skeleton.Names[bone]}  {RigUi.Meaning( skeleton.Names[bone] )}\n{Gui.T( "点一下选中，右键创建骨链或碰撞体¦Click to choose it, right click to make a chain or a collision shape" )}" );
        }
        if( grab != null ) ImGui.SetTooltip( grab.Part is PhybChain c ? $"{( grab.Where < c.Nodes.Count ? c.Nodes[grab.Where].BoneName.Value is { Length: > 0 } n ? n : Gui.T( "末端¦Tip" ) : "" )}\n{Gui.T( "拖动可以拉扯它试手感¦Drag to pull at it" )}"
            : $"{PhybEdit.NameOf( grab.Part )}\n{Gui.T( grab.Where == 3 ? "拖动改粗细¦Drag to resize" : "拖动移动¦Drag to move" )}" );

        Pull( sway, camera, size, mouse, right, up, Pixels );
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) && Drag == null ) {
            if( grab != null ) {
                Pick( File, grab.Part );
                Drag = new( grab, mouse, grab.Part is PhybChain ? [] : [.. Linked( File, grab.Part ).SelectMany( Remember )] );
            }
            else Down = mouse;
        }
        if( Down is { } down && ImGui.IsMouseReleased( ImGuiMouseButton.Left ) ) {
            if( Vector2.Distance( down, mouse ) < 4 ) { if( bone >= 0 ) PickBone( File, skeleton.Names[bone] ); else Pick( File, null, keep: ImGui.GetIO().KeyCtrl ); }
            Down = null;
        }
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) ) RightFrom = mouse;
        if( RightFrom is { } pressed && ImGui.IsMouseReleased( ImGuiMouseButton.Right ) ) {
            RightFrom = null;
            if( hovered && Vector2.Distance( pressed, mouse ) <= 4 ) {
                (MenuPart, MenuBone) = (grab?.Part, grab == null ? bone : -1);
                if( grab != null && !state.Picked.Contains( grab.Part ) ) Pick( File, grab.Part, false );
                ImGui.OpenPopup( "##physics" );
            }
        }
        Menu( skeleton );
        if( focused && !ImGui.GetIO().WantTextInput ) Keys();

        var text = ImGui.GetTime() < NoteUntil ? Note : strands.Count == 0 ? "还没有骨链：右键骨骼创建，或点列表上的 +¦No chains yet: right click a bone, or use + over the list" : "";
        if( text.Length > 0 ) Banner( draw, corner, Gui.T( text ) );
        draw.PopClipRect();
    }

    private void Banner( ImDrawListPtr draw, Vector2 corner, string text ) {
        draw.AddRectFilled( corner + new Vector2( 6, 6 + Below ), corner + new Vector2( 18, 12 + Below ) + ImGui.CalcTextSize( text ), 0xB0000000, 4 );
        draw.AddText( corner + new Vector2( 12, 9 + Below ), White, text );
    }

    private static void Words( ImDrawListPtr draw, Vector2 at, string text, uint color ) {
        draw.AddText( at + new Vector2( 1 ), 0xC0000000, text );
        draw.AddText( at, color, text );
    }

    /// <summary>The outline two circles and what is between them make, filled and drawn.</summary>
    private static void Capsule( ImDrawListPtr draw, Vector2 a, float one, Vector2 b, float two, uint fill, uint color, float width ) {
        var apart = Vector2.Distance( a, b );
        if( apart < 0.5f || apart <= MathF.Abs( one - two ) ) { // one lies in the other
            var (at, radius) = one >= two ? (a, one) : (b, two);
            if( fill != 0 ) draw.AddCircleFilled( at, radius, fill, 32 );
            draw.AddCircle( at, radius, color, 32, width );
            return;
        }
        var along = MathF.Atan2( b.Y - a.Y, b.X - a.X );
        var lean = MathF.Acos( Math.Clamp( ( one - two ) / apart, -1, 1 ) );
        void Path() {
            draw.PathClear();
            draw.PathArcTo( a, one, along + lean, along + MathF.Tau - lean, 20 );
            draw.PathArcTo( b, two, along - lean, along + lean, 20 );
        }
        if( fill != 0 ) { Path(); draw.PathFillConvex( fill ); }
        Path();
        draw.PathStroke( color, ImDrawFlags.Closed, width );
        draw.AddCircle( a, one, color & 0xFFFFFF | ( color >> 24 ) / 3 << 24, 24, 1 );
        draw.AddCircle( b, two, color & 0xFFFFFF | ( color >> 24 ) / 3 << 24, 24, 1 );
    }

    private Vector2? Down;

    private void Keys() {
        var state = Of( File! );
        var frame = ImGui.GetFrameCount();
        if( EffectSelection.Key( ImGuiKey.Z, ctrl: true ) && Playback.LastUndoFrame != frame ) { Playback.LastUndoFrame = frame; if( !File!.Command.TryUndo() ) Say( "没有可撤销的¦Nothing to undo" ); }
        else if( ( EffectSelection.Key( ImGuiKey.Y, ctrl: true ) || EffectSelection.Key( ImGuiKey.Z, ctrl: true, shift: true ) ) && Playback.LastUndoFrame != frame ) { Playback.LastUndoFrame = frame; if( !File!.Command.TryRedo() ) Say( "没有可重做的¦Nothing to redo" ); }
        else if( EffectSelection.Key( ImGuiKey.Escape ) ) Pick( File!, null );
        else if( EffectSelection.Key( ImGuiKey.F ) ) Focus();
        else if( state.Picked.Count == 0 ) return;
        else if( EffectSelection.Key( ImGuiKey.X ) || EffectSelection.Key( ImGuiKey.Delete ) ) Delete( File!, state.Picked );
        else if( EffectSelection.Key( ImGuiKey.M ) ) Mirror( File!, state.Picked );
        else if( EffectSelection.Key( ImGuiKey.C, ctrl: true ) ) CopyValues( state.Picked[^1] );
        else if( EffectSelection.Key( ImGuiKey.V, ctrl: true ) ) PasteValues( File!, state.Picked );
    }

    /// <summary>Goes up to what is chosen (F), or to all that moves.</summary>
    public void Focus() {
        if( File == null || Player?.Sway is not { } sway || View == null ) return;
        var state = Of( File );
        var (strands, solids) = sway.Shapes( Path );
        var points = strands.Where( s => state.Lit.Contains( s.Chain ) ).SelectMany( s => s.Points ).Concat( state.Bones.Where( b => sway.Skeleton.IndexOf( b ) >= 0 ).Select( b => sway.Bone( b ).Translation ) ).ToList();
        foreach( var shape in solids.Where( s => s.Part != null && state.Lit.Contains( s.Part ) ).Select( s => s.Shape ) ) foreach( var at in new[] { shape.A, shape.B } ) points.AddRange( [at - new Vector3( shape.Radius ), at + new Vector3( shape.Radius )] );
        if( points.Count == 0 && state.Lit.Count + state.Bones.Count == 0 ) points = [.. strands.SelectMany( s => s.Points )];
        if( points.Count == 0 ) return;
        Vector3 low = points.Aggregate( Vector3.Min ), high = points.Aggregate( Vector3.Max );
        foreach( var camera in View.Free ) camera.GoTo( camera.Goal with { Target = ( low + high ) / 2, Distance = Math.Clamp( Vector3.Distance( low, high ) * 2.4f, 0.4f, 30 ) } );
    }

    private void Pull( PhysicsSway sway, OrbitCamera camera, Vector2 size, Vector2 mouse, Vector3 right, Vector3 up, Func<Vector3, float, float> pixels ) {
        if( Drag is not { } drag ) return;
        var (part, where, _, world) = drag.Grip;
        if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
            sway.Held = null;
            Drag = null;
            if( drag.Moved ) Keep( drag.Values );
            return;
        }
        drag.Moved |= Vector2.Distance( mouse, drag.From ) > 3;
        if( !drag.Moved ) return;
        var perPixel = camera.PerPixel( world, size.Y );
        var by = ( right * ( mouse.X - drag.From.X ) - up * ( mouse.Y - drag.From.Y ) ) * perPixel;
        if( part is PhybChain chain ) { if( where > 0 ) sway.Held = (chain, where, world + by); return; }
        Restore( drag.Values );
        var twin = Linked( File!, part ).FirstOrDefault( p => p != part );
        var edit = twin == null ? null : EditOf( File! );
        // The same on the other side, mirrored
        void Both( ParsedFloat3 value, string bone, Vector3 move, int which ) {
            value.Value += move;
            if( twin != null ) PhybEdit.Places( twin )[which].Value += edit!.Across( bone, PhybParts.Bones( twin )[Math.Min( which, PhybParts.Bones( twin ).Length - 1 )].Value, move );
        }
        Vector3 Local( string bone ) => Matrix4x4.Invert( sway.Bone( bone ), out var inverse ) ? Vector3.TransformNormal( by, inverse ) : by;
        if( where == 3 ) {
            var wider = -( mouse.Y - drag.From.Y ) * perPixel;
            foreach( var each in Linked( File!, part ) ) if( PhybEdit.Thick( each ) is { } radius ) radius.Value = MathF.Max( 0.002f, radius.Value + wider );
            return;
        }
        if( part is PhybCapsule capsule ) {
            if( where != 1 ) Both( capsule.StartOffset, capsule.StartBone.Value, Local( capsule.StartBone.Value ), 0 );
            if( where != 0 ) Both( capsule.EndOffset, capsule.EndBone.Value, Local( capsule.EndBone.Value ), 1 );
        }
        else if( part is PhybSphere sphere ) Both( sphere.BoneOffset, sphere.Bone.Value, Local( sphere.Bone.Value ), 0 );
        else if( part is PhybNormalPlane plane ) Both( plane.BoneOffset, plane.Bone.Value, Local( plane.Bone.Value ), 0 );
    }

    // ===== Changing values by dragging: one undo step at the end =====

    private static List<(ParsedBase, object)> Remember( object part ) => Remember( [.. PhybEdit.Places( part ), .. PhybEdit.Thick( part ) is { } thick ? [thick] : Array.Empty<ParsedBase>()] );

    private static List<(ParsedBase, object)> Remember( params ParsedBase[] values ) => [.. values.Select( v => (v, v is ParsedFloat3 three ? ( object )three.Value : ( ( ParsedFloat )v ).Value) )];

    private static void Restore( List<(ParsedBase Value, object Before)> values ) {
        foreach( var (value, before) in values ) if( value is ParsedFloat3 three ) three.Value = ( Vector3 )before; else ( ( ParsedFloat )value ).Value = ( float )before;
    }

    private void Keep( List<(ParsedBase Value, object Before)> values ) => Try( File!, edit => {
        var now = Remember( [.. values.Select( v => v.Value )] );
        Restore( values );
        edit.Run( () => { foreach( var (value, next) in now ) if( value is ParsedFloat3 three ) PhybEdit.Set( three, ( Vector3 )next ); else PhybEdit.Set( ( ParsedFloat )value, ( float )next ); } );
    } );

    // ===== Right-click menu =====

    private void Menu( HavokSkeleton skeleton ) {
        if( !ImGui.BeginPopup( "##physics" ) ) return;
        if( MenuBone >= 0 ) {
            Gui.TextDisabled( $"{skeleton.Names[MenuBone]}  {RigUi.Meaning( skeleton.Names[MenuBone] )}" );
            BoneMenu( File!, [skeleton.Names[MenuBone]] );
        }
        else if( MenuPart != null ) PartMenu( File!, MenuPart );
        else Automatic( File! );
        ImGui.EndPopup();
    }
}
