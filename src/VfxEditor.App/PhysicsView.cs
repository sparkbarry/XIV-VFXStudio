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

/// <summary>A physics file (.phyb) at work on a character, where its chains and collision shapes are also made and changed.</summary>
internal sealed class PhysicsView {
    private static readonly uint[] Colors = [0xFF60D0FF, 0xFF70E070, 0xFFFFB060, 0xFFE080FF, 0xFFFFE070, 0xFF8080FF];
    private const uint White = 0xFFFFFFFF;

    public string Path { get; private set; } = "";
    private PhybFile? File;
    private SkillPlayer? Player;
    private List<(string Label, string Pap, int Clip)> Motions = [];
    private int Motion;
    private bool Strands = true, Solids = true, Bones = true;
    private float Shake = 0.4f;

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
            (Path, Motion, Chosen) = (path, 0, null);
        }
        // The game's idle and walks, then the animations of every .pap open in the editor (a mod's own included)
        var label = Motions.ElementAtOrDefault( Motion ).Label;
        Motions = [.. PhysicsStage.Motions( path ), .. OpenAnimations()];
        Motion = Math.Max( 0, Motions.FindIndex( m => m.Label == label ) );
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
        (Player, File) = (player, file);
        player.Sway?.Add( Path, file );
        player.Pose( 0, true );
        // Looks at what moves.
        if( !look || player.Sway?.Shapes( Path ).Strands.SelectMany( s => s.Points ).ToList() is not { Count: > 0 } points ) return;
        Vector3 low = points.Aggregate( Vector3.Min ), high = points.Aggregate( Vector3.Max );
        foreach( var camera in view.Free ) (camera.Target, camera.Distance) = (( low + high ) / 2, Math.Clamp( Vector3.Distance( low, high ) * 2.2f, 0.7f, 30 ));
    }

    public void Close() {
        if( Path.Length > 0 ) CharacterSetup.GiveBack();
        (Path, Player, File, Chosen, Drag) = ("", null, null, null, null);
    }

    private PhybEdit? Edit => File != null && Player?.Sway != null && Player.Scene.Caster.Skeleton is { } skeleton ? new( File, skeleton, Player.Scene.Caster.Model, Player.Sway.Others( Path ), Path ) : null;

    // ===== What is chosen =====

    private object? Chosen; // a chain or a collision shape
    private object? Under;  // the same, under the mouse in the picture or the list
    private string Note = "";
    private double NoteUntil;

    private void Say( string text ) => (Note, NoteUntil) = (text, ImGui.GetTime() + 5);

    private void Try( Action<PhybEdit> action ) {
        if( Edit is not { } edit ) return;
        try { action( edit ); }
        catch( Exception e ) { Say( e.Message ); }
    }

    private void Delete( object part ) => Try( edit => {
        edit.Delete( part );
        Chosen = null;
        Say( "已删除，Ctrl+Z 撤销¦Deleted, Ctrl+Z to undo" );
    } );

    private void Mirror( object part ) => Try( edit => {
        if( edit.Mirror( part ) is { } made ) Chosen = made;
        else Say( "另一侧没有对应的骨骼，或已经有骨链了¦No matching bones on the other side, or they have a chain" );
    } );

    // ===== Toolbar =====

    /// <summary>Its part of the toolbar. True when another animation was picked.</summary>
    public bool Controls( SkillPlayer player ) {
        var changed = false;
        ImGui.SetNextItemWidth( 90 * ImGuiHelpers.GlobalScale );
        if( Gui.BeginCombo( "##motion", Motions[Motion].Label ) ) {
            if( ImGui.IsWindowAppearing() ) { // a .pap opened since: its animations too
                var label = Motions[Motion].Label;
                Motions = [.. PhysicsStage.Motions( Path ), .. OpenAnimations()];
                Motion = Math.Max( 0, Motions.FindIndex( m => m.Label == label ) );
            }
            for( var i = 0; i < Motions.Count; i++ ) if( Gui.Selectable( Motions[i].Label, i == Motion ) ) (Motion, changed) = (i, true);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth( 90 * ImGuiHelpers.GlobalScale );
        Gui.SliderFloat( "##shake", ref Shake, 0, 1, "晃动 %.1f¦shake %.1f" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "让身体左右晃，看甩动效果¦Swings the body to show the physics" );
        player.Shake = Drag == null ? Shake : 0; // holds still while something is placed
        ImGui.SameLine();
        Gui.Checkbox( "骨链¦Chains", ref Strands );
        ImGui.SameLine();
        Gui.Checkbox( "碰撞体¦Collision", ref Solids );
        ImGui.SameLine();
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
        if( Chosen is PhybChain gone && !strands.Any( s => s.Chain == gone ) && !File.Simulation.Simulators.Any( s => s.Chains.Contains( gone ) ) || Chosen is not (null or PhybChain) && !solids.Any( s => s.Part == Chosen ) ) Chosen = null;
        var draw = ImGui.GetWindowDrawList();
        var mouse = ImGui.GetMousePos();
        var grips = new List<Grip>();
        var lit = Under;
        if( !passive ) Under = null;
        draw.PushClipRect( corner, corner + size, true );

        var skeleton = Player.Scene.Caster.Skeleton!;
        var bone = -1;
        if( Bones ) {
            var nearest = 9f;
            for( var i = 0; i < skeleton.Count; i++ ) {
                if( At( sway.Bone( skeleton.Names[i] ).Translation ) is not { } at ) continue;
                if( skeleton.Parents[i] is >= 0 and var parent && At( sway.Bone( skeleton.Names[parent] ).Translation ) is { } from ) draw.AddLine( from, at, 0x30FFFFFF );
                draw.AddCircleFilled( at, 2, 0x70FFFFFF );
                if( Vector2.Distance( at, mouse ) is var away && away < nearest ) (nearest, bone) = (away, i);
            }
        }
        if( Solids ) foreach( var (name, part, shape, own) in solids ) {
            if( At( shape.A ) is not { } a || At( shape.B ) is not { } b ) continue;
            var on = part != null && ( part == Chosen || part == lit );
            var color = on ? White : !own ? 0x50A0A0A0 : shape.Inside ? 0xB0FFC060 : 0xB06060FF;
            var width = on ? 2.5f : 1.5f;
            float one = Pixels( shape.A, shape.Radius ), two = Pixels( shape.B, shape.Radius );
            if( shape.Normal is { } normal ) {
                // A plane: a square and which way it pushes.
                var side = Vector3.Normalize( Vector3.Cross( normal, MathF.Abs( normal.Y ) < 0.9f ? Vector3.UnitY : Vector3.UnitX ) ) * 0.12f;
                var across = Vector3.Cross( normal, side );
                Vector2?[] edge = [At( shape.A + side + across ), At( shape.A + side - across ), At( shape.A - side - across ), At( shape.A - side + across )];
                if( edge.All( e => e != null ) ) draw.AddQuad( edge[0]!.Value, edge[1]!.Value, edge[2]!.Value, edge[3]!.Value, color, width );
                if( At( shape.A + normal * 0.08f ) is { } tip ) draw.AddLine( a, tip, color, width );
            }
            else {
                draw.AddCircle( a, one, color, 24, width );
                if( Vector2.Distance( a, b ) > 0.5f ) {
                    draw.AddCircle( b, two, color, 24, width );
                    var along = Vector2.Normalize( b - a );
                    var across = new Vector2( -along.Y, along.X );
                    draw.AddLine( a + across * one, b + across * two, color, width );
                    draw.AddLine( a - across * one, b - across * two, color, width );
                }
            }
            if( part == null ) continue;
            grips.Add( new( part, 2, ( a + b ) / 2, ( shape.A + shape.B ) / 2 ) );
            if( part != Chosen ) continue;
            if( part is PhybCapsule ) {
                grips.Add( new( part, 0, a, shape.A ) );
                grips.Add( new( part, 1, b, shape.B ) );
            }
            if( shape.Normal == null ) grips.Add( new( part, 3, a + new Vector2( 0, -one ), shape.A + up * shape.Radius ) );
            foreach( var grip in grips.Where( g => g.Part == part ) ) draw.AddCircleFilled( grip.Screen, 5, grip.Where == 3 ? 0xFF50E0FF : White );
        }
        if( Strands ) for( var s = 0; s < strands.Count; s++ ) {
            var (_, chain, points) = strands[s];
            var on = chain == Chosen || chain == lit;
            var color = on ? White : Colors[s % Colors.Length];
            for( var i = 0; i < points.Length; i++ ) {
                if( At( points[i] ) is not { } at ) continue;
                if( i > 0 && At( points[i - 1] ) is { } last ) draw.AddLine( last, at, color, on ? 3.5f : 2 );
                draw.AddCircleFilled( at, i == 0 ? 4 : 3, color );
                if( i < chain.Nodes.Count && chain.Nodes[i].Radius.Value > 0 ) draw.AddCircle( at, Pixels( points[i], chain.Nodes[i].Radius.Value ), color & 0x50FFFFFF, 16 );
                grips.Add( new( chain, i, at, points[i] ) );
            }
        }

        if( passive ) { draw.PopClipRect(); return; }
        var grab = Drag == null && hovered ? grips.Where( g => Vector2.Distance( g.Screen, mouse ) < 11 ).OrderBy( g => Vector2.Distance( g.Screen, mouse ) - ( g.Part == Chosen ? 5 : 0 ) ).FirstOrDefault() : null;
        if( grab != null ) Under = grab.Part;
        else if( hovered && Drag == null && bone >= 0 ) {
            draw.AddCircle( At( sway.Bone( skeleton.Names[bone] ).Translation ) ?? mouse, 6, White, 0, 2 );
            ImGui.SetTooltip( $"{skeleton.Names[bone]}\n{Gui.T( "右键：从这里创建骨链或碰撞体¦Right click: make a chain or a collision shape here" )}" );
        }
        if( grab != null ) ImGui.SetTooltip( grab.Part is PhybChain c ? $"{( grab.Where < c.Nodes.Count ? c.Nodes[grab.Where].BoneName.Value is { Length: > 0 } n ? n : Gui.T( "末端¦Tip" ) : "" )}\n{Gui.T( "拖动可以拉扯它试手感¦Drag to pull at it" )}"
            : $"{PhybEdit.NameOf( grab.Part )}\n{Gui.T( grab.Where == 3 ? "拖动改粗细¦Drag to resize" : "拖动移动¦Drag to move" )}" );

        Pull( sway, camera, size, mouse, right, up, Pixels );
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) && Drag == null ) {
            if( grab != null ) {
                Chosen = grab.Part;
                VfxEditor.Standalone.Reveal.Show( grab.Part ); // the phyb editor goes to it
                Drag = new( grab, mouse, grab.Part is PhybChain ? [] : Remember( grab.Part ) );
            }
            else Down = mouse;
        }
        if( Down is { } down && ImGui.IsMouseReleased( ImGuiMouseButton.Left ) ) {
            if( Vector2.Distance( down, mouse ) < 4 ) Chosen = null;
            Down = null;
        }
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) ) RightFrom = mouse;
        if( RightFrom is { } pressed && ImGui.IsMouseReleased( ImGuiMouseButton.Right ) ) {
            RightFrom = null;
            if( hovered && Vector2.Distance( pressed, mouse ) <= 4 ) {
                (MenuPart, MenuBone) = (grab?.Part, grab == null ? bone : -1);
                if( grab != null ) Chosen = grab.Part;
                ImGui.OpenPopup( "##physics" );
            }
        }
        Menu( skeleton );
        if( focused && !ImGui.GetIO().WantTextInput ) Keys();

        var text = ImGui.GetTime() < NoteUntil ? Note : strands.Count == 0 ? "还没有骨链：右键骨骼创建，或点左侧的“自动创建骨链”¦No chains yet: right click a bone, or use the buttons on the left" : "";
        if( text.Length > 0 ) {
            draw.AddRectFilled( corner + new Vector2( 6, 6 + Below ), corner + new Vector2( 18, 12 + Below ) + Gui.CalcTextSize( text ), 0xB0000000, 4 );
            draw.AddText( corner + new Vector2( 12, 9 + Below ), White, Gui.T( text ) );
        }
        draw.PopClipRect();
    }

    private Vector2? Down;

    private void Keys() {
        if( EffectSelection.Key( ImGuiKey.Z, ctrl: true ) ) { if( !File!.Command.TryUndo() ) Say( "没有可撤销的¦Nothing to undo" ); }
        else if( EffectSelection.Key( ImGuiKey.Y, ctrl: true ) || EffectSelection.Key( ImGuiKey.Z, ctrl: true, shift: true ) ) { if( !File!.Command.TryRedo() ) Say( "没有可重做的¦Nothing to redo" ); }
        else if( EffectSelection.Key( ImGuiKey.Escape ) ) Chosen = null;
        else if( Chosen == null ) return;
        else if( EffectSelection.Key( ImGuiKey.X ) || EffectSelection.Key( ImGuiKey.Delete ) ) Delete( Chosen );
        else if( EffectSelection.Key( ImGuiKey.M ) ) Mirror( Chosen );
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
        Vector3 Local( string bone ) => Matrix4x4.Invert( sway.Bone( bone ), out var inverse ) ? Vector3.TransformNormal( by, inverse ) : by;
        if( where == 3 ) {
            var wider = -( mouse.Y - drag.From.Y ) * perPixel;
            var radius = part is PhybCapsule c ? c.Radius : ( ( PhybSphere )part ).Thickness;
            radius.Value = MathF.Max( 0.002f, radius.Value + wider );
            return;
        }
        if( part is PhybCapsule capsule ) {
            if( where != 1 ) capsule.StartOffset.Value += Local( capsule.StartBone.Value );
            if( where != 0 ) capsule.EndOffset.Value += Local( capsule.EndBone.Value );
        }
        else if( part is PhybSphere sphere ) sphere.BoneOffset.Value += Local( sphere.Bone.Value );
        else if( part is PhybNormalPlane plane ) plane.BoneOffset.Value += Local( plane.Bone.Value );
    }

    // ===== Changing values by dragging: one undo step at the end =====

    private static List<(ParsedBase, object)> Remember( object part ) => part switch {
        PhybCapsule c => Remember( c.StartOffset, c.EndOffset, c.Radius ), PhybSphere s => Remember( s.BoneOffset, s.Thickness ), PhybNormalPlane p => Remember( p.BoneOffset, p.Thickness ),
        PhybChain c => Remember( [c.Dampening, .. c.Nodes.SelectMany( n => new ParsedBase[] { n.Radius, n.AttractByAnimation, n.WindScale, n.GravityScale, n.ConeMaxAngle } )] ), _ => [],
    };

    private static List<(ParsedBase, object)> Remember( params ParsedBase[] values ) => [.. values.Select( v => (v, v is ParsedFloat3 three ? ( object )three.Value : ( ( ParsedFloat )v ).Value) )];

    private static void Restore( List<(ParsedBase Value, object Before)> values ) {
        foreach( var (value, before) in values ) if( value is ParsedFloat3 three ) three.Value = ( Vector3 )before; else ( ( ParsedFloat )value ).Value = ( float )before;
    }

    private void Keep( List<(ParsedBase Value, object Before)> values ) => Try( edit => {
        var now = Remember( [.. values.Select( v => v.Value )] );
        Restore( values );
        edit.Run( () => { foreach( var (value, next) in now ) if( value is ParsedFloat3 three ) PhybEdit.Set( three, ( Vector3 )next ); else PhybEdit.Set( ( ParsedFloat )value, ( float )next ); } );
    } );

    // ===== Right-click menu =====

    private void Menu( HavokSkeleton skeleton ) {
        if( !ImGui.BeginPopup( "##physics" ) ) return;
        if( MenuBone >= 0 ) {
            Gui.TextDisabled( skeleton.Names[MenuBone] );
            if( Gui.BeginMenu( "从这里创建骨链¦Chain from here" ) ) {
                foreach( var feel in PhysicsFeel.All ) if( Gui.MenuItem( feel.Name ) ) Try( edit => Chosen = edit.AddChain( MenuBone, feel, ( Chosen as PhybChain )?.Simulator ) );
                ImGui.EndMenu();
            }
            if( Gui.MenuItem( "沿骨骼加胶囊碰撞体¦Capsule along the bone" ) ) Try( edit => Chosen = edit.AddCapsule( MenuBone ) );
            if( Gui.MenuItem( "加球形碰撞体¦Sphere here" ) ) Try( edit => Chosen = edit.AddSphere( MenuBone ) );
        }
        else if( MenuPart != null ) PartMenu( MenuPart );
        else Automatic( true );
        ImGui.EndPopup();
    }

    private void PartMenu( object part ) {
        Gui.TextDisabled( PhybEdit.NameOf( part ) );
        if( part is PhybChain chain ) {
            if( Gui.BeginMenu( "换手感¦Change feel" ) ) {
                foreach( var feel in PhysicsFeel.All ) if( Gui.MenuItem( feel.Name ) ) Try( edit => edit.Apply( chain, feel ) );
                ImGui.EndMenu();
            }
        }
        else if( Gui.MenuItem( "让所有骨链避开它¦Keep every chain off it" ) ) Try( edit => edit.AvoidAll( PhybEdit.NameOf( part ) ) );
        if( Gui.MenuItem( "镜像到另一侧¦Mirror to the other side", "M" ) ) Mirror( part );
        if( Gui.MenuItem( "删除¦Delete", "X" ) ) Delete( part );
    }

    private void Automatic( bool menu ) {
        if( menu ? Gui.MenuItem( "自动创建骨链¦Make missing chains" ) : Gui.Button( "自动创建骨链¦Make missing chains" ) )
            Try( edit => Say( edit.AddMissing() is > 0 and var n ? $"新建 {n} 条骨链¦{n} chains made" : "没有缺物理的附加骨骼。可以右键任意骨骼创建¦No extra bones lack a chain. Right click any bone to make one" ) );
        if( !menu && ImGui.IsItemHovered() ) Gui.SetTooltip( "给还没有物理的附加骨骼（j_ex_…）各建一条¦One for each extra bone (j_ex_…) that has none" );
        if( menu ? Gui.MenuItem( "自动创建身体碰撞体¦Make body collision" ) : Gui.Button( "自动创建身体碰撞体¦Make body collision" ) )
            Try( edit => Say( edit.AddBody() is > 0 and var n ? $"新建 {n} 个碰撞体，骨链会避开它们¦{n} shapes made; chains keep off them" : "已经有了，或这个角色没有人形骨骼¦Already there, or not a human skeleton" ) );
        if( !menu && ImGui.IsItemHovered() ) Gui.SetTooltip( "按身体粗细生成，并让骨链避开¦Fitted to the body; chains keep off them" );
    }

    // ===== Side panel =====

    private List<(ParsedBase Value, object Before)>? Sliding;

    /// <summary>Takes the outliner's place. False when no physics file is shown.</summary>
    public bool Panel() {
        if( File == null || Player?.Sway is not { } sway ) return false;
        Automatic( false );
        ImGui.Separator();
        var (strands, solids) = sway.Shapes( Path );
        var chosen = Chosen;
        ImGui.BeginChild( "##parts", new Vector2( 0, chosen == null ? -ImGui.GetTextLineHeightWithSpacing() * 3 : ImGui.GetContentRegionAvail().Y * 0.42f ), ImGuiChildFlags.Borders );
        void List( string title, IEnumerable<(object Part, string Detail)> parts ) {
            var all = parts.ToList();
            if( !Gui.CollapsingHeader( $"{Gui.T( title )}  {all.Count}###{title}", ImGuiTreeNodeFlags.DefaultOpen ) ) return;
            using var list = ImRaii.PushId( title ); // the two lists' rows had the same ids (ImGui: "conflicting ID")
            for( var i = 0; i < all.Count; i++ ) {
                var part = all[i].Part;
                ImGui.PushID( i );
                if( ImGui.Selectable( $"{PhybEdit.NameOf( part )}###part", part == Chosen ) ) { Chosen = part; VfxEditor.Standalone.Reveal.Show( part ); }
                if( ImGui.IsItemHovered() ) Under = part;
                if( ImGui.BeginPopupContextItem() ) { PartMenu( part ); ImGui.EndPopup(); }
                ImGui.SameLine();
                Gui.TextDisabled( all[i].Detail );
                ImGui.PopID();
            }
        }
        List( "骨链¦Chains", File.Simulation.Simulators.SelectMany( s => s.Chains ).Select( c => (( object )c, $"{c.Nodes.Count - 1} 节¦{c.Nodes.Count - 1} bones") ) );
        List( "碰撞体¦Collision", solids.Where( s => s.Part != null ).Select( s => (s.Part, s.Part is PhybCapsule ? "胶囊¦capsule" : s.Part is PhybSphere ? "球¦sphere" : "平面¦plane") ) );
        ImGui.EndChild();
        if( chosen == null ) {
            Gui.TextWrapped( "在画面里右键骨骼创建；拖动碰撞体移动，拖动骨链试手感¦Right click a bone in the picture to make parts; drag shapes to move them, drag chains to pull at them" );
            return true;
        }
        Gui.SeparatorText( PhybEdit.NameOf( chosen ) );
        ImGui.BeginChild( "##values" );
        ImGui.PushItemWidth( -110 * ImGuiHelpers.GlobalScale );
        if( chosen is PhybChain chain ) {
            if( Gui.BeginCombo( "手感¦Feel", "选预设…¦Pick a preset…" ) ) {
                foreach( var feel in PhysicsFeel.All ) if( Gui.Selectable( feel.Name ) ) Try( edit => edit.Apply( chain, feel ) );
                ImGui.EndCombo();
            }
            Slider( chain, "重力¦Gravity", chain.Nodes.Skip( 1 ).Select( n => n.GravityScale ), 0, 2 );
            Slider( chain, "保持形状¦Keep shape", chain.Nodes.Skip( 1 ).Select( n => n.AttractByAnimation ), 0, 0.3f, "越大越贴着动作，不乱晃¦Higher follows the animation more closely" );
            Slider( chain, "阻力¦Damping", [chain.Dampening], 0, 0.5f, "越大停得越快¦Higher comes to rest sooner" );
            Slider( chain, "受风¦Wind", chain.Nodes.Select( n => n.WindScale ), 0, 0.1f );
            Slider( chain, "摆动范围°¦Swing °", chain.Nodes.SkipLast( 1 ).Select( n => n.ConeMaxAngle ), 0, 180, unit: MathF.PI / 180 );
            Slider( chain, "粗细¦Thickness", chain.Nodes.Select( n => n.Radius ), 0, 0.15f, "碰到碰撞体时留出的距离¦How far it stays off collision shapes" );
            Gui.SeparatorText( "避开¦Keeps off" );
            Try( edit => {
                var shapes = edit.Shapes.ToList();
                for( var i = 0; i < shapes.Count; i++ ) {
                    var name = shapes[i];
                    var on = edit.Avoids( chain, name );
                    ImGui.PushID( i );
                    if( ImGui.Checkbox( name, ref on ) ) edit.Avoid( chain, name, on );
                    ImGui.PopID();
                }
            } );
        }
        else if( chosen is PhybCapsule capsule ) {
            Slider( capsule, "粗细¦Thickness", [capsule.Radius], 0.002f, 0.5f );
            Gui.TextDisabled( $"{capsule.StartBone.Value} → {capsule.EndBone.Value}" );
        }
        else if( chosen is PhybSphere sphere ) Slider( sphere, "半径¦Radius", [sphere.Thickness], 0.002f, 0.5f );
        ImGui.PopItemWidth();
        if( Gui.Button( "镜像¦Mirror" ) ) Mirror( chosen );
        ImGui.SameLine();
        if( Gui.Button( "删除¦Delete" ) ) Delete( chosen );
        if( chosen is not PhybChain && Gui.Button( "让所有骨链避开它¦Keep every chain off it" ) ) Try( edit => edit.AvoidAll( PhybEdit.NameOf( chosen ) ) );
        ImGui.EndChild();
        return true;
    }

    /// <summary>One slider for a value all along a chain. A chain that gets softer towards its tip goes on doing so.</summary>
    private void Slider( object part, string label, IEnumerable<ParsedFloat> values, float low, float high, string help = "", float unit = 1 ) {
        var all = values.ToList();
        if( all.Count == 0 ) return;
        var now = all.Average( v => v.Value ) / unit;
        var next = now;
        var changed = Gui.SliderFloat( label, ref next, low, high, high > 10 ? "%.0f" : "%.3f" );
        if( ImGui.IsItemActivated() ) Sliding = Remember( part );
        if( changed && Sliding != null ) {
            var before = Sliding.Where( s => s.Value is ParsedFloat v && all.Contains( v ) ).ToDictionary( s => ( ParsedFloat )s.Value, s => ( float )s.Before );
            var middle = before.Values.Average();
            foreach( var value in all ) value.Value = middle < 1e-5f ? next * unit : before[value] * next * unit / middle;
        }
        if( ImGui.IsItemDeactivated() && Sliding is { } done ) {
            Sliding = null;
            Keep( done );
        }
        if( help.Length > 0 && ImGui.IsItemHovered() ) Gui.SetTooltip( help );
    }
}
