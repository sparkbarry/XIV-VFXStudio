using System.Numerics;
using System.Text.Json.Nodes;
using VfxEditor.Standalone.Preview;

/// <summary>The split view: where its pictures are, what their cameras do together, and what is kept.</summary>
internal static class SplitChecks {
    private static bool Near( float a, float b ) => MathF.Abs( a - b ) < 1e-4f;
    private static bool Near( Vector3 a, Vector3 b ) => Vector3.Distance( a, b ) < 1e-4f;
    private static SplitView Four() { var view = new SplitView(); view.Arrange( SplitLayout.Four ); return view; }
    private static OrbitCamera.Shot[] Now( SplitView view ) => [.. view.Cells.Select( c => c.Camera.Now )];
    private static string SideOf( SplitView view, int cell ) => CameraSide.Of( view.Cells[cell].Camera.Goal )?.Id ?? "";

    public static void Run( Action<bool, string> report ) {
        // Places: every pixel belongs to one picture or a gap, for all layouts and any cut
        var covered = true;
        foreach( var layout in Enum.GetValues<SplitLayout>() ) foreach( var cut in new[] { 0f, 0.31f, 0.5f, 1f } ) {
            var view = new SplitView();
            view.Arrange( layout );
            view.Cut = new( cut, 1 - cut );
            var size = new Vector2( 801, 603 );
            var places = view.Shown.Select( i => view.Place( i, size, 4 ) ).ToList();
            covered &= places.All( p => p.At.X >= 0 && p.At.Y >= 0 && p.Size.X > 90 && p.Size.Y > 70 && p.At.X + p.Size.X <= size.X && p.At.Y + p.Size.Y <= size.Y );
            for( var a = 0; a < places.Count; a++ ) for( var b = a + 1; b < places.Count; b++ ) {
                var (p, q) = (places[a], places[b]);
                covered &= p.At.X + p.Size.X + 4 <= q.At.X || q.At.X + q.Size.X + 4 <= p.At.X || p.At.Y + p.Size.Y + 4 <= q.At.Y || q.At.Y + q.Size.Y + 4 <= p.At.Y;
            }
            var gaps = layout switch { SplitLayout.One => 0f, SplitLayout.Across => 4 * size.Y, SplitLayout.Down => 4 * size.X, SplitLayout.OneAndTwo => 4 * size.Y + 4 * places[^1].Size.X, _ => 4 * size.Y + 4 * size.X - 16 };
            covered &= Near( places.Sum( p => p.Size.X * p.Size.Y ) + gaps, size.X * size.Y );
        }
        report( covered, "pictures fill the preview without overlapping, wherever the lines are dragged" );
        {
            var view = Four();
            report( !view.Cells[0].Camera.Orthographic && (SideOf( view, 1 ), SideOf( view, 2 ), SideOf( view, 3 )) == ("front", "right", "top"), "four pictures start as perspective, front, right and top" );
        }
        {
            var view = Four();
            view.Choose( 1 );
            view.Zoom( 3 );
            view.Update( 0.1f );
            var together = view.Cells.All( c => Near( c.Camera.Distance, view.Camera.Distance ) ) && view.Camera.Distance < 9;
            view.SyncZoom = false;
            var before = view.Main.Distance;
            view.Zoom( 3 );
            view.Update( 0.1f );
            report( together && Near( view.Main.Distance, before ) && view.Camera.Distance < before, "zooming goes to the others when it is synced, and only then" );
        }
        {
            var view = Four();
            view.Choose( 2 );
            view.Pan( 80, 40 );
            view.Update( 0.1f );
            var together = view.Cells.All( c => Near( c.Camera.Target, view.Camera.Target ) ) && !Near( view.Camera.Target, new OrbitCamera().Target );
            view.PanTogether( false );
            view.Pan( 80, 40 );
            view.Update( 0.1f );
            var apart = !Near( view.Main.Target, view.Camera.Target );
            view.PanTogether( true );
            report( together && apart && view.Cells.All( c => Near( c.Camera.Target, view.Camera.Target ) ), "panning keeps all looking at one place; switched on again, they come back to it" );
        }
        {
            var view = Four();
            var before = Now( view );
            view.Turn( 50, 20 );
            view.Update( 0.1f );
            var alone = view.Main.Yaw != before[0].Yaw && Now( view )[1..].SequenceEqual( before[1..] );
            view.SyncTurn = true;
            before = Now( view );
            view.Turn( 50, 0 );
            view.Update( 0.1f );
            report( alone && Now( view ).Zip( before ).All( p => Near( p.First.Yaw - p.Second.Yaw, -0.4f ) ) && SideOf( view, 1 ) == "", "turning is each picture's own until synced; then all turn by as much" );
        }
        {
            var view = Four();
            view.SyncTurn = true;
            view.Cells[1].Locked = true;
            var held = view.Cells[1].Camera.Now;
            view.Turn( 30, 30 ); view.Pan( 30, 30 ); view.Zoom( 2 );
            view.Update( 0.1f );
            view.Choose( 1 );
            view.Turn( 30, 30 ); view.Pan( 30, 30 ); view.Zoom( 2 );
            view.Camera.Reset(); view.Camera.GoTo( new( "", new( 5, 5, 5 ), 1, 1, 3, false ) );
            for( var i = 0; i < 10; i++ ) view.Update( 0.1f );
            view.Show( new( "", new( 1, 1, 1 ), 0.5f, 0.1f, 2, false ) );
            for( var i = 0; i < 10; i++ ) view.Update( 0.1f );
            var still = view.Cells[1].Camera.Now == held && Near( view.Cells[2].Camera.Target, new( 1, 1, 1 ) ) && SideOf( view, 2 ) == "";
            view.Cells[1].Locked = false;
            view.Zoom( 1 );
            view.Update( 0.1f );
            report( still && view.Cells[1].Camera.Now != held, "a locked picture stays as it is whatever is done to it or the others, until it is unlocked" );
        }
        {
            var view = Four();
            view.Choose( 1 );
            view.Camera.GoTo( view.Camera.Mark( "" ) with { Yaw = MathF.PI, Distance = 3 } );
            var others = Now( view )[2..];
            for( var i = 0; i < 10; i++ ) view.Update( 0.05f );
            report( SideOf( view, 1 ) == "back" && Now( view )[2..].SequenceEqual( others ), "choosing a view for one picture leaves the others alone" );
        }
        {
            var view = Four();
            view.Cells[2].Follow = true;
            var bone = new Vector3( 0.3f, 1.2f, -0.4f );
            for( var i = 0; i < 60; i++ ) view.Update( 0.05f, bone );
            var there = Near( view.Cells[2].Camera.Target, bone ) && !Near( view.Main.Target, bone );
            view.Choose( 2 );
            for( var i = 0; i < 60; i++ ) view.Update( 0.05f, bone + Vector3.UnitX );
            var alone = !Near( view.Main.Target, bone + Vector3.UnitX );
            view.Pan( 10, 0 );
            report( there && alone && !view.Cells[2].Follow, "a picture follows the bone without the others, and lets go when it is moved by hand" );
        }
        {
            var view = Four();
            view.Choose( 1 );
            var before = Now( view );
            view.Main.Show( new( new( 0, 1, 5 ), -Vector3.UnitZ, Vector3.UnitY, 4, 30, false ) );
            view.Update( 0.1f, driven: true );
            report( Now( view )[1..].SequenceEqual( before[1..] ) && Near( view.Main.Distance, 4 ), "a camera animation moves the first picture only" );
        }
        {
            var view = Four();
            view.Cut = new( 0.3f, 0.6f );
            (view.SyncTurn, view.SyncPan) = (true, false);
            view.Choose( 3 );
            view.Turn( 40, -60 );
            view.Zoom( 4 );
            view.Update( 0.1f );
            view.Cells[1].Locked = true;
            view.Cells[2].Follow = true;
            view.ToggleWhole( 3 );
            var kept = new SplitView();
            kept.Load( ( JsonObject )JsonNode.Parse( view.Save().ToJsonString() )! );
            report( Now( kept ).SequenceEqual( Now( view ) ) && kept.Layout == view.Layout && kept.Whole == 3 && kept.Active == 3 && kept.Cut == view.Cut && kept.SyncTurn && !kept.SyncPan && kept.SyncZoom && kept.Frozen( 1 ) && !kept.Frozen( 0 ) && kept.Cells[2].Follow,
                "layout, views, locks and switches come back after a restart" );
            var odd = new SplitView();
            odd.Load( ( JsonObject )JsonNode.Parse( """{"layout":"Nine","whole":7,"zoom":"yes","cuts":[1,2],"cells":[3,{"view":[1,2]},null,{"view":["a",0,0,0,0,0]}]}""" )! );
            report( odd.Save().ToJsonString() == new SplitView().Save().ToJsonString(), "settings that make no sense are passed over" );
        }
        {
            // A made-up computer that needs this long for each picture
            static (double Others, int Longest, bool Slowed) Play( double ms, bool automatic = true ) {
                var pace = new SplitPace { Automatic = automatic };
                var last = new int[4];
                int drawn = 0, longest = 0;
                for( var frame = 1; frame <= 600; frame++ ) {
                    foreach( var i in pace.Next( [0, 2, 3], _ => frame == 1 ) ) { longest = Math.Max( longest, frame - last[i] ); last[i] = frame; drawn++; }
                    pace.Add( ms );
                }
                return (drawn / 600.0, longest, pace.Slowed);
            }
            var (fast, slow, slower) = (Play( 2 ), Play( 6 ), Play( 50 ));
            report( fast is { Others: 3, Slowed: false } && slow is { Others: > 0.95 and < 1.05, Longest: <= 4, Slowed: true }, "all pictures are drawn every time while there is time; then the others take turns" );
            report( slower.Others is > 0.15 and < 0.25 && slower.Longest <= 16, $"far too slow: each of the others is still drawn every {slower.Longest} frames" );
            report( Play( 50, automatic: false ).Others == 3, "with automatic quality off, every picture every time" );
        }
    }
}
