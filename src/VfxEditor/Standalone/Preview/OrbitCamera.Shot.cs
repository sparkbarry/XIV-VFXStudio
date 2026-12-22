using System;
using System.Numerics;

namespace VfxEditor.Standalone.Preview {
    public sealed partial class OrbitCamera {
        /// <summary>All there is to a view.</summary>
        public readonly record struct Shot( Vector3 Target, float Yaw, float Pitch, float Distance, bool Orthographic, bool FlatByView, float Fov, Vector3 Up );

        /// <summary>The view now. Setting it is at once, and stops the camera where it was going.</summary>
        public Shot Now {
            get => new( Target, Yaw, Pitch, Distance, Orthographic, FlatByView, Fov, Up );
            set {
                Moving = null;
                (Target, Yaw, Pitch, Distance, Orthographic, FlatByView, Fov, Up) = value;
            }
        }

        /// <summary>On its way to a saved view.</summary>
        public bool Going => Moving != null;

        /// <summary>The view it is on its way to, or the one it has.</summary>
        public Bookmark Goal => Moving?.To ?? Mark( "" );
    }

    /// <summary>One of the straight views: from the front, a side, above or below.</summary>
    public sealed record CameraSide( string Id, string Name, float Yaw, float Pitch ) {
        public static readonly CameraSide[] All = [
            new( "front", "前¦Front", 0, 0 ), new( "back", "后¦Back", MathF.PI, 0 ), new( "left", "左¦Left", -MathF.PI / 2, 0 ),
            new( "right", "右¦Right", MathF.PI / 2, 0 ), new( "top", "顶¦Top", 0, 1.5f ), new( "bottom", "底¦Bottom", 0, -1.5f ),
        ];

        /// <summary>The side a view looks from, or null when it is turned or deep.</summary>
        public static CameraSide Of( OrbitCamera.Bookmark view ) => !view.Orthographic ? null
            : Array.Find( All, s => MathF.Abs( view.Pitch - s.Pitch ) < 0.002f && MathF.Abs( MathF.IEEERemainder( view.Yaw - s.Yaw, MathF.Tau ) ) < 0.002f );
    }
}
