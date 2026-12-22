using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using SharpDX.Direct3D11;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Checks colour rows in the preview on a made-up garment, with the real renderer and no game files: what is marked for a row is
    /// what turns red when the row does, and a click finds that row. Whether the game picks the same rows can only be seen in the game.
    /// </summary>
    public static class MaterialRowCheck {
        public const string Model = "chara/equipment/e9999/model/c0101e9999_top.mdl";
        private const string Folder = "chara/equipment/e9999/";
        public const string New = Folder + "material/v0001/mt_c0101e9999_top_a.mtrl", Old = Folder + "material/v0001/mt_c0101e9999_top_b.mtrl", Skin = Folder + "material/v0001/mt_c0101e9999_top_c.mtrl";
        private const string Id = Folder + "texture/v01_c0101e9999_top_id.tex", OldNormal = Folder + "texture/v01_c0101e9999_top_b_n.tex";
        private const string SkinBase = Folder + "texture/v01_c0101e9999_top_c_base.tex", SkinNormal = Folder + "texture/v01_c0101e9999_top_c_n.tex";
        private const int Size = 256;

        // ===== The garment =====

        private static byte[] Picture( Func<float, float, (byte R, byte G, byte B, byte A)> at ) {
            var bgra = new byte[Size * Size * 4];
            for( var y = 0; y < Size; y++ ) for( var x = 0; x < Size; x++ ) {
                var (r, g, b, a) = at( ( x + 0.5f ) / Size, ( y + 0.5f ) / Size );
                var o = ( y * Size + x ) * 4;
                (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (b, g, r, a);
            }
            return MdlMaterials.PlainTex( Size, Size, bgra );
        }

        /// <summary>The rows of the new material: eight stripes round the body, 0 (1A), 1 (1B), 4, 5, 10, 21, 30, and one going slowly from 30 to 31.</summary>
        private static readonly int[] Stripes = [0, 1, 4, 5, 10, 21, 30, -1];
        public static readonly int[] UsedRows = [0, 1, 4, 5, 10, 21, 30, 31];

        private static (byte, byte, byte, byte) IdAt( float u, float v ) {
            var row = Stripes[Math.Min( ( int )( v * 8 ), 7 )];
            return row < 0 ? (( byte )( 15 * 17 ), ( byte )( 255 - u * 255 ), ( byte )0, ( byte )255) : (( byte )( row / 2 * 17 ), ( byte )( row % 2 == 0 ? 255 : 0 ), ( byte )0, ( byte )255);
        }

        /// <summary>A material file. Rows in <paramref name="dyed"/> take a dye, those with an odd number from the second slot.</summary>
        private static byte[] Material( string shader, string[] textures, Vector3[] rows, int[] dyed = null ) {
            var text = new MemoryStream();
            ushort Text( string s ) { var at = ( ushort )text.Length; text.Write( Encoding.UTF8.GetBytes( s + "\0" ) ); return at; }
            var names = textures.Select( Text ).ToList();
            ushort uv = Text( "map1" ), colours = Text( "colorSet1" ), package = Text( shader );
            while( text.Length % 4 != 0 ) text.WriteByte( 0 );
            var table = new MemoryStream();
            using( var t = new BinaryWriter( table, Encoding.UTF8, true ) ) {
                foreach( var colour in rows ?? [] ) {
                    var halves = new float[rows.Length == 32 ? 32 : 16];
                    (halves[0], halves[1], halves[2]) = (colour.X, colour.Y, colour.Z);
                    (halves[3], halves[4], halves[5], halves[6]) = (1, 1, 1, 1);
                    halves[rows.Length == 32 ? 25 : 11] = 0.5f / 64; // the tile, as the game's files have it
                    foreach( var half in halves ) t.Write( ( Half )half );
                }
                for( var r = 0; r < ( rows?.Length ?? 0 ); r++ ) {
                    var on = dyed?.Contains( r ) == true ? 1u : 0;
                    if( rows.Length == 32 ) t.Write( on | ( uint )( 100 + r ) << 16 | ( uint )( r % 2 ) << 27 );
                    else t.Write( ( ushort )( on | ( uint )( 100 + r ) << 5 ) );
                }
            }
            using var stream = new MemoryStream();
            using var w = new BinaryWriter( stream );
            w.Write( 0x01030000u );
            w.Write( ( ushort )0 ); // size, below
            w.Write( ( ushort )table.Length ); w.Write( ( ushort )text.Length ); w.Write( package );
            w.Write( ( byte )names.Count ); w.Write( ( byte )1 ); w.Write( ( byte )( rows == null ? 0 : 1 ) ); w.Write( ( byte )4 );
            foreach( var at in rows == null ? [.. names, uv] : names.Append( uv ).Append( colours ) ) { w.Write( at ); w.Write( ( ushort )0 ); }
            w.Write( text.ToArray() );
            w.Write( rows == null ? 0u : 0xCu ); // a colour table, and dyes
            w.Write( table.ToArray() );
            for( var i = 0; i < 4; i++ ) w.Write( ( ushort )0 ); // no constants, keys or samplers
            w.Write( 0u );
            stream.Position = 4;
            w.Write( ( ushort )stream.Length );
            return stream.ToArray();
        }

        /// <summary>Three bands one above another: the new material, the old one and skin.</summary>
        private static byte[] Garment() {
            var model = new ModelWriter();
            void Band( string material, float bottom, float top, float wide ) {
                const int around = 48, up = 16;
                var mesh = new ModelWriter.Mesh { Material = "/" + Path.GetFileName( material ), Bones = ["j_sebo_b"] };
                var part = new ModelWriter.Part { Name = Path.GetFileName( material ) };
                for( var y = 0; y <= up; y++ ) for( var x = 0; x <= around; x++ ) {
                    var (turn, v) = (x / ( float )around * MathF.Tau, y / ( float )up);
                    var outward = new Vector3( MathF.Sin( turn ), 0, MathF.Cos( turn ) );
                    var radius = wide * ( 1 + 0.12f * MathF.Sin( v * MathF.PI ) );
                    mesh.Vertices.Add( new() {
                        Position = outward * radius * new Vector3( 1, 0, 0.7f ) + new Vector3( 0, top + ( bottom - top ) * v, 0 ), Normal = outward, Binormal = Vector3.UnitY, Handedness = 1,
                        Color = Vector4.One, Uv = new( x / ( float )around, v, 0, 0 ), Skin = [(0, 255)],
                    } );
                }
                for( var y = 0; y < up; y++ ) for( var x = 0; x < around; x++ ) {
                    ushort At( int dx, int dy ) => ( ushort )( ( y + dy ) * ( around + 1 ) + x + dx );
                    part.Indices.AddRange( [At( 0, 0 ), At( 0, 1 ), At( 1, 0 ), At( 1, 0 ), At( 0, 1 ), At( 1, 1 )] );
                }
                mesh.Parts.Add( part );
                model.Meshes.Add( mesh );
            }
            Band( New, 0.95f, 1.45f, 0.2f );
            Band( Old, 0.6f, 0.93f, 0.22f );
            Band( Skin, 1.47f, 1.6f, 0.07f );
            return model.ToBytes();
        }

        private static Vector3[] Plain( int rows ) => [.. Enumerable.Range( 0, rows ).Select( r => { var c = Colours[r % Colours.Length]; return c * c; } )]; // kept squared
        private static readonly Vector3[] Colours = [new( 0.25f, 0.3f, 0.42f ), new( 0.75f, 0.7f, 0.6f ), new( 0.35f, 0.5f, 0.4f ), new( 0.6f, 0.45f, 0.3f ), new( 0.2f, 0.2f, 0.24f ), new( 0.8f, 0.75f, 0.4f ), new( 0.4f, 0.35f, 0.5f )];

        /// <summary>The garment's files by game path.</summary>
        public static Dictionary<string, byte[]> Files( Vector3[] rows = null, Vector3[] oldRows = null ) => new() {
            [Model] = Garment(),
            [New] = Material( "character.shpk", [Id], rows ?? Plain( 32 ), [4, 5] ),
            [Old] = Material( "characterlegacy.shpk", [OldNormal], oldRows ?? Plain( 16 ), [3] ),
            [Skin] = Material( "skin.shpk", [SkinBase, SkinNormal], null ),
            [Id] = Picture( IdAt ),
            [OldNormal] = Picture( ( u, v ) => (128, 128, 255, ( byte )( 17 * ( int )( v * 16 ) )) ), // the sixteen rows from the top down
            [SkinBase] = Picture( ( _, _ ) => (230, 230, 230, 255) ),
            [SkinNormal] = Picture( ( u, _ ) => (128, 128, ( byte )( u < 0.5f ? 255 : 0 ), 255) ), // half of it takes the skin's colour
        };

        // ===== The checks =====

        /// <summary>Every check, one line each to <paramref name="say"/>; how many failed. Pictures go to <paramref name="pictures"/> when it is a folder.</summary>
        public static int Run( Device device, Action<string> say, string pictures = null ) {
            var wrong = 0;
            void Report( bool good, string text ) { if( !good ) wrong++; say( $"{( good ? "PASS" : "FAIL" )}  {text}" ); }
            var folder = Path.Combine( Path.GetTempPath(), $"vfx-material-row-check-{Guid.NewGuid():N}" );
            var (dyeColours, before) = (PreviewDyes.Colour, SceneProps.All.ToList());
            var turn = 0;

            CharacterModel Wear( Dictionary<string, byte[]> files ) {
                var to = Directory.CreateDirectory( Path.Combine( folder, $"{turn++}" ) ).FullName;
                GameOverlay.Set( files.ToDictionary( f => f.Key, f => { var local = Path.Combine( to, Path.GetFileName( f.Key ) ); File.WriteAllBytes( local, f.Value ); return local; } ), "material-row-check" );
                SceneProps.All.Clear();
                var prop = SceneProps.Add( Model, files[Model] );
                prop.Position = Vector3.Zero;
                return prop.Model;
            }

            using var renderer = new PreviewRenderer( device ) { ShowGrid = false, ShowGround = false, GroundOccludes = false };
            const int width = 480, height = 640;
            renderer.Resize( width, height );
            var camera = new OrbitCamera { Target = new( 0, 1.1f, 0 ), Yaw = 0.3f, Pitch = 0.05f, Distance = 1.45f };
            byte[] Draw( MaterialMark mark = null, string name = null ) {
                renderer.Marked = mark;
                renderer.Render( null, camera );
                var rgba = FrameCapture.ReadRgba( device, renderer.OutputTexture, out var w, out var h );
                if( pictures != null && name != null ) File.WriteAllBytes( Path.Combine( Directory.CreateDirectory( pictures ).FullName, name + ".png" ), FrameCapture.EncodePng( w, h, rgba ) );
                return rgba;
            }
            static int Off( byte[] a, byte[] b, int at ) => Math.Max( Math.Abs( a[at] - b[at] ), Math.Max( Math.Abs( a[at + 1] - b[at + 1] ), Math.Abs( a[at + 2] - b[at + 2] ) ) );

            try {
                var model = Wear( Files() );
                var plain = Draw( name: "plain" );

                // What a click finds, on a grid over the picture
                var seen = new List<(int At, string Material, Vector2 Uv)>();
                for( var y = 4; y < height; y += 9 ) for( var x = 4; x < width; x += 9 )
                    if( renderer.MaterialAt( new( ( x + 0.5f ) / width, ( y + 0.5f ) / height ) ) is { } hit ) seen.Add( (( y * width + x ) * 4, hit.Material, hit.Uv) );
                Report( seen.Count > 800 && seen.Select( s => s.Material ).Distinct().Count() == 3, $"a click finds the model and its three materials ({seen.Count} places)" );
                Report( renderer.MaterialAt( new( 0.01f, 0.01f ) ) == null, "a click beside the model finds nothing" );

                foreach( var (path, rows, used) in new[] { (New, 32, UsedRows), (Old, 16, [.. Enumerable.Range( 0, 16 )]) } ) {
                    var what = path == New ? "id texture" : "old normal map";
                    var map = MdlMaterials.RowsOf( MdlMaterials.Find( "/" + Path.GetFileName( path ), Model )!.Value.Data );
                    Report( map?.Rows == rows, $"{what}: says where its rows go" );
                    if( map == null ) continue;
                    Report( Enumerable.Range( 0, rows ).All( r => map.Share( r ) > 0.0001 == used.Contains( r ) ), $"{what}: knows which rows are used" );
                    var named = MdlMaterials.Named( model.Parts.Select( p => p.Material ), path );
                    int compared = 0, off = 0, clicked = 0, missed = 0;
                    foreach( var row in used ) {
                        Vector3[] Red() { var table = Plain( rows ); table[row] = new( 4, 0, 0 ); return table; }
                        Wear( path == New ? Files( Red() ) : Files( oldRows: Red() ) );
                        var red = Draw();
                        model = Wear( Files() );
                        var marked = Draw( new( named, map, row ), $"{( path == New ? "new" : "old" )}-row{row:00}" );
                        foreach( var (at, material, uv) in seen ) {
                            if( path == New && uv.Y > 7 / 8f && named.Contains( material ) ) continue; // two rows mixed: neither quite marked nor quite not (checked below)
                            // Away from where one row ends and another begins the answer is plain
                            var change = Off( red, plain, at );
                            var sure = change is < 4 or > 60;
                            for( var d = -3; d <= 3 && sure; d++ ) sure = Math.Abs( Off( red, plain, at + d * 4 ) - change ) < 12 && Math.Abs( Off( red, plain, at + d * width * 4 ) - change ) < 12;
                            if( !sure ) continue;
                            var turnedRed = change > 60;
                            compared++;
                            var darker = marked[at] + marked[at + 1] + marked[at + 2] < 0.7 * ( plain[at] + plain[at + 1] + plain[at + 2] );
                            if( darker == turnedRed ) off++;
                            if( !turnedRed || !named.Contains( material ) ) continue;
                            clicked++;
                            if( map.RowAt( uv ) != row ) missed++;
                        }
                    }
                    Report( compared > 5000 && off == 0, $"{what}: what is marked is what turns red with the row ({compared} places in {used.Length} rows, {off} wrong)" );
                    Report( clicked > 200 && missed == 0, $"{what}: a click there finds the row ({clicked} places, {missed} wrong)" );
                }

                // A of a pair is full green, and between A and B the marks fade with the mix
                var ids = MdlMaterials.RowsOf( Files()[New] );
                Report( ids.RowAt( new( 0.5f, 0.05f ) ) == 0 && ids.RowAt( new( 0.5f, 0.18f ) ) == 1 && ids.RowAt( new( 0.2f, 0.95f ) ) == 30 && ids.RowAt( new( 0.8f, 0.95f ) ) == 31, "full green is the first row of a pair, and a click gives the row there is most of" );
                Report( ids.RowAt( new( 3.5f, -0.95f ) ) == 0, "texture coordinates repeat" );
                var (aw, ah, amounts) = ids.Amounts( 31 );
                byte Amount( float u ) => amounts[( int )( 0.95f * ah ) * aw + ( int )( u * aw )];
                Report( Amount( 0.1f ) is > 15 and < 40 && Amount( 0.5f ) is > 115 and < 140 && Amount( 0.9f ) is > 215 and < 240, "where two rows mix, a row counts for its share" );

                // A whole material, and nothing
                Draw( new( ["/" + Path.GetFileName( Old )] ), "material" );
                Report( Draw().SequenceEqual( plain ), "with nothing marked the picture is as before" );

                // A split view: every picture has the marks, from its own side and in its own size, and a click goes by the one drawn last
                using( var beside = new PreviewRenderer.Targets() ) {
                    var whole = new MaterialMark( ["/" + Path.GetFileName( Old )] );
                    var alone = Draw( whole );
                    using var main = new PreviewRenderer.Targets();
                    var back = new OrbitCamera { Target = camera.Target, Yaw = camera.Yaw + MathF.PI, Pitch = camera.Pitch, Distance = camera.Distance };
                    byte[] Side( MaterialMark mark ) {
                        renderer.Use( beside );
                        renderer.Resize( 300, 200 );
                        renderer.Marked = mark;
                        renderer.Render( null, back );
                        return FrameCapture.ReadRgba( device, renderer.OutputTexture, out _, out _ );
                    }
                    byte[] Main() { renderer.Use( main ); renderer.Resize( width, height ); return Draw( whole ); }
                    var unmarked = Side( null );
                    var marked = Side( whole );
                    var same = Main().SequenceEqual( alone );
                    renderer.Use( beside );
                    var kept = FrameCapture.ReadRgba( device, renderer.OutputTexture, out _, out _ ).SequenceEqual( marked );
                    Report( !marked.SequenceEqual( unmarked ) && same && kept, "split view: each picture has its own marks" );
                    Main();
                    Report( seen.All( s => renderer.MaterialAt( new( ( s.At / 4 % width + 0.5f ) / width, ( s.At / 4 / width + 0.5f ) / height ) ) is { } hit && hit.Material == s.Material && Vector2.Distance( hit.Uv, s.Uv ) < 0.001f ), "split view: a click finds what is in the picture it is in" );
                    renderer.Use( new() );
                    renderer.Resize( width, height );
                }

                // Dyes: only rows that take one, each from its slot
                PreviewDyes.Colour = ( old, template, stain ) => template is 103 or 104 or 105 ? stain == 1 ? new( 1, 0, 0 ) : new( 0, 0, 1 ) : null;
                (PreviewDyes.Stains[0], PreviewDyes.Stains[1]) = (1, 2);
                Wear( Files() );
                var worn = Draw( name: "dyed" );
                bool Dyed( int row, Func<byte[], int, bool> looks, string path = New ) {
                    var map = MdlMaterials.RowsOf( Files()[path] );
                    var places = seen.Where( s => Path.GetFileName( s.Material ) == Path.GetFileName( path ) && map.RowAt( s.Uv ) == row && map.RowAt( s.Uv - new Vector2( 0, 0.02f ) ) == row && map.RowAt( s.Uv + new Vector2( 0, 0.02f ) ) == row ).ToList();
                    return places.Count > 5 && places.All( s => looks( worn, s.At ) );
                }
                static bool Red1( byte[] p, int at ) => p[at] > 80 && p[at + 2] < 30;
                static bool Blue( byte[] p, int at ) => p[at + 2] > 80 && p[at] < 30;
                Report( Dyed( 4, Red1 ) && Dyed( 5, Blue ), "rows take the dye of their slot" );
                Report( Dyed( 10, ( p, at ) => Off( p, plain, at ) < 3 ), "rows without a dye stay as they are" );
                Report( Dyed( 3, Red1, Old ), "old materials take the first dye" );
                (PreviewDyes.Stains[0], PreviewDyes.Stains[1]) = (0, 0);

                CharacterLook.Skin = new( 0.5f, 0.8f, 0.5f );
                Wear( Files() );
                var green = Draw( name: "skin" );
                CharacterLook.Skin = null;
                var skin = seen.Where( s => Path.GetFileName( s.Material ) == Path.GetFileName( Skin ) && MathF.Abs( s.Uv.X - 0.5f ) > 0.03f && s.Uv.X is > 0.03f and < 0.97f ).ToList();
                Report( skin.Count > 20 && skin.Any( s => s.Uv.X < 0.5f ) && skin.Any( s => s.Uv.X > 0.5f ) && skin.All( s => green[s.At] < 0.7f * plain[s.At] == s.Uv.X < 0.5f ), $"skin takes its colour only where its normal map says so ({skin.Count} places)" );
                Wear( Files() );
                Report( Draw().SequenceEqual( plain ), "without dyes and colours the picture is as before" );
            }
            finally {
                PreviewDyes.Colour = dyeColours;
                (PreviewDyes.Stains[0], PreviewDyes.Stains[1], CharacterLook.Skin) = (0, 0, null);
                GameOverlay.Clear();
                SceneProps.All.Clear();
                SceneProps.All.AddRange( before );
                try { Directory.Delete( folder, true ); } catch( IOException ) { }
            }
            return wrong;
        }

        /// <summary>The garment as a mod, for trying the interface without the game.</summary>
        public static void WriteMod( string path ) {
            var files = Files();
            File.Delete( path );
            using var zip = System.IO.Compression.ZipFile.Open( path, System.IO.Compression.ZipArchiveMode.Create );
            void Add( string name, byte[] data ) { using var entry = zip.CreateEntry( name ).Open(); entry.Write( data ); }
            Add( "meta.json", Encoding.UTF8.GetBytes( "{\"FileVersion\":3,\"Name\":\"Colour rows\",\"Author\":\"XIV-VFXStudio\",\"Description\":\"\",\"Version\":\"1\",\"Website\":\"\",\"ModTags\":[]}" ) );
            Add( "default_mod.json", Encoding.UTF8.GetBytes( System.Text.Json.JsonSerializer.Serialize( new { Name = "", Priority = 0, Files = files.Keys.ToDictionary( k => k, k => k.Replace( '/', '\\' ) ), FileSwaps = new { }, Manipulations = Array.Empty<object>() } ) ) );
            foreach( var (name, data) in files ) Add( name, data );
        }
    }
}
