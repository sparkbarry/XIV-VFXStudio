using System.Numerics;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Hexa.NET.ImGui;
using VfxEditor.Formats.TextureFormat;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Looks at a .tex / .atex (from the game, a mod or a file on disk): fitted to the window, wheel to zoom about the mouse,
/// drag to move; one channel at a time; the pixel under the mouse; saved out as a PNG.
/// </summary>
internal sealed unsafe class TexViewer( nint owner ) {
    public const string Title = "贴图查看¦Texture###TexViewer";
    public bool IsOpen;
    private int Front;
    private string Path = "", Typed = "", Error = "";
    private TextureDataFile? Data;
    private IDalamudTextureWrap? Wrap;
    private int Channel; // 0 colour, 1 R, 2 G, 3 B, 4 A
    private bool Alpha = true, Checker = true;
    private float Zoom = 1;
    private Vector2 Pan;
    private bool Fit = true;
    private int Layer;

    private static readonly string[] Channels = ["RGB", "R", "G", "B", "A"];

    /// <summary>A game path (the mod's or Mare file's own first) or a file on disk.</summary>
    public void Open( string path, string? displayPath = null ) {
        IsOpen = true;
        Front = 3;
        Path = path.Trim();
        Typed = string.IsNullOrWhiteSpace( displayPath ) ? Path : displayPath.Trim();
        Error = "";
        Wrap?.Dispose();
        (Wrap, Data, Layer, Fit) = (null, null, 0, true);
        if( Path.Length == 0 ) return;
        try {
            var local = File.Exists( Path ) ? Path : EffectMod.Resolve( Path ) ?? GameOverlay.Resolve( Path );
            Data = local != null ? TextureDataFile.LoadFromLocal( local )
                : Dalamud.GameFileExists( Path ) ? Dalamud.DataManager.GetFile<TextureDataFile>( Path ) : throw new FileNotFoundException( Gui.T( $"找不到贴图：{Typed}¦Texture not found: {Typed}" ) );
            if( Data is not { ValidFormat: true } ) throw new InvalidDataException( Gui.T( "读不出这张贴图（格式不支持）¦This texture's format cannot be read" ) );
            Remake();
        }
        catch( Exception e ) {
            Data = null;
            Error = e.Message;
        }
    }

    /// <summary>The picture again, with the channel chosen.</summary>
    private void Remake() {
        Wrap?.Dispose();
        Wrap = null;
        if( Data == null ) return;
        var source = Data.Layers[Math.Clamp( Layer, 0, Data.Layers.Count - 1 )];
        int w = Data.Header.Width, h = Data.Header.Height;
        var pixels = new byte[w * h * 4];
        for( var i = 0; i < w * h; i++ ) {
            var o = i * 4;
            if( Channel == 0 ) {
                (pixels[o], pixels[o + 1], pixels[o + 2]) = (source[o], source[o + 1], source[o + 2]);
                pixels[o + 3] = Alpha ? source[o + 3] : ( byte )255;
            }
            else {
                var v = source[o + Channel - 1];
                (pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]) = (v, v, v, 255);
            }
        }
        Wrap = global::VfxEditor.Dalamud.TextureProvider.CreateFromRaw( RawImageSpecification.Rgba32( w, h ), pixels );
    }

    public void Draw() {
        if( !IsOpen ) return;
        var s = ImGuiHelpers.GlobalScale;
        if( Front > 0 ) { Front--; ImGui.SetNextWindowFocus(); }
        ImGui.SetNextWindowSize( new Vector2( 760, 720 ) * s, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            ImGui.SetNextItemWidth( -1 );
            if( Gui.InputTextWithHint( "##texpath", "贴图的游戏路径或文件路径（.tex / .atex），回车打开¦Game path or file of a .tex / .atex, then Enter", ref Typed, 512, ImGuiInputTextFlags.EnterReturnsTrue ) ) Open( Typed );
            if( Error.Length > 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, Error, Modern.Red );
            if( Data != null ) {
                Toolbar( s );
                Picture( s );
            }
        }
        ImGui.End();
    }

    private void Toolbar( float s ) {
        var h = Data!.Header;
        Modern.Chip( $"{h.Width}×{h.Height}", Modern.Grey, FontAwesomeIcon.Image );
        ImGui.SameLine();
        Modern.Chip( $"{h.Format}", Modern.Grey, FontAwesomeIcon.Cube );
        ImGui.SameLine();
        Modern.Chip( $"{h.MipLevelsCount} mip", Modern.Grey, FontAwesomeIcon.LayerGroup );
        // Channels, as buttons in a row
        for( var c = 0; c < Channels.Length; c++ ) {
            if( c > 0 ) ImGui.SameLine( 0, 2 * s );
            var colour = c switch { 1 => new Vector4( 0.75f, 0.25f, 0.25f, 1 ), 2 => new Vector4( 0.25f, 0.6f, 0.3f, 1 ), 3 => new Vector4( 0.25f, 0.4f, 0.8f, 1 ), 4 => Modern.Amber, _ => Modern.Blue };
            if( Modern.Primary( c == 0 ? FontAwesomeIcon.Palette : FontAwesomeIcon.Circle, Channels[c], Channel == c ? colour : Modern.Grey ) && Channel != c ) { Channel = c; Remake(); }
        }
        ImGui.SameLine( 0, 12 * s );
        if( Channel == 0 && Gui.Checkbox( "透明度¦Alpha", ref Alpha ) ) Remake();
        if( Channel == 0 ) ImGui.SameLine();
        Gui.Checkbox( "棋盘格¦Checker", ref Checker );
        if( Modern.Primary( FontAwesomeIcon.Expand, "适应窗口¦Fit", Fit ? Modern.Blue : Modern.Grey ) ) Fit = true;
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.Search, "1:1", !Fit && MathF.Abs( Zoom - 1 ) < 1e-3f ? Modern.Blue : Modern.Grey ) ) (Fit, Zoom, Pan) = (false, 1, Vector2.Zero);
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.FileExport, "导出 PNG…¦Save PNG…", Modern.Purple ) && NativeDialogs.SaveFile( owner, "PNG", "png", System.IO.Path.GetFileNameWithoutExtension( Path ) ) is { } output ) {
            try {
                var layer = Data.Layers[Math.Clamp( Layer, 0, Data.Layers.Count - 1 )];
                global::VfxEditor.Standalone.Core.SlotFxMod.Write( output, global::VfxEditor.Standalone.Preview.FrameCapture.EncodePng( Data.Header.Width, Data.Header.Height, layer ) );
                Toasts.Show( Gui.T( $"已导出 {System.IO.Path.GetFileName( output )}¦Saved {System.IO.Path.GetFileName( output )}" ) );
            }
            catch( Exception e ) { Error = e.Message; }
        }
    }

    private void Picture( float s ) {
        if( Wrap == null ) return;
        var area = ImGui.GetContentRegionAvail();
        area.Y -= ImGui.GetTextLineHeightWithSpacing();
        if( area.X < 20 || area.Y < 20 ) return;
        var corner = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton( "##texarea", area, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle );
        var hovered = ImGui.IsItemHovered();
        var size = new Vector2( Data!.Header.Width, Data.Header.Height );
        if( Fit ) (Zoom, Pan) = (MathF.Min( area.X / size.X, area.Y / size.Y ), Vector2.Zero);
        var io = ImGui.GetIO();
        if( hovered && io.MouseWheel != 0 ) {
            // About the mouse: the pixel under it stays under it
            var mouse = io.MousePos - ( corner + area / 2 + Pan );
            var next = Math.Clamp( Zoom * MathF.Pow( 1.2f, io.MouseWheel ), 0.02f, 64 );
            Pan -= mouse * ( next / Zoom - 1 );
            (Zoom, Fit) = (next, false);
        }
        if( ImGui.IsItemActive() && ( ImGui.IsMouseDragging( ImGuiMouseButton.Left ) || ImGui.IsMouseDragging( ImGuiMouseButton.Middle ) ) ) { Pan += io.MouseDelta; Fit = false; }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect( corner, corner + area, true );
        draw.AddRectFilled( corner, corner + area, 0xFF1A1A1C );
        var shown = size * Zoom;
        var at = corner + area / 2 + Pan - shown / 2;
        if( Checker ) {
            // Squares behind the picture, so see-through parts show
            var cell = 12 * s;
            var from = Vector2.Max( at, corner );
            var to = Vector2.Min( at + shown, corner + area );
            for( var y = from.Y; y < to.Y; y += cell )
                for( var x = from.X; x < to.X; x += cell ) {
                    var odd = ( ( int )( ( x - at.X ) / cell ) + ( int )( ( y - at.Y ) / cell ) ) % 2 == 1;
                    draw.AddRectFilled( new Vector2( x, y ), Vector2.Min( new Vector2( x + cell, y + cell ), to ), odd ? 0xFF505050u : 0xFF3A3A3Au );
                }
        }
        draw.AddImage( new ImTextureRef( null, new ImTextureID( ( nint )Wrap.Handle.Handle ) ), at, at + shown );
        draw.AddRect( at - Vector2.One, at + shown + Vector2.One, 0x60FFFFFF );
        draw.PopClipRect();

        // The pixel under the mouse
        var line = $"{Gui.T( "缩放¦Zoom" )} {Zoom * 100:0}%";
        if( hovered ) {
            var pixel = ( io.MousePos - at ) / Zoom;
            if( pixel.X >= 0 && pixel.Y >= 0 && pixel.X < size.X && pixel.Y < size.Y ) {
                int px = ( int )pixel.X, py = ( int )pixel.Y;
                var layer = Data.Layers[Math.Clamp( Layer, 0, Data.Layers.Count - 1 )];
                var o = ( py * Data.Header.Width + px ) * 4;
                line += $"   ({px}, {py})   R {layer[o]}  G {layer[o + 1]}  B {layer[o + 2]}  A {layer[o + 3]}";
            }
        }
        ImGui.PushStyleColor( ImGuiCol.Text, ImGui.GetStyle().Colors[( int )ImGuiCol.TextDisabled] );
        ImGui.TextUnformatted( line );
        ImGui.PopStyleColor();
    }
}
