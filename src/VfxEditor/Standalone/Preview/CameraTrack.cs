using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// A camera animation that plays along with the motion in the preview: keys of where it looks, from how far, how it is
    /// turned and how wide it sees, in the character's space (metres, Y up, the character facing +Z). It belongs with the
    /// pose keys: undone, saved and read back with them.
    /// </summary>
    public sealed class CameraTrack {
        public sealed class Key {
            public int Frame { get; set; }
            /// <summary>The point it turns about, and how far behind that it stands (past it when below 0).</summary>
            public Vector3 Target { get; set; }
            public float Distance { get; set; }
            /// <summary>Turns in radians: up and down (over 0 looks up, from below), round the character, and rolled over.</summary>
            public Vector3 Turn { get; set; }
            /// <summary>How much it sees from top to bottom, in degrees.</summary>
            public float Fov { get; set; } = 30;
            public bool Flat { get; set; }
            /// <summary>How it comes here from the key before: x1 x2 y1 y2 (0 to 127) for the target's X, Y and Z, the turn, the distance and the view; null goes evenly.</summary>
            public byte[] Curves { get; set; }
        }

        /// <summary>The camera at one moment.</summary>
        public readonly record struct Shot( Vector3 Eye, Vector3 Forward, Vector3 Up, float Distance, float Fov, bool Flat ) {
            /// <summary>The same with the character standing elsewhere.</summary>
            public Shot Placed( Matrix4x4 world ) => this with {
                Eye = Vector3.Transform( Eye, world ), Forward = Vector3.Normalize( Vector3.TransformNormal( Forward, world ) ), Up = Vector3.Normalize( Vector3.TransformNormal( Up, world ) ),
            };
        }

        public string Name { get; set; } = "";
        /// <summary>The frame of the motion its own frame 0 is at.</summary>
        public int Start { get; set; }
        /// <summary>In frame order.</summary>
        public List<Key> Keys { get; set; } = [];

        /// <summary>The camera animation of the motion being worked on; none: null.</summary>
        public static CameraTrack Current { get; set; }
        /// <summary>The preview looks through it. Turning the view by hand lets go.</summary>
        public static bool Follow { get; set; } = true;

        /// <summary>The frame of the motion the last key is at.</summary>
        public int End => Start + ( Keys.Count > 0 ? Keys[^1].Frame : 0 );

        private static float Along( Key to, int channel, float t ) {
            if( to.Curves is not { Length: >= 24 } c ) return t;
            var i = channel * 4;
            return c[i] == c[i + 2] && c[i + 1] == c[i + 3] ? t : PoseLayer.Bezier( [c[i] / 127f, c[i + 2] / 127f, c[i + 1] / 127f, c[i + 3] / 127f], t );
        }

        /// <summary>Where the camera is at a frame of the motion; null without keys.</summary>
        public Shot? At( float frame ) {
            if( Keys.Count == 0 ) return null;
            frame -= Start;
            int low = 0, high = Keys.Count; // the first key after the frame
            while( low < high ) { var mid = ( low + high ) / 2; if( Keys[mid].Frame > frame ) high = mid; else low = mid + 1; }
            var a = Keys[Math.Max( 0, low - 1 )];
            var b = low == 0 || low == Keys.Count ? a : Keys[low];
            // Keys on frames side by side are a cut from one view to another, not a very fast move
            if( b.Frame - a.Frame <= 1 ) return From( a.Target, a.Distance, a.Turn, a.Fov, a.Flat );
            var t = ( frame - a.Frame ) / ( b.Frame - a.Frame );
            return From(
                new( float.Lerp( a.Target.X, b.Target.X, Along( b, 0, t ) ), float.Lerp( a.Target.Y, b.Target.Y, Along( b, 1, t ) ), float.Lerp( a.Target.Z, b.Target.Z, Along( b, 2, t ) ) ),
                float.Lerp( a.Distance, b.Distance, Along( b, 4, t ) ), Vector3.Lerp( a.Turn, b.Turn, Along( b, 3, t ) ), float.Lerp( a.Fov, b.Fov, Along( b, 5, t ) ), a.Flat );
        }

        private static Shot From( Vector3 target, float distance, Vector3 turn, float fov, bool flat ) {
            var way = Quaternion.CreateFromAxisAngle( Vector3.UnitY, turn.Y ) * Quaternion.CreateFromAxisAngle( Vector3.UnitX, turn.X ) * Quaternion.CreateFromAxisAngle( Vector3.UnitZ, turn.Z );
            var forward = Vector3.Transform( -Vector3.UnitZ, way );
            return new( target - forward * distance, forward, Vector3.Transform( Vector3.UnitY, way ), distance, Math.Clamp( fov, 1, 170 ), flat );
        }
    }
}
