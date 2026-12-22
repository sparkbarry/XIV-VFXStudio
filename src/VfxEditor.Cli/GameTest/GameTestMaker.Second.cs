using System.Globalization;
using System.Numerics;
using System.Text;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli.GameTest;

/// <summary>What only the second round needs.</summary>
public sealed partial class GameTestMaker {
    // ===== One row of a colour table =====

    /// <summary>The material with a row made bright red that no dye changes, or null when it has no such row.</summary>
    public static byte[] RedRow( byte[] material, int row ) {
        if( MdlMaterials.TableOf( material ) is not { } table || row < 0 || row >= table.Length ) return null;
        var data = ( byte[] )material.Clone();
        var size = BitConverter.ToUInt16( data, 6 );
        var head = 16 + ( data[12] + data[13] + data[14] ) * 4 + BitConverter.ToUInt16( data, 8 );
        var additional = data[15];
        var (rowSize, dyeSize) = table.Length == 32 ? (64, 4) : (32, 2);
        var start = head + additional;
        // Diffuse, and light of its own: both begin at the same halves in old and new tables
        foreach( var (at, colour) in new[] { (0, new Vector3( 1, 0, 0 )), (8, new Vector3( 0.6f, 0, 0 )) } )
            for( var i = 0; i < 3; i++ ) BitConverter.TryWriteBytes( data.AsSpan( start + row * rowSize + ( at + i ) * 2 ), ( Half )colour[i] );
        var dyes = start + table.Length * rowSize;
        if( additional > 0 && ( data[head] & 0x8 ) != 0 && size >= table.Length * ( rowSize + dyeSize ) ) data.AsSpan( dyes + row * dyeSize, dyeSize ).Clear();
        return data;
    }

    /// <summary>
    /// Makes one row of a worn piece red where the editor says the row goes, with a picture of that. The row is one of a pair that
    /// are both used: were the two the other way round in the game, the red would be in the wrong place.
    /// </summary>
    public Made ColourRow( IEnumerable<WornCharacter.Piece> worn, out string gear, out string picture ) {
        var found = new List<(WornCharacter.Piece Piece, ModelSwap.Part Part, int Row, double Clear)>();
        foreach( var piece in worn ) foreach( var part in ModelSwap.Parts( piece.Thing ).Where( p => p.Role == "material" && p.Data != null && ( p.Race.Length == 0 || p.Race == piece.Race ) ) ) {
            if( MdlMaterials.RowsOf( part.Data ) is not { } map ) continue;
            for( var pair = 0; pair + 1 < map.Rows; pair += 2 ) {
                var (a, b) = (map.Share( pair ), map.Share( pair + 1 ));
                found.Add( (piece, part, a >= b ? pair : pair + 1, Math.Min( a, b )) );
            }
        }
        if( found.Count == 0 ) throw new InvalidOperationException( "身上的装备没有能看出颜色行的材质，请换一件再生成" );
        var best = found.MaxBy( f => f.Clear );
        if( best.Clear < 0.02 ) throw new InvalidOperationException( "身上的装备每组颜色只用了一行，看不出对错，请换一件花纹多的再生成" );
        gear = best.Piece.Thing.Name;
        var red = RedRow( best.Part.Data, best.Row );
        picture = ColourRowPicture( best.Piece.Model, ModelSwap.Parts( best.Piece.Thing ).Find( p => p.Role == "model" && p.Path.Equals( best.Piece.Model, StringComparison.OrdinalIgnoreCase ) )?.Data, best.Part.Path, red );
        return new( new() { [best.Part.Path] = red }, [], $"{Path.GetFileName( best.Part.Path )} 第 {best.Row / 2 + 1} 组 {( best.Row % 2 == 0 ? "A" : "B" )} 行，占贴图 {best.Clear:P0} 以上" );
    }

    /// <summary>The piece alone, from the front and from behind.</summary>
    private string ColourRowPicture( string model, byte[] shape, string path, byte[] material ) {
        const string name = "颜色行.png";
        const int width = 480, height = 480;
        var before = SceneProps.All.ToList();
        try {
            var device = Plugin.DirectXManager?.Device ?? throw new InvalidOperationException( "没有可用的 D3D11 设备" );
            var local = Path.Combine( Directory.CreateDirectory( Path.Combine( folder.Materials, "颜色行" ) ).FullName, Path.GetFileName( path ) );
            File.WriteAllBytes( local, material );
            GameOverlay.Set( new Dictionary<string, string> { [path] = local }, "game test" );
            SceneProps.All.Clear();
            var prop = SceneProps.Add( model, shape );
            var beside = prop.Position = new( 50, 0, 0 ); // the character stands in the middle
            var (low, high) = (new Vector3( float.MaxValue ), new Vector3( float.MinValue ));
            foreach( var (position, _) in prop.Model.Triangles ) (low, high) = (Vector3.Min( low, position ), Vector3.Max( high, position ));
            using var renderer = new PreviewRenderer( device ) { ShowGrid = false, ShowGround = false, GroundOccludes = false };
            renderer.Resize( width, height );
            var both = new byte[width * 2 * height * 4];
            for( var side = 0; side < 2; side++ ) {
                renderer.Render( null, new OrbitCamera { Target = beside + ( low + high ) / 2, Yaw = side * MathF.PI, Pitch = 0.05f, Distance = Math.Max( 0.3f, Vector3.Distance( low, high ) * 1.5f ) } );
                var rgba = FrameCapture.ReadRgba( device, renderer.OutputTexture, out _, out _ );
                for( var y = 0; y < height; y++ ) Array.Copy( rgba, y * width * 4, both, ( y * width * 2 + side * width ) * 4, width * 4 );
            }
            File.WriteAllBytes( folder.At( name ), FrameCapture.EncodePng( width * 2, height, both ) );
            return name;
        }
        catch( Exception e ) {
            Console.WriteLine( $"  预览图没有画出来：{e.Message}" );
            return "";
        }
        finally {
            GameOverlay.Clear();
            SceneProps.All.Clear();
            SceneProps.All.AddRange( before );
        }
    }

    // ===== A motion from outside =====

    /// <summary>
    /// A motion file with the names Mixamo uses: from standing, the left arm goes straight up, the right one out level and the left
    /// knee up, and back. Left and right differ, so that a mirrored import shows.
    /// </summary>
    public static string Bvh( int frames = 120 ) {
        const string turn = "CHANNELS 3 Zrotation Xrotation Yrotation";
        static string N( float v ) => v.ToString( "0.####", CultureInfo.InvariantCulture );
        var text = new StringBuilder( "HIERARCHY\n" );
        void Joint( string kind, string name, Vector3 at, Action inside ) {
            text.Append( $"{kind} {name}\n{{\nOFFSET {N( at.X )} {N( at.Y )} {N( at.Z )}\n" );
            if( kind != "End" ) text.Append( kind == "ROOT" ? "CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation\n" : turn + "\n" );
            inside?.Invoke();
            text.Append( "}\n" );
        }
        void Chain( params (string Name, Vector3 At)[] joints ) {
            if( joints.Length == 1 ) Joint( "End", "Site", joints[0].At, null );
            else Joint( "JOINT", joints[0].Name, joints[0].At, () => Chain( joints[1..] ) );
        }
        void Arm( string side, float x ) => Chain( (side + "Shoulder", new( 0.05f * x, 0.35f, 0 )), (side + "Arm", new( 0.1f * x, 0, 0 )), (side + "ForeArm", new( 0.25f * x, 0, 0 )), (side + "Hand", new( 0.25f * x, 0, 0 )), ("", new( 0.1f * x, 0, 0 )) );
        void Leg( string side, float x ) => Chain( (side + "UpLeg", new( 0.1f * x, 0, 0 )), (side + "Leg", new( 0, -0.45f, 0 )), (side + "Foot", new( 0, -0.45f, 0 )), (side + "ToeBase", new( 0, -0.05f, 0.12f )), ("", new( 0, 0, 0.05f )) );
        Joint( "ROOT", "Hips", new( 0, 1, 0 ), () => {
            Joint( "JOINT", "Spine", new( 0, 0.1f, 0 ), () => {
                Chain( ("Neck", new( 0, 0.4f, 0 )), ("Head", new( 0, 0.1f, 0 )), ("", new( 0, 0.1f, 0 )) );
                Arm( "Left", 1 );
                Arm( "Right", -1 );
            } );
            Leg( "Left", 1 );
            Leg( "Right", -1 );
        } );
        text.Append( $"MOTION\nFrames: {frames}\nFrame Time: 0.0333333\n" );
        // Where the channels of a joint begin, in the order above
        const int hipHeight = 1, leftArm = 18, rightArm = 30, leftUpLeg = 39, leftLeg = 42, channels = 63;
        for( var frame = 0; frame < frames; frame++ ) {
            // A second to get there and a second to come back, holding between
            var edge = Math.Min( frame, frames - 1 - frame ) / 30f;
            var there = edge >= 1 ? 1 : edge * edge * ( 3 - 2 * edge );
            var row = new float[channels];
            row[hipHeight] = 1;
            row[leftArm] = float.Lerp( -75, 85, there );
            row[rightArm] = float.Lerp( 75, 0, there );
            row[leftUpLeg + 1] = -80 * there;
            row[leftLeg + 1] = 85 * there;
            text.AppendJoin( ' ', row.Select( N ) ).Append( '\n' );
        }
        return text.ToString();
    }

    /// <summary>The motion in place of an emote's, the way the import wizard puts it there.</summary>
    public Made Imported( Emote emote ) {
        var file = Path.Combine( folder.Materials, "导入的动作.bvh" );
        File.WriteAllText( file, Bvh() );
        var target = MotionTargets.FindEmote( emote.Command.Length > 0 ? emote.Command : emote.Name );
        var made = MotionMod.Make( MotionRetarget.Read( file ), MotionTargets.Of( target, target.Ways[0] ), new( Race: emote.Race ) );
        foreach( var note in made.Notes ) Console.WriteLine( "  " + note.Split( '¦' )[0].Split( " / " )[0] );
        return new( new( made.Files ), [], $"{made.Bones} 根骨骼，{made.Frames} 帧" );
    }
}
