using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace VfxEditor.Standalone.Preview {
    public enum SplitLayout { One, Across, Down, OneAndTwo, Four }

    /// <summary>One picture of a split view: its camera, and whether that is locked or follows a bone.</summary>
    public sealed class SplitCell {
        public readonly OrbitCamera Camera = new();
        /// <summary>Keeps the chosen bone in the middle.</summary>
        public bool Follow;
        internal OrbitCamera.Shot? Held;
        internal OrbitCamera.Shot Last;

        /// <summary>Its view stays as it is, whatever is done to it.</summary>
        public bool Locked { get => Held != null; set => Held = value ? Held ?? Camera.Now : null; }
    }

    /// <summary>
    /// The preview seen from up to four sides at once: which pictures there are and where, and what their cameras do together.
    /// Knows nothing of drawing, so it can be checked without a graphics card.
    /// </summary>
    public sealed class SplitView {
        public readonly SplitCell[] Cells = [new(), new(), new(), new()];
        public SplitLayout Layout { get; private set; }
        /// <summary>The picture the mouse is in, or was in last: keys and handles belong to it.</summary>
        public int Active { get; private set; }
        /// <summary>The one picture shown over the whole place, or -1.</summary>
        public int Whole { get; private set; } = -1;
        public bool SyncZoom = true, SyncPan = true, SyncTurn;
        private readonly Vector2[] Cuts = [.. Default];
        private static readonly Vector2[] Default = [new( 0.5f ), new( 0.5f ), new( 0.5f ), new( 0.62f, 0.5f ), new( 0.5f )];
        private const float Edge = 0.15f; // no picture gets narrower than this part of the whole

        public SplitView() {
            foreach( var (cell, id) in Cells.Skip( 1 ).Zip( new[] { "front", "right", "top" } ) ) {
                var side = CameraSide.All.First( s => s.Id == id );
                (cell.Camera.Yaw, cell.Camera.Pitch, cell.Camera.Orthographic, cell.Camera.FlatByView) = (side.Yaw, side.Pitch, true, true);
            }
            foreach( var cell in Cells ) cell.Last = cell.Camera.Now;
        }

        public bool Split => Layout != SplitLayout.One;
        /// <summary>The camera the mouse and keys work on.</summary>
        public OrbitCamera Camera => Cells[Active].Camera;
        /// <summary>The first picture's: the only one without a split, and the one a camera animation moves.</summary>
        public OrbitCamera Main => Cells[0].Camera;
        /// <summary>A lock counts only where it can be seen.</summary>
        public bool Frozen( int cell ) => Split && Cells[cell].Locked;

        public static int CountOf( SplitLayout layout ) => layout switch { SplitLayout.One => 1, SplitLayout.OneAndTwo => 3, SplitLayout.Four => 4, _ => 2 };
        public IEnumerable<int> Shown => Whole >= 0 ? [Whole] : Enumerable.Range( 0, CountOf( Layout ) );

        public void Choose( int cell ) { if( Shown.Contains( cell ) ) Active = cell; }

        public void Arrange( SplitLayout layout ) {
            (Layout, Whole) = (layout, -1);
            if( Active >= CountOf( layout ) ) Active = 0;
        }

        /// <summary>Shows one picture over the whole place, or all of them again.</summary>
        public void ToggleWhole( int cell ) {
            if( !Split ) return;
            Whole = Whole < 0 ? cell : -1;
            Active = cell;
        }

        // ===== Where they are =====

        /// <summary>Where the dividing lines are, as parts of the width and height.</summary>
        public Vector2 Cut {
            get => Cuts[( int )Layout];
            set => Cuts[( int )Layout] = Vector2.Clamp( value, new( Edge ), new( 1 - Edge ) );
        }

        public void ResetCut() => Cut = Default[( int )Layout];

        public (Vector2 At, Vector2 Size) Place( int cell, Vector2 size, float gap ) => Whole >= 0 ? (Vector2.Zero, size) : Place( Layout, cell, size, gap, Cut );

        /// <summary>Where a layout has its pictures; without a cut, at its usual sizes.</summary>
        public static (Vector2 At, Vector2 Size) Place( SplitLayout layout, int cell, Vector2 size, float gap, Vector2? cut = null ) {
            var at = cut ?? Default[( int )layout];
            float x = MathF.Round( ( size.X - gap ) * at.X ), y = MathF.Round( ( size.Y - gap ) * at.Y );
            var (left, top, wide, tall) = layout switch { // which half it is in, or that it takes both
                SplitLayout.One => (true, true, true, true),
                SplitLayout.Across => (cell == 0, true, false, true),
                SplitLayout.Down => (true, cell == 0, true, false),
                SplitLayout.OneAndTwo => (cell == 0, cell <= 1, false, cell == 0),
                _ => (cell % 2 == 0, cell < 2, false, false),
            };
            return (new( left ? 0 : x + gap, top ? 0 : y + gap ), new( wide ? size.X : left ? x : size.X - x - gap, tall ? size.Y : top ? y : size.Y - y - gap ));
        }

        // ===== What they do together =====

        /// <summary>
        /// Moves the cameras on, and takes what was done to the one in use since the last time to the others: as far as they
        /// go together and are not locked.
        /// </summary>
        /// <param name="bone">Where the chosen bone is, for those that follow it.</param>
        /// <param name="driven">The first picture's camera is a camera animation's now: nothing is taken from it.</param>
        public void Update( float seconds, Vector3? bone = null, bool driven = false ) {
            var going = Cells.Select( c => c.Camera.Going ).ToArray();
            for( var i = 0; i < Cells.Length; i++ ) {
                Cells[i].Camera.Update( seconds );
                if( Frozen( i ) ) Cells[i].Camera.Now = Cells[i].Held!.Value;
            }
            // The one in use, unless only the first was moved: a file that opens does that
            var source = Cells[Active].Camera.Now == Cells[Active].Last && Cells[0].Camera.Now != Cells[0].Last ? 0 : Active;
            var (now, last) = (Cells[source].Camera.Now, Cells[source].Last);
            if( !Frozen( source ) && !( driven && source == 0 ) ) for( var i = 0; i < Cells.Length; i++ ) {
                if( i == source || Frozen( i ) || going[i] || Cells[i].Camera.Going || driven && i == 0 ) continue;
                // A saved view is for one picture: its distance is not a zoom
                if( SyncZoom && !going[source] && now.Distance != last.Distance ) Cells[i].Camera.Distance = Math.Clamp( Cells[i].Camera.Distance * now.Distance / last.Distance, 0.2f, 300f );
                if( SyncPan && !Cells[i].Follow && !( Split && Cells[source].Follow ) && now.Target != last.Target ) Cells[i].Camera.Target = now.Target;
            }
            if( Split && bone is { } at ) for( var i = 0; i < Cells.Length; i++ )
                if( Cells[i].Follow && !Frozen( i ) && !Cells[i].Camera.Going && !( driven && i == 0 ) ) Cells[i].Camera.Target = Vector3.Lerp( Cells[i].Camera.Target, at, 1 - MathF.Exp( -12 * seconds ) );
            foreach( var cell in Cells ) cell.Last = cell.Camera.Now;
        }

        /// <summary>Turned by the mouse: the one in use, and the others by as much when they turn together.</summary>
        public void Turn( float dx, float dy ) {
            for( var i = 0; i < Cells.Length; i++ ) if( !Frozen( i ) && ( i == Active || Split && SyncTurn ) ) Cells[i].Camera.Orbit( dx, dy );
        }

        /// <summary>Moved sideways by the mouse. One that followed a bone lets go of it.</summary>
        public void Pan( float dx, float dy ) {
            if( Frozen( Active ) ) return;
            Cells[Active].Follow = false;
            Camera.Pan( dx, dy );
        }

        public void Zoom( float wheel ) { if( !Frozen( Active ) ) Camera.Zoom( wheel ); }

        /// <summary>From now on they look at the same place.</summary>
        public void PanTogether( bool on ) {
            SyncPan = on;
            if( on ) for( var i = 0; i < Cells.Length; i++ ) if( i != Active && !Frozen( i ) && !Cells[i].Follow ) Cells[i].Camera.Target = Camera.Target;
        }

        /// <summary>Something new is looked at: the first picture goes to the view, the others to the same place from their own side.</summary>
        public void Show( OrbitCamera.Bookmark view ) {
            for( var i = 0; i < Cells.Length; i++ ) if( !Frozen( i ) ) {
                var (camera, flat) = (Cells[i].Camera, Cells[i].Camera.FlatByView);
                if( i == 0 ) { camera.GoTo( view ); continue; }
                camera.GoTo( camera.Goal with { Target = view.Target, Distance = view.Distance } );
                camera.FlatByView = flat;
            }
        }

        /// <summary>The cameras that may be moved.</summary>
        public IEnumerable<OrbitCamera> Free => Cells.Where( ( _, i ) => !Frozen( i ) ).Select( c => c.Camera );

        // ===== Kept for the next time =====

        public JsonObject Save() => new() {
            ["layout"] = Layout.ToString(), ["whole"] = Whole, ["zoom"] = SyncZoom, ["pan"] = SyncPan, ["turn"] = SyncTurn,
            ["cuts"] = new JsonArray( [.. Cuts.SelectMany( c => new JsonNode[] { c.X, c.Y } )] ),
            ["cells"] = new JsonArray( [.. Cells.Select( c => {
                var to = c.Held is { } held ? new( "", held.Target, held.Yaw, held.Pitch, held.Distance, held.Orthographic ) : c.Camera.Goal;
                return ( JsonNode )new JsonObject {
                    ["locked"] = c.Locked, ["follow"] = c.Follow, ["flat"] = to.Orthographic, ["byView"] = c.Camera.FlatByView,
                    ["view"] = new JsonArray( to.Target.X, to.Target.Y, to.Target.Z, to.Yaw, to.Pitch, to.Distance ),
                };
            } )] ),
        };

        /// <summary>Takes back what was saved. What is missing or makes no sense stays as it is.</summary>
        public void Load( JsonObject saved ) {
            T Value<T>( JsonNode node, T otherwise ) => node is JsonValue value && value.TryGetValue<T>( out var found ) ? found : otherwise;
            float[] Numbers( JsonNode node, int count ) => node is JsonArray array && array.Count == count && array.Select( v => Value( v, float.NaN ) ).ToArray() is var all && all.All( float.IsFinite ) ? all : null;

            if( Enum.TryParse<SplitLayout>( Value( saved["layout"], "" ), out var layout ) && Enum.IsDefined( layout ) ) Arrange( layout );
            SyncZoom = Value( saved["zoom"], SyncZoom );
            SyncPan = Value( saved["pan"], SyncPan );
            SyncTurn = Value( saved["turn"], SyncTurn );
            if( Numbers( saved["cuts"], Cuts.Length * 2 ) is { } cuts ) for( var i = 0; i < Cuts.Length; i++ ) Cuts[i] = Vector2.Clamp( new( cuts[i * 2], cuts[i * 2 + 1] ), new( Edge ), new( 1 - Edge ) );
            if( saved["cells"] is JsonArray cells ) for( var i = 0; i < Math.Min( Cells.Length, cells.Count ); i++ ) {
                if( cells[i] is not JsonObject from || Numbers( from["view"], 6 ) is not { } v ) continue;
                var camera = Cells[i].Camera;
                // Without a split the preview opens as ever; the others keep their side for when it is split again
                if( Split ) (camera.Target, camera.Distance) = (new( v[0], v[1], v[2] ), Math.Clamp( v[5], 0.2f, 300f ));
                if( Split || i > 0 ) (camera.Yaw, camera.Pitch, camera.Orthographic, camera.FlatByView) = (v[3], Math.Clamp( v[4], -1.5f, 1.5f ), Value( from["flat"], false ), Value( from["byView"], false ));
                (Cells[i].Follow, Cells[i].Locked) = (Value( from["follow"], false ), Split && Value( from["locked"], false ));
            }
            if( Value( saved["whole"], -1 ) is var whole and >= 0 && Split && whole < CountOf( Layout ) ) ToggleWhole( whole );
            foreach( var cell in Cells ) cell.Last = cell.Camera.Now;
        }
    }

    /// <summary>
    /// How often the pictures nobody works in are drawn. All of them every time while that fits in the time a frame has for
    /// them; when the computer cannot keep up they take turns, so the one in use stays smooth.
    /// </summary>
    public sealed class SplitPace {
        private const double Least = 0.2; // pictures in a frame, when even the one in use takes too long
        private double Cost, Credit;
        private int Turn;

        /// <summary>Off: every picture every time.</summary>
        public bool Automatic = true;
        /// <summary>Fewer than all were drawn the last time.</summary>
        public bool Slowed { get; private set; }

        /// <summary>Takes in how long one picture took.</summary>
        public void Add( double ms ) => Cost = Cost <= 0 ? ms : Cost * 0.9 + ms * 0.1;

        /// <summary>Which of the others to draw this time.</summary>
        /// <param name="must">Has nothing to show yet, or not at this size.</param>
        public List<int> Next( IReadOnlyList<int> others, Func<int, bool> must ) {
            if( others.Count == 0 ) { Slowed = false; return []; }
            var rate = !Automatic || Cost <= 0 ? others.Count : Math.Clamp( ( PreviewQuality.Budget - Cost ) / Cost, Least, others.Count );
            Slowed = rate < others.Count;
            if( !Slowed ) { Credit = 0; return [.. others]; }
            var chosen = others.Where( must ).ToList();
            Credit = Math.Min( Credit + rate, others.Count );
            for( var i = 0; i < others.Count && Credit >= 1; i++ ) {
                var cell = others[Turn++ % others.Count];
                if( chosen.Contains( cell ) ) continue;
                chosen.Add( cell );
                Credit--;
            }
            return chosen;
        }
    }
}
