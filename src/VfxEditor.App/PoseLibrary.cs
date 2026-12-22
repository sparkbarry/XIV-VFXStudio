using System.IO.Compression;
using System.Numerics;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// A pose library, as Blender's and Brio's: poses kept as Brio .pose files with a picture beside each, in a folder
/// of the settings. Click one to put it on the character: the whole body, the chosen bones or this page's, part of
/// the way (blend), or mirrored.
/// </summary>
internal sealed partial class PoseWindow {
    private sealed class LibraryPose {
        public required string Path;
        public string Name => System.IO.Path.GetFileNameWithoutExtension( Path );
        public string Picture => System.IO.Path.ChangeExtension( Path, ".png" );
        public IDalamudTextureWrap? Wrap;
        public bool Tried;
    }

    private static string LibraryFolder => System.IO.Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "poses" );
    private List<LibraryPose>? Library;
    private DateTime LibraryRead;
    private int LibraryScope; // 0 every bone, 1 the chosen ones, 2 this page's
    private float LibraryBlend = 1;
    private bool LibraryMirror;
    private string LibraryFilter = "", NewPoseName = "";
    private LibraryPose? RenamingPose;
    private string PoseRename = "";

    private static readonly string[] ScopeNames = ["全身¦Whole body", "选中的骨骼¦Chosen bones", "当前页的骨骼¦This page's bones"];

    private void ReadLibrary( bool again = false ) {
        if( Library != null && !again && DateTime.Now - LibraryRead < TimeSpan.FromSeconds( 3 ) ) return;
        LibraryRead = DateTime.Now;
        var files = Directory.Exists( LibraryFolder ) ? Directory.GetFiles( LibraryFolder, "*.pose" ).OrderBy( f => f, StringComparer.CurrentCultureIgnoreCase ).ToList() : [];
        var old = Library ?? [];
        if( !again && Library != null && old.Select( p => p.Path ).SequenceEqual( files ) ) return;
        foreach( var gone in old.Where( p => !files.Contains( p.Path ) ) ) gone.Wrap?.Dispose();
        Library = [.. files.Select( f => old.Find( p => p.Path == f ) ?? new LibraryPose { Path = f } )];
    }

    private void LibraryCard( ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        if( ShowCard == "library" ) ImGui.SetNextItemOpen( true );
        if( !ImGui.CollapsingHeader( $"{FontAwesomeIcon.Images.ToIconString()}  {Gui.T( "姿势库¦Pose library" )}###library" ) ) return;
        if( ShowCard == "library" ) { ImGui.SetScrollHereY( 0 ); ShowCard = null; }
        var s = ImGuiHelpers.GlobalScale;
        ReadLibrary();

        // Keeping the pose there now
        ImGui.SetNextItemWidth( Math.Max( 80 * s, ImGui.GetContentRegionAvail().X - Modern.Width( "存入姿势库¦Add to library" ) - 8 * s ) );
        ImGui.InputTextWithHint( "##newpose", Gui.T( "姿势名，例如 挥手¦Pose name, e.g. Wave" ), ref NewPoseName, 64 );
        var named = Clean( NewPoseName ).Length > 0;
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.Camera, "存入姿势库¦Add to library", Modern.Blue, named ) && named ) KeepPose( caster, skeleton, Clean( NewPoseName ) );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把预览里现在的整个姿势存进姿势库，缩略图就是预览里看到的样子¦Keeps the whole pose in the preview, with a picture of the preview as it is now" );

        // How a pose goes on
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "套用到¦Put on" );
        ImGui.SameLine();
        ImGui.SetNextItemWidth( Math.Min( 130 * s, ImGui.GetContentRegionAvail().X ) );
        if( ImGui.BeginCombo( "##scope", Gui.T( ScopeNames[LibraryScope] ) ) ) {
            for( var n = 0; n < ScopeNames.Length; n++ ) if( ImGui.Selectable( Gui.T( ScopeNames[n] ), n == LibraryScope ) ) LibraryScope = n;
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "例如只套用手的姿势：切到“手”页，选“当前页的骨骼”¦To put on only the hands: go to the Hands page and choose This page's bones" );
        Modern.Flow( 150 * s );
        ImGui.SetNextItemWidth( 100 * s );
        var blend = LibraryBlend * 100;
        if( ImGui.SliderFloat( Gui.T( "混合¦Blend" ), ref blend, 0, 100, "%.0f%%" ) ) LibraryBlend = blend / 100;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "100% 完全换成库里的姿势；50% 停在现在和库里姿势的中间¦100% becomes the library pose; 50% stops halfway between the pose now and it" );
        Modern.Flow( Modern.Width( "镜像¦Mirrored" ) + 30 * s );
        Gui.Checkbox( "镜像¦Mirrored", ref LibraryMirror );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "左右对调着套用（举左手的姿势变成举右手）。也可以右键缩略图选“镜像套用”¦Put on with left and right swapped (raising the left hand becomes the right). Or right click a picture for Mirrored" );

        if( Library!.Count > 8 ) {
            ImGui.SetNextItemWidth( ImGui.GetContentRegionAvail().X );
            ImGui.InputTextWithHint( "##posefilter", Gui.T( "搜索姿势¦Search poses" ), ref LibraryFilter, 64 );
        }

        // The pictures
        var shown = Library.Where( p => LibraryFilter.Length == 0 || p.Name.Contains( LibraryFilter, StringComparison.CurrentCultureIgnoreCase ) ).ToList();
        if( shown.Count == 0 ) Modern.Hint( Library.Count == 0
            ? "姿势库是空的：摆好姿势，起个名字，点“存入姿势库”。Brio、Anamnesis 的 .pose 文件也可以直接放进姿势库文件夹。¦The library is empty: pose the character, name it and Add to library. Brio and Anamnesis .pose files can go straight into the library folder too."
            : "没有找到这个名字的姿势¦No pose by that name" );
        var side = 92 * s;
        var cell = side + ImGui.GetStyle().ItemSpacing.X;
        var columns = Math.Max( 1, ( int )( ( ImGui.GetContentRegionAvail().X + ImGui.GetStyle().ItemSpacing.X ) / cell ) );
        for( var n = 0; n < shown.Count; n++ ) {
            if( n % columns != 0 ) ImGui.SameLine();
            PoseTile( shown[n], side, caster, skeleton );
        }

        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "打开姿势库文件夹¦Open the library folder" ) ) {
            try {
                Directory.CreateDirectory( LibraryFolder );
                System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( LibraryFolder ) { UseShellExecute = true } );
            }
            catch( Exception e ) { Say( e.Message, true ); }
        }
        Modern.Flow( "导入 .pose 到库…¦Import .pose into it…", true );
        if( Modern.Secondary( FontAwesomeIcon.FileImport, "导入 .pose 到库…¦Import .pose into it…" ) && NativeDialogs.OpenFile( owner, "Brio / Anamnesis / Ktisis 姿势¦Brio, Anamnesis or Ktisis pose", "*.pose" ) is { Length: > 0 } file ) {
            try {
                Directory.CreateDirectory( LibraryFolder );
                var to = Unused( Path.GetFileNameWithoutExtension( file ) );
                File.Copy( file, to );
                ReadLibrary( true );
                Say( $"已加入姿势库：{Path.GetFileNameWithoutExtension( to )}（套用后右键它可以拍缩略图）¦Added {Path.GetFileNameWithoutExtension( to )} (put it on, then right click it to take its picture)" );
            }
            catch( Exception e ) { Say( e.Message, true ); }
        }
    }

    private unsafe void PoseTile( LibraryPose pose, float side, ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.PushID( pose.Path );
        ImGui.BeginGroup();
        var corner = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton( "##tile", new Vector2( side ), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight );
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( corner, corner + new Vector2( side ), 0xFF26272C, 6 * s );
        if( Picture( pose ) is { } wrap ) draw.AddImageRounded( new ImTextureRef( null, new ImTextureID( ( nint )wrap.Handle.Handle ) ), corner + new Vector2( 2 * s ), corner + new Vector2( side - 2 * s ), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 5 * s );
        else {
            var icon = FontAwesomeIcon.User.ToIconString();
            var size = ImGui.CalcTextSize( icon );
            draw.AddText( corner + ( new Vector2( side ) - size ) / 2, 0x60FFFFFF, icon );
        }
        draw.AddRect( corner, corner + new Vector2( side ), hovered ? 0xFF30C0FFu : 0xFF3A3C44u, 6 * s, 0, hovered ? 2 * s : 1 );
        // The name under it, cut to fit
        var name = pose.Name;
        while( name.Length > 1 && ImGui.CalcTextSize( name ).X > side ) name = name[..^2] + "…";
        ImGui.SetCursorScreenPos( corner + new Vector2( ( side - ImGui.CalcTextSize( name ).X ) / 2, side + 2 * s ) );
        ImGui.TextUnformatted( name );
        ImGui.EndGroup();

        if( hovered ) Gui.SetTooltip( $"{pose.Name}\n{Gui.T( "单击套用（按上面的范围、混合和镜像）；右键更多¦Click to put it on (by the settings above); right click for more" )}" );
        if( clicked && !ImGui.IsItemClicked( ImGuiMouseButton.Right ) ) PutOn( pose, skeleton, LibraryMirror );
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) ) ImGui.OpenPopup( "##posemenu" );
        if( ImGui.BeginPopup( "##posemenu" ) ) {
            if( Gui.Selectable( LibraryMirror ? "不镜像套用¦Put on, not mirrored" : "镜像套用¦Put on mirrored" ) ) PutOn( pose, skeleton, !LibraryMirror );
            if( Gui.Selectable( "用预览现在的样子当缩略图¦Use the preview as its picture" ) ) TakePicture( pose.Picture, caster, skeleton, pose );
            if( Gui.Selectable( "用现在的姿势覆盖它¦Replace it with the pose now" ) ) {
                try {
                    PoseTools.ExportPose( pose.Path, skeleton, caster.Pose!, pose.Name );
                    TakePicture( pose.Picture, caster, skeleton, pose );
                    Say( $"已更新姿势 {pose.Name}¦Updated {pose.Name}" );
                }
                catch( Exception e ) { Say( e.Message, true ); }
            }
            if( Gui.Selectable( "改名…¦Rename…" ) ) { RenamingPose = pose; PoseRename = pose.Name; }
            ImGui.Separator();
            if( Gui.Selectable( "删除（移到 .deleted 文件夹）¦Delete (moved to the .deleted folder)" ) ) {
                try {
                    var bin = Path.Combine( LibraryFolder, ".deleted" );
                    Directory.CreateDirectory( bin );
                    File.Move( pose.Path, Path.Combine( bin, Path.GetFileName( pose.Path ) ), true );
                    if( File.Exists( pose.Picture ) ) File.Move( pose.Picture, Path.Combine( bin, Path.GetFileName( pose.Picture ) ), true );
                    pose.Wrap?.Dispose();
                    ReadLibrary( true );
                    Say( $"已删除 {pose.Name}（在姿势库的 .deleted 文件夹里还能找回）¦Deleted {pose.Name} (still in the library's .deleted folder)" );
                }
                catch( Exception e ) { Say( e.Message, true ); }
            }
            ImGui.EndPopup();
        }
        if( RenamingPose == pose ) {
            ImGui.OpenPopup( "##renamepose" );
            RenamingPose = null;
        }
        if( ImGui.BeginPopup( "##renamepose" ) ) {
            ImGui.SetNextItemWidth( 200 * s );
            if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
            var done = ImGui.InputText( "##rename", ref PoseRename, 64, ImGuiInputTextFlags.EnterReturnsTrue );
            ImGui.SameLine();
            done |= Gui.Button( "改名¦Rename" );
            if( done && Clean( PoseRename ) is { Length: > 0 } clean && clean != pose.Name ) {
                try {
                    var to = Unused( clean );
                    var picture = pose.Picture;
                    File.Move( pose.Path, to );
                    if( File.Exists( picture ) ) File.Move( picture, Path.ChangeExtension( to, ".png" ) );
                    pose.Wrap?.Dispose();
                    ReadLibrary( true );
                }
                catch( Exception e ) { Say( e.Message, true ); }
                ImGui.CloseCurrentPopup();
            }
            else if( done ) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private static string Clean( string name ) => string.Concat( name.Trim().Where( c => !Path.GetInvalidFileNameChars().Contains( c ) ) );

    private static string Unused( string name ) {
        var path = Path.Combine( LibraryFolder, $"{name}.pose" );
        for( var n = 2; File.Exists( path ); n++ ) path = Path.Combine( LibraryFolder, $"{name} {n}.pose" );
        return path;
    }

    private void PutOn( LibraryPose pose, Standalone.Core.HavokSkeleton skeleton, bool mirror ) {
        try {
            var rest = PreviewScene.ActorIdle is { } idle && idle.Length == skeleton.Count ? idle : skeleton.ReferencePose;
            var (changes, _, _) = PoseLayer.ReadPose( pose.Path, skeleton, rest );
            Func<string, bool> only = LibraryScope switch {
                1 => b => Chosen.Contains( b ),
                2 => Shows,
                _ => _ => true,
            };
            if( LibraryScope == 1 && Chosen.Count == 0 ) { Say( "先选中要套用的骨骼¦Choose the bones to put it on first", true ); return; }
            PoseLayer.Remember();
            var count = PoseLayer.PutPose( changes, skeleton, Frame, AutoKey, only, LibraryBlend, mirror );
            Changed();
            Say( $"已套用 {pose.Name}{( mirror ? "（镜像）" : "" )}：{count} 根骨骼{( LibraryBlend < 1 ? $"，混合 {LibraryBlend * 100:0}%" : "" )}¦Put on {pose.Name}{( mirror ? " (mirrored)" : "" )}: {count} bones{( LibraryBlend < 1 ? $", {LibraryBlend * 100:0}% blend" : "" )}" );
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private void KeepPose( ActorRig caster, Standalone.Core.HavokSkeleton skeleton, string name ) {
        try {
            if( caster.Pose is not { } model ) throw new InvalidOperationException( "预览里的角色还没有姿势 / no pose yet" );
            Directory.CreateDirectory( LibraryFolder );
            var path = Unused( name );
            var count = PoseTools.ExportPose( path, skeleton, model, name );
            ReadLibrary( true );
            TakePicture( Path.ChangeExtension( path, ".png" ), caster, skeleton, Library!.Find( p => p.Path == path ) );
            NewPoseName = "";
            Say( $"已存入姿势库：{Path.GetFileNameWithoutExtension( path )}（{count} 根骨骼）¦Added {Path.GetFileNameWithoutExtension( path )} ({count} bones)" );
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    /// <summary>A square picture of the character as the preview shows it now (without the bones drawn over it).</summary>
    private void TakePicture( string path, ActorRig caster, Standalone.Core.HavokSkeleton skeleton, LibraryPose? pose ) {
        try {
            var renderer = preview.RendererForCapture;
            var rgba = FrameCapture.ReadRgba( renderer.Device, renderer.OutputTexture, out var width, out var height );
            // Around the bones on the screen
            var points = skeleton.Names.Select( n => preview.ScreenOf( caster.Bone( n ) ) ).OfType<Vector2>().Select( p => p - preview.ViewCorner ).ToList();
            Vector2 min = new( 0 ), max = new( width, height );
            if( points.Count > 0 ) (min, max) = (points.Aggregate( Vector2.Min ), points.Aggregate( Vector2.Max ));
            var middle = ( min + max ) / 2;
            var square = Math.Clamp( Math.Max( max.X - min.X, max.Y - min.Y ) * 1.2f, 32, Math.Min( width, height ) );
            var left = Math.Clamp( middle.X - square / 2, 0, width - square );
            var top = Math.Clamp( middle.Y - square / 2, 0, height - square );
            const int Size = 128;
            var picture = new byte[Size * Size * 4];
            var step = square / Size;
            for( var y = 0; y < Size; y++ )
                for( var x = 0; x < Size; x++ ) {
                    // Four samples a pixel, so small bones do not shimmer away
                    int r = 0, g = 0, b = 0;
                    for( var k = 0; k < 4; k++ ) {
                        var sx = Math.Clamp( ( int )( left + ( x + 0.25f + 0.5f * ( k & 1 ) ) * step ), 0, width - 1 );
                        var sy = Math.Clamp( ( int )( top + ( y + 0.25f + 0.5f * ( k >> 1 ) ) * step ), 0, height - 1 );
                        var at = ( sy * width + sx ) * 4;
                        (r, g, b) = (r + rgba[at], g + rgba[at + 1], b + rgba[at + 2]);
                    }
                    var to = ( y * Size + x ) * 4;
                    (picture[to], picture[to + 1], picture[to + 2], picture[to + 3]) = (( byte )( r / 4 ), ( byte )( g / 4 ), ( byte )( b / 4 ), 255);
                }
            File.WriteAllBytes( path, FrameCapture.EncodePng( Size, Size, picture ) );
            if( pose != null ) { pose.Wrap?.Dispose(); pose.Wrap = null; pose.Tried = false; }
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private static IDalamudTextureWrap? Picture( LibraryPose pose ) {
        if( pose.Wrap != null || pose.Tried ) return pose.Wrap;
        pose.Tried = true;
        try {
            if( File.Exists( pose.Picture ) && ReadPng( File.ReadAllBytes( pose.Picture ) ) is { } image )
                pose.Wrap = global::VfxEditor.Dalamud.TextureProvider.CreateFromRaw( RawImageSpecification.Rgba32( image.Width, image.Height ), image.Rgba );
        }
        catch( Exception ) { }
        return pose.Wrap;
    }

    /// <summary>Reads an 8-bit RGB or RGBA PNG (as this editor writes them, and most others).</summary>
    private static (int Width, int Height, byte[] Rgba)? ReadPng( byte[] file ) {
        if( file.Length < 33 || file[1] != 'P' || file[2] != 'N' || file[3] != 'G' ) return null;
        int width = 0, height = 0, channels = 0;
        using var packed = new MemoryStream();
        for( var at = 8; at + 8 <= file.Length; ) {
            var length = ( file[at] << 24 ) | ( file[at + 1] << 16 ) | ( file[at + 2] << 8 ) | file[at + 3];
            var type = System.Text.Encoding.ASCII.GetString( file, at + 4, 4 );
            var data = at + 8;
            if( type == "IHDR" ) {
                width = ( file[data] << 24 ) | ( file[data + 1] << 16 ) | ( file[data + 2] << 8 ) | file[data + 3];
                height = ( file[data + 4] << 24 ) | ( file[data + 5] << 16 ) | ( file[data + 6] << 8 ) | file[data + 7];
                if( file[data + 8] != 8 || file[data + 12] != 0 ) return null; // 8 bits, not interlaced
                channels = file[data + 9] switch { 6 => 4, 2 => 3, _ => 0 };
                if( channels == 0 ) return null;
            }
            else if( type == "IDAT" ) packed.Write( file, data, length );
            else if( type == "IEND" ) break;
            at = data + length + 4;
        }
        if( width <= 0 || height <= 0 || width > 4096 || height > 4096 ) return null;
        packed.Position = 0;
        using var inflate = new ZLibStream( packed, CompressionMode.Decompress );
        var stride = width * channels;
        var raw = new byte[( stride + 1 ) * height];
        inflate.ReadExactly( raw );
        var rows = new byte[stride * height];
        for( var y = 0; y < height; y++ ) {
            var filter = raw[y * ( stride + 1 )];
            for( var x = 0; x < stride; x++ ) {
                int a = x >= channels ? rows[y * stride + x - channels] : 0, b = y > 0 ? rows[( y - 1 ) * stride + x] : 0, c = x >= channels && y > 0 ? rows[( y - 1 ) * stride + x - channels] : 0;
                var value = raw[y * ( stride + 1 ) + 1 + x];
                rows[y * stride + x] = ( byte )( value + filter switch {
                    1 => a,
                    2 => b,
                    3 => ( a + b ) / 2,
                    4 => Paeth( a, b, c ),
                    _ => 0,
                } );
            }
        }
        if( channels == 4 ) return (width, height, rows);
        var rgba = new byte[width * height * 4];
        for( var i = 0; i < width * height; i++ ) (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = (rows[i * 3], rows[i * 3 + 1], rows[i * 3 + 2], 255);
        return (width, height, rgba);
    }

    private static int Paeth( int a, int b, int c ) {
        var p = a + b - c;
        int pa = Math.Abs( p - a ), pb = Math.Abs( p - b ), pc = Math.Abs( p - c );
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
