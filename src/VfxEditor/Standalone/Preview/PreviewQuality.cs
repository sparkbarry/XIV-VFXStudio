using SharpDX.Direct3D11;
using System;
using Device = SharpDX.Direct3D11.Device;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Draws the preview smaller while the graphics card cannot keep up, and at full size again once it can. Only what the
    /// card itself needs counts: a slow simulation would not get faster with fewer pixels.
    /// </summary>
    public sealed class PreviewQuality {
        /// <summary>How much of the width and height is drawn, best first.</summary>
        public static readonly float[] Scales = [1, 0.75f, 0.5f];

        // First guesses: a 60 Hz frame has 16.7 ms and the interface needs some of them. To be set from measurements on a
        // weak graphics card (vfx preview-bench).
        public const double Budget = 12;             // ms for the 3D picture
        private const double Comfortable = 0.6;      // of the budget: what the next better size may be expected to take
        private const int SlowFrames = 12, FirstWait = 90, LongestWait = 1800, Settle = 4;

        /// <summary>Off: always at full size.</summary>
        public bool Automatic = true;
        private int Level, Slow, Good, Skip, Wait = FirstWait;
        private int SinceBetter = int.MaxValue;

        public float Scale => Automatic ? Scales[Level] : 1;
        public double Milliseconds { get; private set; }

        /// <summary>Takes in how long the card needed for one picture.</summary>
        public void Add( double ms ) {
            Milliseconds = Milliseconds <= 0 ? ms : Milliseconds * 0.9 + ms * 0.1;
            if( !Automatic ) { (Level, Slow, Good, Skip, Wait, SinceBetter) = (0, 0, 0, 0, FirstWait, int.MaxValue); return; }
            if( SinceBetter < int.MaxValue ) SinceBetter++;
            if( Skip > 0 ) { Skip--; return; } // pictures of the size before are still coming in
            Slow = ms > Budget ? Slow + 1 : 0;
            if( Slow >= SlowFrames && Level < Scales.Length - 1 ) {
                // Better was too much after all, as with an effect that plays in a loop: longer until the next try
                if( SinceBetter < 600 ) Wait = Math.Min( LongestWait, Wait * 2 );
                Change( 1 );
                return;
            }
            if( Level == 0 ) return;
            var more = Scales[Level - 1] / Scales[Level];
            Good = ms * more * more < Budget * Comfortable ? Good + 1 : 0;
            if( Good < Wait ) return;
            Change( -1 );
            SinceBetter = 0;
        }

        private void Change( int by ) {
            Level += by;
            (Slow, Good, Skip) = (0, 0, Settle);
        }
    }

    /// <summary>How long the graphics card works on something, known a few frames later without waiting for it.</summary>
    public sealed class GpuTimer : IDisposable {
        private sealed record Span( Query Whole, Query From, Query To ) { public bool Busy; }
        private readonly DeviceContext Ctx;
        private readonly Span[] Spans = new Span[5];
        private int Next, Oldest;
        private Span Open;

        public GpuTimer( Device device ) {
            Ctx = device.ImmediateContext;
            Query Make( QueryType type ) => new( device, new QueryDescription { Type = type } );
            for( var i = 0; i < Spans.Length; i++ ) Spans[i] = new( Make( QueryType.TimestampDisjoint ), Make( QueryType.Timestamp ), Make( QueryType.Timestamp ) );
        }

        public void Begin() {
            Open = Spans[Next].Busy ? null : Spans[Next]; // every one still under way: this frame goes unmeasured
            if( Open == null ) return;
            Ctx.Begin( Open.Whole );
            Ctx.End( Open.From );
        }

        public void End() {
            if( Open == null ) return;
            Ctx.End( Open.To );
            Ctx.End( Open.Whole );
            Open.Busy = true;
            Open = null;
            Next = ( Next + 1 ) % Spans.Length;
        }

        /// <summary>The next finished measurement in milliseconds, or null when there is none yet.</summary>
        public double? Read( bool wait = false ) {
            var span = Spans[Oldest];
            if( !span.Busy ) return null;
            var flags = wait ? AsynchronousFlags.None : AsynchronousFlags.DoNotFlush;
            QueryDataTimestampDisjoint whole;
            while( !Ctx.GetData( span.Whole, flags, out whole ) ) if( !wait ) return null;
            long from, to;
            while( !Ctx.GetData( span.From, flags, out from ) ) if( !wait ) return null;
            while( !Ctx.GetData( span.To, flags, out to ) ) if( !wait ) return null;
            span.Busy = false;
            Oldest = ( Oldest + 1 ) % Spans.Length;
            return whole.Disjoint || whole.Frequency <= 0 ? Read( wait ) : ( to - from ) * 1000.0 / whole.Frequency;
        }

        public void Dispose() {
            foreach( var span in Spans ) { span.Whole.Dispose(); span.From.Dispose(); span.To.Dispose(); }
        }
    }
}
