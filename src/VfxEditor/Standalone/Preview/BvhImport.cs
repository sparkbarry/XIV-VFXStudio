using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Reads a BVH motion (what mocap tools such as RGBMoCap, Rokoko or Mixamo give) and puts it on the game skeleton as
    /// keys of the pose layer: each body bone turns as the matching joint does, the hips also move. The rest poses may
    /// differ (a T pose against the game's A pose): a limb's turn is measured from its own rest, then laid over the game's.
    /// Bodies of other proportions are fitted by <see cref="MotionFit"/>, so the feet stay on the ground.
    /// </summary>
    public static class BvhImport {
        public sealed class Joint {
            public string Name = "";
            public int Parent = -1;
            public Vector3 Offset;
            public List<string> Channels = [];
            public int First; // where its channels start in a frame's numbers
        }

        public sealed class Motion {
            public List<Joint> Joints = [];
            public List<float[]> Frames = [];
            public float FrameTime = 1 / 30f;
            /// <summary>The hips move from where they stand at rest (MMD), not from the first frame (mocap, which starts wherever the actor stood).</summary>
            public bool MovesFromRest;
        }

        public static Motion Read( string path ) => Parse( File.ReadAllText( path ) );

        public static Motion Parse( string text ) {
            var motion = new Motion();
            var words = text.Split( (char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries );
            var at = 0;
            var stack = new Stack<int>();
            var channels = 0;
            float Number() => float.Parse( words[at++], CultureInfo.InvariantCulture );
            while( at < words.Length ) {
                var word = words[at++];
                switch( word.ToUpperInvariant() ) {
                    case "ROOT":
                    case "JOINT":
                        motion.Joints.Add( new Joint { Name = words[at++], Parent = stack.Count > 0 ? stack.Peek() : -1 } );
                        break;
                    case "END": // End Site: a tip, no channels
                        at++;
                        motion.Joints.Add( new Joint { Name = "", Parent = stack.Count > 0 ? stack.Peek() : -1 } );
                        break;
                    case "{":
                        stack.Push( motion.Joints.Count - 1 );
                        break;
                    case "}":
                        stack.Pop();
                        break;
                    case "OFFSET":
                        motion.Joints[stack.Peek()].Offset = new( Number(), Number(), Number() );
                        break;
                    case "CHANNELS": {
                        var joint = motion.Joints[stack.Peek()];
                        var count = int.Parse( words[at++], CultureInfo.InvariantCulture );
                        joint.First = channels;
                        for( var i = 0; i < count; i++ ) joint.Channels.Add( words[at++] );
                        channels += count;
                        break;
                    }
                    case "MOTION": {
                        at++; // Frames:
                        var frames = int.Parse( words[at++], CultureInfo.InvariantCulture );
                        at += 2; // Frame Time:
                        motion.FrameTime = Number();
                        for( var f = 0; f < frames && at + channels <= words.Length; f++ ) {
                            var values = new float[channels];
                            for( var c = 0; c < channels; c++ ) values[c] = Number();
                            motion.Frames.Add( values );
                        }
                        at = words.Length;
                        break;
                    }
                }
            }
            if( motion.Joints.Count == 0 || motion.Frames.Count == 0 ) throw new InvalidDataException( "不是 BVH 动作文件，或者里面没有帧 / not a BVH motion, or it has no frames" );
            return motion;
        }

        /// <summary>A joint's turn and place (against its parent) at a frame; rest when no frame is given.</summary>
        private static (Quaternion Turn, Vector3 Place) Local( Joint joint, float[]? frame ) {
            var turn = Quaternion.Identity;
            var place = joint.Offset;
            if( frame == null ) return (turn, place);
            var moved = Vector3.Zero;
            var hasPlace = false;
            var q = new Quaternion( 0, 0, 0, 1 );
            var hasQuaternion = false;
            for( var c = 0; c < joint.Channels.Count; c++ ) {
                var value = frame[joint.First + c];
                switch( joint.Channels[c].ToLowerInvariant() ) {
                    // Channels apply in the order written: the first is the outermost turn
                    case "xrotation": turn *= Quaternion.CreateFromAxisAngle( Vector3.UnitX, value * MathF.PI / 180 ); break;
                    case "yrotation": turn *= Quaternion.CreateFromAxisAngle( Vector3.UnitY, value * MathF.PI / 180 ); break;
                    case "zrotation": turn *= Quaternion.CreateFromAxisAngle( Vector3.UnitZ, value * MathF.PI / 180 ); break;
                    case "xposition": moved.X = value; hasPlace = true; break;
                    case "yposition": moved.Y = value; hasPlace = true; break;
                    case "zposition": moved.Z = value; hasPlace = true; break;
                    // Not BVH: a whole turn as a quaternion (VMD and other sources read into a motion)
                    case "qx": q.X = value; hasQuaternion = true; break;
                    case "qy": q.Y = value; hasQuaternion = true; break;
                    case "qz": q.Z = value; hasQuaternion = true; break;
                    case "qw": q.W = value; hasQuaternion = true; break;
                }
            }
            if( hasQuaternion && q.LengthSquared() > 1e-12f ) turn = q;
            return (Quaternion.Normalize( turn ), hasPlace ? moved : place);
        }

        /// <summary>Every joint's turn and place in the file's space.</summary>
        public static (Quaternion[] Turns, Vector3[] Places) World( Motion motion, float[]? frame ) {
            var turns = new Quaternion[motion.Joints.Count];
            var places = new Vector3[motion.Joints.Count];
            for( var i = 0; i < motion.Joints.Count; i++ ) {
                var joint = motion.Joints[i];
                var (turn, place) = Local( joint, frame );
                if( joint.Parent < 0 ) (turns[i], places[i]) = (turn, place);
                else {
                    turns[i] = Quaternion.Normalize( turns[joint.Parent] * turn );
                    places[i] = places[joint.Parent] + Vector3.Transform( place, turns[joint.Parent] );
                }
            }
            return (turns, places);
        }

        /// <summary>The same between two frames: files of another rate than the game's 30 a second go on evenly.</summary>
        private static (Quaternion[] Turns, Vector3[] Places) Between( Motion motion, float at ) {
            at = Math.Clamp( at, 0, motion.Frames.Count - 1 );
            var (from, part) = (( int )at, at - ( int )at);
            // As good as on a frame (BVH rounds its frame time)
            if( part < 0.01f || part > 0.99f ) return World( motion, motion.Frames[( int )MathF.Round( at )] );
            var (a, b) = (World( motion, motion.Frames[from] ), World( motion, motion.Frames[from + 1] ));
            return ([.. a.Turns.Zip( b.Turns, ( x, y ) => Quaternion.Slerp( x, y, part ) )], [.. a.Places.Zip( b.Places, ( x, y ) => Vector3.Lerp( x, y, part ) )]);
        }

        // ===== Names =====

        /// <summary>The game's body bones and the joint names mocap tools give them (lower case, without separators).</summary>
        private static readonly (string Bone, string[] Names)[] Map = [
            // MMD's names (VMD) last
            ("j_kosi", ["hips", "pelvis", "hip", "root", "下半身"]),
            ("j_sebo_a", ["spine", "spine1", "spine01", "abdomen", "waist", "lowerback", "上半身"]),
            ("j_sebo_b", ["spine2", "spine02", "chest", "spine1x", "上半身2"]),
            ("j_sebo_c", ["spine3", "spine03", "upperchest", "chest2", "上半身3"]),
            ("j_kubi", ["neck", "neck1", "首"]),
            ("j_kao", ["head", "頭"]),
            ("j_sako_l", ["leftshoulder", "lcollar", "leftcollar", "lclavicle", "leftclavicle", "shoulderl", "claviclel", "左肩"]),
            ("j_ude_a_l", ["leftarm", "lshoulder", "leftupperarm", "lupperarm", "upperarml", "arml", "左腕"]),
            ("j_ude_b_l", ["leftforearm", "lelbow", "leftlowerarm", "lforearm", "forearml", "lowerarml", "左ひじ"]),
            ("j_te_l", ["lefthand", "lwrist", "lhand", "handl", "wristl", "左手首"]),
            ("j_asi_a_l", ["leftupleg", "lhip", "leftupperleg", "lthigh", "leftthigh", "thighl", "upperlegl", "左足"]),
            ("j_asi_c_l", ["leftleg", "lknee", "leftlowerleg", "lshin", "leftshin", "shinl", "calfl", "lowerlegl", "左ひざ"]),
            ("j_asi_d_l", ["leftfoot", "lankle", "lfoot", "footl", "anklel", "左足首"]),
            ("j_asi_e_l", ["lefttoebase", "lefttoe", "lfoot2", "ltoe", "ltoes", "toel", "toesl", "lefttoes", "左つま先"]),
            // Fingers: the game has two bones each; the second takes the fingertip's turn, so a fist closes all the way
            ("j_oya_a_l", ["lefthandthumb2", "leftthumbintermediate", "lthumb2", "左親指１"]),
            ("j_oya_b_l", ["lefthandthumb3", "leftthumbdistal", "lthumb3", "左親指２"]),
            ("j_hito_a_l", ["lefthandindex1", "leftindexproximal", "lindex1", "左人指１"]),
            ("j_hito_b_l", ["lefthandindex3", "leftindexdistal", "lindex3", "lefthandindex2", "左人指３", "左人指２"]),
            ("j_naka_a_l", ["lefthandmiddle1", "leftmiddleproximal", "lmid1", "左中指１"]),
            ("j_naka_b_l", ["lefthandmiddle3", "leftmiddledistal", "lmid3", "lefthandmiddle2", "左中指３", "左中指２"]),
            ("j_kusu_a_l", ["lefthandring1", "leftringproximal", "lring1", "左薬指１"]),
            ("j_kusu_b_l", ["lefthandring3", "leftringdistal", "lring3", "lefthandring2", "左薬指３", "左薬指２"]),
            ("j_ko_a_l", ["lefthandpinky1", "leftlittleproximal", "lpinky1", "左小指１"]),
            ("j_ko_b_l", ["lefthandpinky3", "leftlittledistal", "lpinky3", "lefthandpinky2", "左小指３", "左小指２"]),
        ];

        private static string Plain( string name ) {
            var colon = name.LastIndexOf( ':' );
            if( colon >= 0 ) name = name[( colon + 1 )..];
            return new string( name.Where( char.IsLetterOrDigit ).ToArray() ).ToLowerInvariant();
        }

        /// <summary>Which joint drives each game bone (by name); the right side from the left's names.</summary>
        public static Dictionary<string, int> Match( Motion motion ) {
            var result = new Dictionary<string, int>();
            var names = motion.Joints.Select( j => Plain( j.Name ) ).ToList();
            foreach( var (bone, choices) in Map ) {
                foreach( var (side, wanted) in bone.EndsWith( "_l" )
                    ? new[] { (bone, choices), (bone[..^1] + "r", choices.Select( c => c.StartsWith( '左' ) ? "右" + c[1..] : c.StartsWith( "left" ) ? "right" + c[4..] : c.StartsWith( "l" ) ? "r" + c[1..] : c.EndsWith( "l" ) ? c[..^1] + "r" : c ).ToArray()) }
                    : new[] { (bone, choices) } ) {
                    var found = wanted.Select( w => names.IndexOf( w ) ).FirstOrDefault( i => i >= 0, -1 );
                    if( found >= 0 && !result.ContainsValue( found ) ) result[side] = found;
                }
            }
            // Three spine joints counted from nothing (Mixamo: Spine, Spine1, Spine2) are the game's three
            if( !result.ContainsKey( "j_sebo_c" ) && names.IndexOf( "spine" ) is >= 0 and var low && names.IndexOf( "spine1" ) is >= 0 and var middle && names.IndexOf( "spine2" ) is >= 0 and var high )
                (result["j_sebo_a"], result["j_sebo_b"], result["j_sebo_c"]) = (low, middle, high);
            // The hips are the first joint when no name says so
            if( !result.ContainsKey( "j_kosi" ) && motion.Joints.Count > 0 ) result["j_kosi"] = 0;
            return result;
        }

        /// <summary>The game's body bones the names above are for.</summary>
        public static IEnumerable<string> GameBones => Map.SelectMany( m => m.Bone.EndsWith( "_l" ) ? new[] { m.Bone, m.Bone[..^1] + "r" } : [m.Bone] );

        /// <summary>The game's bone a single bone's name stands for, out of those there are: the same name written otherwise (j_ude_a.L), or what other tools call it. Null when nothing says.</summary>
        public static string GameBone( string name, IReadOnlyCollection<string> bones ) {
            var plain = Plain( name );
            if( bones.FirstOrDefault( b => Plain( b ) == plain ) is { } same ) return same;
            // Without a motion around it the hips are only taken by name
            return Match( new() { Joints = [new() { Name = "" }, new() { Name = name }] } ).Where( m => m.Value == 1 && bones.Contains( m.Key ) ).Select( m => m.Key ).FirstOrDefault();
        }

        // ===== Onto the game skeleton =====

        private static Quaternion Rot( Matrix4x4 m ) {
            Matrix4x4.Decompose( m, out _, out var r, out _ );
            return Quaternion.Normalize( r );
        }

        /// <summary>The turn taking the file's space to the game's: its up onto the game's up, its left onto the game's left.</summary>
        private static Quaternion Space( Motion motion, Dictionary<string, int> match, Vector3[] rest, HavokSkeleton skeleton, Matrix4x4[] game ) {
            Vector3 GameAt( string bone ) => skeleton.IndexOf( bone ) is >= 0 and var i ? game[i].Translation : Vector3.Zero;
            Vector3? FileAt( string bone ) => match.TryGetValue( bone, out var i ) ? rest[i] : null;
            // Files and the game stand along their axes: the nearest axis, so a body leaning a little tilts nothing
            static Vector3 Axis( Vector3 v ) {
                var a = Vector3.Abs( v );
                return a.X >= a.Y && a.X >= a.Z ? new( MathF.Sign( v.X ), 0, 0 ) : a.Y >= a.Z ? new( 0, MathF.Sign( v.Y ), 0 ) : new( 0, 0, MathF.Sign( v.Z ) );
            }
            var fileUp = Axis( ( FileAt( "j_kao" ) ?? FileAt( "j_kubi" ) ?? FileAt( "j_sebo_c" ) ) is { } top ? top - rest[match["j_kosi"]] : Vector3.UnitY );
            var gameUp = Axis( GameAt( "j_kao" ) - GameAt( "j_kosi" ) );
            var first = PoseIk.FromTo( fileUp, gameUp );
            if( FileAt( "j_asi_a_l" ) is { } fl && FileAt( "j_asi_a_r" ) is { } fr ) {
                var up = Vector3.Normalize( gameUp );
                Vector3 Flat( Vector3 v ) => v - up * Vector3.Dot( v, up );
                var fileLeft = Axis( Flat( Vector3.Transform( fl - fr, first ) ) );
                var gameLeft = Axis( Flat( GameAt( "j_asi_a_l" ) - GameAt( "j_asi_a_r" ) ) );
                if( fileLeft.LengthSquared() > 1e-8f && gameLeft.LengthSquared() > 1e-8f ) return Quaternion.Normalize( PoseIk.FromTo( fileLeft, gameLeft ) * first );
            }
            return first;
        }

        /// <summary>A motion on the game's skeleton.</summary>
        /// <param name="Poses">One pose a frame, 30 a second: every bone in its parent's space, the ones not driven at their reference pose.</param>
        /// <param name="Bones">The game bones the motion drives; the last may be the one that only carries the body (<paramref name="Carrier"/>).</param>
        /// <param name="Carrier">The bone that only moves, taking the hips and the spine along; null when the hips do it themselves.</param>
        public sealed record Fitted( BoneTransform[][] Poses, List<string> Bones, string Carrier );

        /// <summary>
        /// Keys the motion on the pose layer from a frame on, at 30 frames a second. Returns the frames keyed and the game
        /// bones it found joints for.
        /// </summary>
        public static (int Frames, List<string> Bones) Apply( Motion motion, HavokSkeleton skeleton, int start = 0, bool moveHips = true ) {
            var fitted = Retarget( motion, skeleton, moveHips );
            var rest = skeleton.ReferencePose;
            foreach( var bone in fitted.Bones ) {
                var i = skeleton.IndexOf( bone );
                var carries = bone == fitted.Carrier;
                var channels = carries ? PoseLayer.MoveKey : PoseLayer.TurnKey | ( moveHips && bone == "j_kosi" && fitted.Carrier == null ? PoseLayer.MoveKey : 0 );
                for( var f = 0; f < fitted.Poses.Length; f++ ) {
                    var pose = fitted.Poses[f][i];
                    var change = carries ? new PoseLayer.Change( Vector3.Zero, pose.Translation - rest[i].Translation, Vector3.Zero ) : PoseTools.ChangeFor( rest[i], pose.Rotation, pose.Translation, Vector3.Zero );
                    PoseLayer.Set( bone, start + f, change, true, channels );
                }
            }
            // Straight lines between every frame's keys
            PoseLayer.SetEase( fitted.Bones.SelectMany( b => Enumerable.Range( start, fitted.Poses.Length ).Select( f => (b, f) ) ), PoseLayer.Linear );
            return (fitted.Poses.Length, fitted.Bones);
        }

        /// <summary>Works out the motion on a skeleton of the game. Touches nothing else, so it can run beside the interface.</summary>
        public static Fitted Retarget( Motion motion, HavokSkeleton skeleton, bool moveHips = true ) {
            var match = Match( motion ).Where( m => skeleton.IndexOf( m.Key ) >= 0 ).ToDictionary( m => m.Key, m => m.Value );
            var restLocal = skeleton.ReferencePose;
            var game = skeleton.WorldMatrices( restLocal );
            var (restTurns, restPlaces) = World( motion, null );
            var space = Space( motion, match, restPlaces, skeleton, game );
            var back = Quaternion.Inverse( space );
            Vector3 ToGame( Vector3 v ) => Vector3.Transform( v, space );

            var fix = MotionFit.RestFixes( match, skeleton, [.. restPlaces.Select( ToGame )] );
            var fit = MotionFit.For( motion, match, skeleton, f => [.. ( f is { } n ? World( motion, motion.Frames[n] ).Places : restPlaces ).Select( ToGame )] );
            // Without legs to go by: how big the file's people are against the game's, by hip height
            var hipsJoint = match["j_kosi"];
            var fileHips = MathF.Abs( ToGame( restPlaces[hipsJoint] ).Y );
            var gameHips = game[skeleton.IndexOf( "j_kosi" )].Translation.Y;
            var scale = fileHips > 1e-4f ? gameHips / fileHips : 1;

            var order = match.Keys.OrderBy( skeleton.IndexOf ).ToList();
            var frames = Math.Max( 1, ( int )MathF.Round( ( motion.Frames.Count - 1 ) * motion.FrameTime * 30 ) + 1 );
            var firstFrame = motion.MovesFromRest ? (Turns: restTurns, Places: restPlaces) : World( motion, motion.Frames[0] );
            // What carries the hips' travel: n_hara when the spine hangs off it beside the hips (the game's bodies), so all of it moves
            var hipsAt = skeleton.IndexOf( "j_kosi" );
            var carrier = skeleton.IndexOf( "n_hara" ) is >= 0 and var hara && skeleton.Parents[hipsAt] == hara && skeleton.IndexOf( "j_sebo_a" ) is >= 0 and var spine && skeleton.Parents[spine] == hara ? hara : hipsAt;
            var driven = new string[skeleton.Count];
            foreach( var bone in order ) driven[skeleton.IndexOf( bone )] = bone;
            var worldTurn = new Quaternion[skeleton.Count];
            var poses = new BoneTransform[frames][];
            for( var f = 0; f < frames; f++ ) {
                var (turns, places) = Between( motion, f / 30f / Math.Max( motion.FrameTime, 1e-4f ) );
                // Bones come after their parents: each one's world turn from its parent's, as the frame is put together
                for( var i = 0; i < skeleton.Count; i++ ) {
                    var parent = skeleton.Parents[i] >= 0 ? worldTurn[skeleton.Parents[i]] : Quaternion.Identity;
                    if( driven[i] is not { } bone ) { worldTurn[i] = Quaternion.Normalize( parent * restLocal[i].Rotation ); continue; }
                    // How far the joint has turned from its rest, in the game's space
                    var joint = match[bone];
                    var turned = Quaternion.Normalize( space * ( turns[joint] * Quaternion.Inverse( restTurns[joint] ) ) * back );
                    worldTurn[i] = Quaternion.Normalize( turned * fix[bone] * Rot( game[i] ) );
                }
                // The legs bent so the feet are where the file's are, and how far the whole body goes
                var travel = fit?.Fit( [.. places.Select( ToGame )], worldTurn, moveHips ) ?? ToGame( places[hipsJoint] - firstFrame.Places[hipsJoint] ) * scale;
                var move = Vector3.Transform( travel, Quaternion.Inverse( skeleton.Parents[carrier] >= 0 ? worldTurn[skeleton.Parents[carrier]] : Quaternion.Identity ) );
                var pose = poses[f] = ( BoneTransform[] )restLocal.Clone();
                for( var i = 0; i < skeleton.Count; i++ ) {
                    var parent = skeleton.Parents[i] >= 0 ? worldTurn[skeleton.Parents[i]] : Quaternion.Identity;
                    if( driven[i] == null ) { worldTurn[i] = Quaternion.Normalize( parent * restLocal[i].Rotation ); continue; } // hangs off a leg that was bent
                    pose[i].Rotation = Quaternion.Normalize( Quaternion.Inverse( parent ) * worldTurn[i] );
                }
                if( moveHips ) pose[carrier].Translation += move;
            }
            // The whole body moves by n_hara when the spine hangs off it, beside the hips
            var carries = moveHips && carrier != hipsAt ? skeleton.Names[carrier] : null;
            if( carries != null ) order.Add( carries );
            return new Fitted( poses, order, carries );
        }
    }
}
