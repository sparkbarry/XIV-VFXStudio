using System.Globalization;
using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

/// <summary>Selecting and transforming nodes in the preview, with Blender's mouse and keys.</summary>
internal sealed class ViewportTools( EffectSelection selection, Func<OrbitCamera> looking ) {
    private enum Mode { None, Move, Rotate, Scale }

    private const uint Orange = 0xFF2C9CFF, Bright = 0xFF9CD4FF, Shade = 0xB0000000;
    private static readonly uint[] AxisColors = [0xFF4040F0, 0xFF40D060, 0xFFF08040];

    private OrbitCamera Camera => looking();

    // Where things are on screen this frame.
    private Vector2 Corner, Size;
    private Matrix4x4 ViewProjection;
    private readonly List<(AvfxNode Node, Vector3 World, Matrix4x4 Frame)> Points = [];

    private Mode Current;
    private int Axis = -1;        // 0 X, 1 Y, 2 Z
    private bool Plane;           // everything but that axis
    private string Typed = "";
    private Vector2 Start;
    private Vector3 Pivot;
    private bool Applied;
    private string Applying = "";
    private Dictionary<AvfxNode, Matrix4x4> Frames = [];

    private bool Boxing;
    private Vector2? BoxFrom;
    private Vector2 Down;
    private bool Pressed;
    private Vector2? RightFrom;
    private readonly SelectionMenu Menu = new( selection );

    /// <summary>The particles that show at a place in the picture (0..1).</summary>
    public Func<Vector2, List<AvfxNode>> Seen = _ => [];

    /// <summary>Takes clicks while something is being placed: a line from the eye, and where that is on screen.</summary>
    public Action<Vector3, Vector3, Vector2>? Place;
    /// <summary>Drawn over the picture.</summary>
    public Action<ImDrawListPtr>? Overlay;

    /// <summary>The mouse belongs to a tool, not to the camera.</summary>
    public bool Busy => Current != Mode.None || Boxing;

    public Vector2? Screen( Vector3 world ) {
        var p = Vector4.Transform( new Vector4( world, 1 ), ViewProjection );
        return p.W < 0.01f ? null : Corner + new Vector2( p.X / p.W * 0.5f + 0.5f, 0.5f - p.Y / p.W * 0.5f ) * Size;
    }

    public void Update( AvfxRuntime runtime, Vector2 corner, Vector2 size, bool hovered, bool focused ) {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect( corner, corner + size, true );
        Marks( draw, runtime, Camera, corner, size );
        Menu.Draw( Everything, () => {
            ImGui.Separator();
            var any = selection.Nodes.Count > 0;
            if( Gui.MenuItem( "移动¦Move", "G", false, any ) ) Begin( Mode.Move );
            if( Gui.MenuItem( "旋转¦Rotate", "R", false, any ) ) Begin( Mode.Rotate );
            if( Gui.MenuItem( "缩放¦Scale", "S", false, any ) ) Begin( Mode.Scale );
            if( Gui.MenuItem( "对准选中¦Look at selection", ".", false, any ) ) Focus();
            if( Gui.MenuItem( "框选¦Box select", "B" ) ) Boxing = true;
        } );
        if( Menu.Hot is { } hot ) foreach( var (node, world, _) in Points ) if( node == hot && Screen( world ) is { } at ) draw.AddCircle( at, 14, 0xFFFFFFFF, 0, 3 );

        if( Current != Mode.None ) Transform( draw );
        else {
            if( focused && !ImGui.GetIO().WantTextInput ) Keys();
            Mouse( draw, hovered );
        }
        if( selection.Note.Length > 0 && Current == Mode.None ) Caption( draw, selection.Note );
        draw.PopClipRect();
    }

    /// <summary>Draws where things are and what is selected over another picture of the same scene; the mouse is not in it.</summary>
    public void Show( AvfxRuntime runtime, OrbitCamera from, Vector2 corner, Vector2 size ) {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect( corner, corner + size, true );
        Marks( draw, runtime, from, corner, size );
        draw.PopClipRect();
    }

    private void Marks( ImDrawListPtr draw, AvfxRuntime runtime, OrbitCamera from, Vector2 corner, Vector2 size ) {
        (Corner, Size) = (corner, size);
        ViewProjection = from.View * from.Projection( size.X / size.Y );
        Points.Clear();
        foreach( var p in runtime.Particles ) if( p.Node != null ) Points.Add( (p.Node, p.Position, runtime.FrameOf( p )) );
        foreach( var e in runtime.Emitters ) if( e.Node != null && !e.Dead ) Points.Add( (e.Node, e.Position, runtime.FrameOf( e )) );

        foreach( var (node, at, frame) in runtime.LightPlaces() ) Points.Add( (node, at, frame) );

        foreach( var (node, world, _) in Points ) if( node is AvfxEffector && Screen( world ) is { } lamp ) {
            // A little sun where each light is.
            draw.AddCircleFilled( lamp, 4, 0xFF60D8FF );
            for( var i = 0; i < 8; i++ ) if( new Vector2( MathF.Cos( i * MathF.PI / 4 ), MathF.Sin( i * MathF.PI / 4 ) ) is var ray ) draw.AddLine( lamp + ray * 6, lamp + ray * 9, 0xFF60D8FF, 1.5f );
        }
        Overlay?.Invoke( draw );
        foreach( var (node, world, _) in Points ) if( selection.Has( node ) && Screen( world ) is { } at ) draw.AddCircle( at, node is AvfxParticle ? 6 : node is AvfxEmitter ? 9 : 12, node == selection.Active ? Bright : Orange, 0, 2 );
    }

    /// <summary>How far under the top left corner messages start, where a picture has its name there.</summary>
    public float Below;

    private void Caption( ImDrawListPtr draw, string text ) {
        var size = Gui.CalcTextSize( text );
        draw.AddRectFilled( Corner + new Vector2( 6, 6 + Below ), Corner + new Vector2( 18, 12 + Below ) + size, Shade, 4 );
        draw.AddText( Corner + new Vector2( 12, 9 + Below ), 0xFFFFFFFF, Gui.T( text ) );
    }

    // ===== Selecting =====

    private IEnumerable<AvfxNode> Everything() => EffectBatch.All( selection.File! ).Where( n => n is AvfxParticle or AvfxEmitter or AvfxEffector );

    private void Keys() {
        if( selection.HandleKeys( Everything, out var duplicated ) ) {
            if( duplicated ) Begin( Mode.Move );
            return;
        }
        if( EffectSelection.Key( ImGuiKey.B ) ) Boxing = true;
        else if( EffectSelection.Key( ImGuiKey.Escape ) ) { Boxing = false; BoxFrom = null; Place = null; }
        else if( EffectSelection.Key( ImGuiKey.G ) ) Begin( Mode.Move );
        else if( EffectSelection.Key( ImGuiKey.R ) ) Begin( Mode.Rotate );
        else if( EffectSelection.Key( ImGuiKey.S ) ) Begin( Mode.Scale );
        else if( EffectSelection.Key( ImGuiKey.KeypadDecimal ) || EffectSelection.Key( ImGuiKey.Period ) ) Focus();
    }

    /// <summary>Looks at the selection.</summary>
    public void Focus() {
        var at = Points.Where( p => selection.Has( p.Node ) ).Select( p => p.World ).ToList();
        if( at.Count == 0 ) return;
        Camera.Target = at.Aggregate( Vector3.Zero, ( a, b ) => a + b ) / at.Count;
        Camera.Distance = Math.Clamp( at.Max( p => Vector3.Distance( p, Camera.Target ) ) * 3, 2, 50 );
    }

    private void Mouse( ImDrawListPtr draw, bool hovered ) {
        var mouse = ImGui.GetMousePos();
        var io = ImGui.GetIO();
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) {
            (Down, Pressed) = (mouse, true);
            if( Boxing ) BoxFrom = mouse;
        }
        if( Boxing ) {
            draw.AddText( mouse + new Vector2( 14, 10 ), 0xFFFFFFFF, Gui.T( "拖动框选¦Drag a box" ) );
            if( BoxFrom is { } from ) {
                Vector2 low = Vector2.Min( from, mouse ), high = Vector2.Max( from, mouse );
                draw.AddRectFilled( low, high, 0x202C9CFF );
                draw.AddRect( low, high, Orange );
                if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                    var inside = Points.Where( p => Screen( p.World ) is { } at && at.X >= low.X && at.Y >= low.Y && at.X <= high.X && at.Y <= high.Y ).Select( p => p.Node ).Where( n => !selection.Locked.Contains( n ) ).Distinct().ToList();
                    if( io.KeyCtrl ) selection.Nodes.RemoveAll( inside.Contains );
                    else selection.Set( io.KeyShift ? selection.Nodes.Union( inside ) : inside );
                    (Boxing, BoxFrom, Pressed) = (false, null, false);
                }
            }
            return;
        }
        // A right click opens the menu; a right drag moves the view.
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) ) RightFrom = mouse;
        if( RightFrom is { } pressed && !ImGui.IsMouseDown( ImGuiMouseButton.Right ) ) {
            RightFrom = null;
            if( hovered && Vector2.Distance( mouse, pressed ) <= 4 ) Menu.Open( Under( mouse ) );
        }
        if( !Pressed || ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) return;
        Pressed = false;
        if( !hovered || Vector2.Distance( mouse, Down ) > 4 ) return; // that was a drag
        if( Place != null ) {
            var flat = new Vector2( ( mouse.X - Corner.X ) / Size.X * 2 - 1, 1 - ( mouse.Y - Corner.Y ) / Size.Y * 2 );
            var (from, direction) = Camera.Ray( flat, ViewProjection );
            Place( from, direction, mouse );
            return;
        }
        var near = Under( mouse ).Where( n => !selection.Locked.Contains( n ) ).ToList(); // locked ones are not picked
        // Clicking the same spot again takes the next one underneath.
        var next = near.Count == 0 ? null : selection.Nodes.Count == 1 && near.IndexOf( selection.Nodes[0] ) is var i and >= 0 && !io.KeyShift ? near[( i + 1 ) % near.Count] : near[0];
        if( next != null || !io.KeyShift ) selection.Click( next, io.KeyShift );
    }

    /// <summary>Lights by their suns, particles by their picture, then whatever has its centre there.</summary>
    private List<AvfxNode> Under( Vector2 mouse ) {
        var near = Points.Select( p => (p.Node, Distance: Screen( p.World ) is { } at ? Vector2.Distance( at, mouse ) : float.MaxValue) ).Where( p => p.Distance < 28 )
            .OrderBy( p => p.Distance + ( p.Node is AvfxEmitter ? 6 : 0 ) ).ToList();
        return [.. near.Where( p => p.Node is AvfxEffector && p.Distance < 12 ).Select( p => p.Node ).Concat( Seen( ( mouse - Corner ) / Size ) ).Concat( near.Select( p => p.Node ) ).Distinct()];
    }

    /// <summary>Moves what is selected, as a whole, to a place.</summary>
    public bool MoveTo( Vector3 target ) {
        if( selection.Active is AvfxParticle && WorldOf( selection.Active ) is { } current ) {
            return selection.Movable.AddToKeys( 0, target - current );
        }
        var there = Points.Where( p => selection.Has( p.Node ) ).GroupBy( p => p.Node ).Select( g => g.First() ).ToList();
        if( there.Count == 0 ) return false;
        var by = target - there.Aggregate( Vector3.Zero, ( a, p ) => a + p.World ) / there.Count;
        return selection.Movable.Move( n => there.FirstOrDefault( p => p.Node == n ) is { Node: not null } p && Matrix4x4.Invert( p.Frame, out var local ) ? Vector3.TransformNormal( by, local ) : by );
    }

    // ===== Moving, rotating, scaling =====

    /// <summary>Starts moving (1), rotating (2) or scaling (3) from a button, as the keys do.</summary>
    public void Begin( int mode ) => Begin( ( Mode )mode );

    /// <summary>
    /// Where the node sits in world space. For a particle, returns parent emitter position + the particle's own
    /// Position property value rather than a single simulated flying particle's live position (#20).
    /// </summary>
    public Vector3? WorldOf( AvfxNode node ) {
        if( node is AvfxParticle particle && selection.File is { } file ) {
            var keyAt = Playback.AutoKey ? Playback.LocalFrame( particle ) : null;
            var own = EffectBatch.Rest( particle.Position, 0, keyAt );
            var parent = ParentEmitterPosition( file, particle, keyAt );
            return parent + own;
        }
        return Points.Where( p => p.Node == node ).Select( p => ( Vector3? )p.World ).FirstOrDefault();
    }

    private Vector3 ParentEmitterPosition( AvfxFile file, AvfxParticle particle, int? keyAt ) {
        var emitter = file.Main.Emitters.FirstOrDefault( e => e.Particles.Any( p => p.ParticleSelect.Selected == particle ) );
        if( emitter == null ) return Vector3.Zero;
        var sum = Vector3.Zero;
        var visited = new HashSet<AvfxEmitter>( ReferenceEqualityComparer.Instance );
        while( emitter != null && visited.Add( emitter ) ) {
            sum += EffectBatch.Rest( emitter.Position, 0, keyAt );
            emitter = file.Main.Emitters.FirstOrDefault( parent => parent.Emitters.Any( sub => sub.EmitterSelect.Selected == emitter ) );
        }
        return sum;
    }

    private void Begin( Mode mode ) {
        var chosen = selection.Nodes.Where( n => n is AvfxParticle or AvfxEmitter or AvfxEffector ).ToList();
        if( chosen.Count == 0 ) { selection.Say( "先选择粒子、发射器或灯光¦Select particles, emitters or lights first" ); return; }
        var there = Points.Where( p => selection.Has( p.Node ) ).ToList();
        Frames = there.GroupBy( p => p.Node ).ToDictionary( g => g.Key, g => g.First().Frame );
        Pivot = there.Count > 0 ? there.Aggregate( Vector3.Zero, ( a, p ) => a + p.World ) / there.Count : new Vector3( 0, 1, 0 );
        (Current, Axis, Plane, Typed, Start, Applied, Applying) = (mode, -1, false, "", ImGui.GetMousePos(), false, "");
    }

    private static readonly Vector3[] Units = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];

    private void Transform( ImDrawListPtr draw ) {
        var io = ImGui.GetIO();
        foreach( var (key, axis) in new[] { (ImGuiKey.X, 0), (ImGuiKey.Y, 1), (ImGuiKey.Z, 2) } ) if( !io.KeyCtrl && ImGui.IsKeyPressed( key, false ) ) {
            var same = Axis == axis && Plane == io.KeyShift;
            (Axis, Plane) = same ? (-1, false) : (axis, io.KeyShift);
        }
        for( var i = 0; i < 10; i++ ) if( ImGui.IsKeyPressed( ImGuiKey.Key0 + i, false ) || ImGui.IsKeyPressed( ImGuiKey.Keypad0 + i, false ) ) Typed += i;
        if( ( ImGui.IsKeyPressed( ImGuiKey.Period, false ) || ImGui.IsKeyPressed( ImGuiKey.KeypadDecimal, false ) ) && !Typed.Contains( '.' ) ) Typed += '.';
        if( ImGui.IsKeyPressed( ImGuiKey.Minus, false ) || ImGui.IsKeyPressed( ImGuiKey.KeypadSubtract, false ) ) Typed = Typed.StartsWith( '-' ) ? Typed[1..] : "-" + Typed;
        if( ImGui.IsKeyPressed( ImGuiKey.Backspace ) && Typed.Length > 0 ) Typed = Typed[..^1];
        var typed = float.TryParse( Typed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number ) ? number : ( float? )null;

        var mouse = ImGui.GetMousePos();
        var centre = Screen( Pivot ) ?? Corner + Size / 2;
        string text;
        Func<bool> apply;
        switch( Current ) {
            case Mode.Move: {
                var by = Movement( mouse, centre, typed, io.KeyCtrl );
                text = $"{Gui.T( "移动¦Move" )}  {by.X:0.###}, {by.Y:0.###}, {by.Z:0.###} m";
                apply = () => selection.Movable.Move( n => Frames.TryGetValue( n, out var frame ) && Matrix4x4.Invert( frame, out var local ) ? Vector3.TransformNormal( by, local ) : by );
                break;
            }
            case Mode.Rotate: {
                var view = Camera.View;
                var toEye = new Vector3( view.M13, view.M23, view.M33 );
                var axis = Axis >= 0 ? Axis : Enumerable.Range( 0, 3 ).MaxBy( i => MathF.Abs( toEye[i] ) );
                Vector2 a = Start - centre, b = mouse - centre;
                var degrees = typed ?? -MathF.IEEERemainder( ( MathF.Atan2( b.Y, b.X ) - MathF.Atan2( a.Y, a.X ) ) * ( 180 / MathF.PI ), 360 ) * ( toEye[axis] >= 0 ? 1 : -1 );
                if( io.KeyCtrl && typed == null ) degrees = MathF.Round( degrees / 5 ) * 5;
                text = $"{Gui.T( "旋转¦Rotate" )}  {"XYZ"[axis]} {degrees:0.#}°";
                apply = () => selection.Movable.Rotate( Units[axis] * degrees );
                break;
            }
            default: {
                var factor = typed ?? Vector2.Distance( mouse, centre ) / Math.Max( 8, Vector2.Distance( Start, centre ) );
                if( io.KeyCtrl && typed == null ) factor = MathF.Round( factor * 10 ) / 10;
                var by = Vector3.One * factor;
                if( Axis >= 0 ) for( var i = 0; i < 3; i++ ) if( i == Axis == Plane ) by[i] = 1;
                text = $"{Gui.T( "缩放¦Scale" )}  ×{by.X:0.###}, {by.Y:0.###}, {by.Z:0.###}";
                apply = () => selection.Movable.Scale( by );
                break;
            }
        }
        if( Axis >= 0 && Current != Mode.None ) for( var i = 0; i < 3; i++ ) if( i == Axis != Plane && Screen( Pivot - Units[i] * 20 ) is { } from && Screen( Pivot + Units[i] * 20 ) is { } to ) draw.AddLine( from, to, AxisColors[i], 1.5f );
        Caption( draw, $"{text}{( Typed.Length > 0 ? $"  [{Typed}]" : "" )}    " + Gui.T( "X Y Z 锁定轴，输入数字，Ctrl 吸附；左键/回车确认，右键/Esc 取消¦X Y Z locks an axis, type a number, Ctrl snaps; left click or Enter confirms, right click or Esc cancels" ) );

        // The change is live: what the last frame did is taken back and done anew, so it stays one undo step.
        if( text != Applying ) {
            if( Applied ) selection.File!.Command.TryUndo();
            Applied = apply();
            Applying = text;
        }
        if( ImGui.IsMouseClicked( ImGuiMouseButton.Right ) || ImGui.IsKeyPressed( ImGuiKey.Escape, false ) ) {
            if( Applied ) selection.File!.Command.TryUndo();
            selection.Touch();
            Current = Mode.None;
        }
        else if( ImGui.IsMouseClicked( ImGuiMouseButton.Left ) || ImGui.IsKeyPressed( ImGuiKey.Enter, false ) || ImGui.IsKeyPressed( ImGuiKey.KeypadEnter, false ) ) Current = Mode.None;
    }

    private Vector3 Movement( Vector2 mouse, Vector2 centre, float? typed, bool snap ) {
        if( typed is { } exact ) return Plane && Axis >= 0 ? ( Vector3.One - Units[Axis] ) * exact : Units[Math.Max( 0, Axis )] * exact;
        var drag = mouse - Start;
        Vector3 by;
        if( Axis >= 0 && !Plane ) {
            // Along one axis: as far as it seems to follow the mouse.
            var along = ( Screen( Pivot + Units[Axis] * 0.1f ) ?? centre ) - centre;
            by = along.LengthSquared() < 0.01f ? default : Units[Axis] * ( Vector2.Dot( drag, along ) / along.LengthSquared() * 0.1f );
        }
        else {
            var view = Camera.View;
            var perPixel = Camera.PerPixel( Pivot, Size.Y );
            by = ( new Vector3( view.M11, view.M21, view.M31 ) * drag.X - new Vector3( view.M12, view.M22, view.M32 ) * drag.Y ) * perPixel;
            if( Plane ) by[Axis] = 0;
        }
        return snap ? new Vector3( MathF.Round( by.X * 10 ), MathF.Round( by.Y * 10 ), MathF.Round( by.Z * 10 ) ) / 10 : by;
    }
}
