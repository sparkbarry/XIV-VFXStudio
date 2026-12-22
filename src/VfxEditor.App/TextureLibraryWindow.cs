using System.Numerics;
using Hexa.NET.ImGui;
using SharpDX.Direct3D11;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The built-in material library: pick a generator, set it up, and use the texture in the effect.</summary>
internal sealed unsafe class TextureLibraryWindow( nint owner, Device device, EffectSelection selection ) {
    private static readonly int[] Sizes = [64, 128, 256, 512, 1024, 2048];

    public bool IsOpen;
    private readonly TextureMaker Maker = new( device );
    private readonly Dictionary<string, TextureMaker.Picture> Thumbs = [];
    private readonly TextureMaker.Picture Large = new( device, 512 );
    private TextureRecipe Recipe = TextureMaker.Start( TextureMaker.All[0] );
    private string Query = "", Note = "";
    private bool Animate;
    // Sprite sheets: keyed on the particles they are used on
    private bool AutoKey = true, Loop = true;
    private int FramesEach = 2, SheetColumns = 4, SheetRows = 4, SheetCount = 0;

    public void Draw() {
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 1080, 680 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( "素材库¦Material library###Materials", ref IsOpen, Gui.Apart( 0 ) ) ) {
            var scale = ImGuiHelpers.GlobalScale;
            ImGui.BeginChild( "##all", new Vector2( ImGui.GetContentRegionAvail().X * 0.42f, 0 ), ImGuiChildFlags.Borders );
            DrawAll( 76 * scale );
            ImGui.EndChild();
            ImGui.SameLine();
            ImGui.BeginChild( "##one" );
            DrawOne( scale );
            ImGui.EndChild();
        }
        ImGui.End();
    }

    private static void Image( TextureMaker.Picture picture, Vector2 size ) => ImGui.Image( new ImTextureRef( null, new ImTextureID( picture.View.NativePointer ) ), size );

    private void DrawAll( float side ) {
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##query", "搜索素材¦Search", ref Query, 64 );
        var budget = 3; // a few new ones each frame, so that opening the window does not stop the program
        foreach( var group in TextureMaker.All.Where( g => Query.Length == 0 || $"{g.Name} {g.Id}".Contains( Query, StringComparison.OrdinalIgnoreCase ) ).GroupBy( g => g.Group ) ) {
            Gui.SeparatorText( group.Key );
            var columns = Math.Max( 1, ( int )( ImGui.GetContentRegionAvail().X / ( side + ImGui.GetStyle().ItemSpacing.X ) ) );
            var i = 0;
            foreach( var generator in group ) {
                if( i++ % columns > 0 ) ImGui.SameLine();
                ImGui.PushID( generator.Id );
                ImGui.BeginGroup();
                var at = ImGui.GetCursorScreenPos();
                if( ImGui.InvisibleButton( "##pick", new Vector2( side, side + ImGui.GetTextLineHeight() ) ) ) {
                    var (size, tint) = (Recipe.Size, Recipe.Tint);
                    Recipe = TextureMaker.Start( generator );
                    (Recipe.Size, Recipe.Tint) = (size, tint);
                }
                var draw = ImGui.GetWindowDrawList();
                if( ImGui.IsItemVisible() ) {
                    if( !Thumbs.TryGetValue( generator.Id, out var thumb ) && budget > 0 ) {
                        thumb = new TextureMaker.Picture( device, 96 );
                        if( Maker.Draw( TextureMaker.Start( generator ), thumb, 1.4f, false ) ) { Thumbs[generator.Id] = thumb; budget--; }
                        else { thumb.Dispose(); thumb = null; }
                    }
                    if( thumb != null ) draw.AddImage( new ImTextureRef( null, new ImTextureID( thumb.View.NativePointer ) ), at, at + new Vector2( side ) );
                    else draw.AddRectFilled( at, at + new Vector2( side ), 0xFF202020 );
                    if( Recipe.Type == generator.Id ) draw.AddRect( at, at + new Vector2( side ), 0xFF2C9CFF, 0, 0, 3 );
                    else if( ImGui.IsItemHovered() ) draw.AddRect( at, at + new Vector2( side ), 0xFFFFFFFF );
                    draw.AddText( at + new Vector2( 0, side ), 0xFFCCCCCC, Gui.T( generator.Name ) );
                }
                ImGui.EndGroup();
                ImGui.PopID();
            }
        }
    }

    private void DrawOne( float scale ) {
        var generator = TextureMaker.All.First( g => g.Id == Recipe.Type );
        if( Animate ) Recipe.Time += ImGui.GetIO().DeltaTime;
        var ready = Maker.Draw( Recipe, Large, Recipe.Time, false );
        var narrow = ImGui.GetContentRegionAvail().X < 500 * scale; // in a dock
        var side = MathF.Min( 330 * scale, ImGui.GetContentRegionAvail().X );
        if( ready ) Image( Large, new Vector2( side ) ); else ImGui.Dummy( new Vector2( side ) );
        if( !narrow ) ImGui.SameLine();
        ImGui.BeginGroup();
        Gui.TextUnformatted( generator.Name );
        var chosen = selection.Nodes.OfType<AvfxParticle>().ToList();
        ImGui.BeginDisabled( selection.File == null );
        if( Gui.Button( chosen.Count > 0 ? $"用到选中的 {chosen.Count} 个粒子¦Use on {chosen.Count} selected particles" : "加进特效的贴图¦Add to the effect's textures" ) ) Use( chosen );
        ImGui.EndDisabled();
        if( selection.File == null ) Gui.TextDisabled( "先打开一个特效¦Open an effect first" );
        if( Gui.Button( "保存为 PNG…¦Save as PNG…" ) && NativeDialogs.SaveFile( owner, "PNG", "png", generator.Id ) is { } path ) {
            try {
                File.WriteAllBytes( path, Maker.Png( Recipe ) );
                Note = $"已保存: {path}¦Saved: {path}";
            }
            catch( Exception e ) { Note = $"没能保存：{e.Message}¦Could not save: {e.Message}"; }
        }
        if( Gui.Button( "恢复默认¦Reset" ) ) Recipe = TextureMaker.Start( generator );
        ImGui.SetNextItemWidth( 100 * scale );
        if( Gui.BeginCombo( "分辨率¦Resolution", Recipe.Size.ToString() ) ) {
            foreach( var size in Sizes ) if( ImGui.Selectable( size.ToString(), size == Recipe.Size ) ) Recipe.Size = size;
            ImGui.EndCombo();
        }
        Gui.Checkbox( "黑色变透明¦Black is transparent", ref Recipe.Alpha );
        if( Note.Length > 0 ) Gui.TextWrapped( Note );
        ImGui.EndGroup();

        ImGui.PushItemWidth( -130 * scale );
        Gui.ColorEdit3( "染色¦Tint", ref Recipe.Tint, ImGuiColorEditFlags.Float );
        ImGui.DragFloat( Gui.Label( "时间¦Time" ), ref Recipe.Time, 0.01f, 0f, 1000f, "%.2f" );
        ImGui.SameLine();
        Gui.Checkbox( "动¦Play", ref Animate );
        foreach( var setting in generator.Settings ) {
            var value = Recipe.Values.GetValueOrDefault( setting.Key, setting.Value );
            if( Gui.SliderFloat( $"{setting.Zh}¦{setting.En}##{setting.Key}", ref value, setting.Min, setting.Max, setting.Step >= 1 ? "%.0f" : "%.3f" ) ) Recipe.Values[setting.Key] = setting.Step >= 1 ? MathF.Round( value ) : value;
        }
        if( Gui.CollapsingHeader( "处理¦After" ) ) {
            Gui.Checkbox( "绕成圆形¦Bend into a circle", ref Recipe.Polar );
            Gui.Checkbox( "无缝平铺¦Seamless", ref Recipe.Tiling );
            if( Recipe.Tiling ) Gui.SliderFloat( "接缝形状¦Seam shape", ref Recipe.RadialMask, 0, 1, "%.2f" );
            Gui.Checkbox( "卡通分层¦Toon", ref Recipe.Toon );
            if( Recipe.Toon ) {
                Gui.SliderFloat( "暗部界线¦Dark from", ref Recipe.ToonDark, 0, 1, "%.2f" );
                Gui.SliderFloat( "亮部界线¦Light from", ref Recipe.ToonLight, 0, 1, "%.2f" );
            }
            Gui.Checkbox( "转成法线贴图¦Normal map", ref Recipe.Normal );
            if( Recipe.Normal ) Gui.SliderFloat( "凹凸强度¦Height", ref Recipe.HeightScale, 0, 10, "%.1f" );
            ImGui.DragFloat3( Gui.Label( "暗部颜色¦Shadows" ), ref Recipe.Shadows, 0.01f, -1f, 1f );
            ImGui.DragFloat3( Gui.Label( "中间颜色¦Midtones" ), ref Recipe.Midtones, 0.01f, -1f, 1f );
            ImGui.DragFloat3( Gui.Label( "亮部颜色¦Highlights" ), ref Recipe.Highlights, 0.01f, -1f, 1f );
        }
        if( Gui.CollapsingHeader( "序列帧¦Frames" ) ) {
            ImGui.SliderInt( Gui.Label( "每行帧数¦Frames a row" ), ref Recipe.Columns, 1, 16 );
            ImGui.DragFloat( Gui.Label( "帧间隔（秒）¦Seconds apart" ), ref Recipe.Step, 0.005f, 0.001f, 10f, "%.3f" );
            Gui.TextDisabled( Recipe.Columns < 2 ? "设成 2 以上，导出为一张多帧贴图¦2 or more makes a sheet of frames" : $"共 {Recipe.Columns * Recipe.Columns} 帧，从上面的时间开始¦{Recipe.Columns * Recipe.Columns} frames from the time above" );
            Gui.Checkbox( "用到粒子上时自动 K 帧¦Key the frames on the particles it is used on", ref AutoKey );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "设置粒子的 UV：缩放到一格，滚动按“阶梯”关键帧逐格跳¦Sets the particle's UV: scaled to one cell, scrolled cell by cell with step keys" );
            ImGui.SliderInt( Gui.Label( "每格停留（帧）¦Frames each cell" ), ref FramesEach, 1, 30 );
            Gui.Checkbox( "循环到粒子寿命结束¦Loop until the particle's life ends", ref Loop );
            ImGui.Separator();
            Gui.TextDisabled( "已有的序列帧贴图（例如自己导入的图）：¦A sheet the particles already show (e.g. an imported image):" );
            ImGui.SliderInt( Gui.Label( "列¦Columns" ), ref SheetColumns, 1, 16 );
            ImGui.SliderInt( Gui.Label( "行¦Rows" ), ref SheetRows, 1, 16 );
            ImGui.SliderInt( Gui.Label( "帧数（0 = 全部）¦Frames (0 = all)" ), ref SheetCount, 0, SheetColumns * SheetRows );
            var particles = selection.Nodes.OfType<AvfxParticle>().ToList();
            ImGui.BeginDisabled( selection.File == null || particles.Count == 0 );
            if( Gui.Button( $"给选中的 {particles.Count} 个粒子 K 序列帧¦Key the sheet on {particles.Count} selected particles" ) ) Key( particles, SheetColumns, SheetRows, SheetCount );
            ImGui.EndDisabled();
        }
        ImGui.PopItemWidth();
    }

    private void Key( List<AvfxParticle> particles, int columns, int rows, int count ) {
        try {
            if( new EffectBatch( selection.File!, particles ).Flipbook( columns, rows, count, FramesEach, Loop ) ) Note = $"已给 {particles.Count} 个粒子 K 了序列帧¦Keyed the sheet on {particles.Count} particles";
            selection.Touch();
        }
        catch( Exception e ) { Note = e.Message; }
    }

    private void Use( List<AvfxParticle> particles ) {
        try {
            var texture = EditorSession.UseImage( selection.File!, Maker.Png( Recipe ), Recipe.Type, particles );
            if( Recipe.Columns > 1 && AutoKey && particles.Count > 0 ) {
                Key( particles, Recipe.Columns, Recipe.Columns, 0 );
                Note = $"已加入贴图 {texture.GetIdx()}，并给 {particles.Count} 个粒子 K 了 {Recipe.Columns * Recipe.Columns} 帧¦Added texture {texture.GetIdx()} and keyed {Recipe.Columns * Recipe.Columns} frames on {particles.Count} particles";
                return;
            }
            selection.Touch();
            Note = $"已加入贴图 {texture.GetIdx()}，导出模组时会带上¦Added as texture {texture.GetIdx()}; exported with the mod";
        }
        catch( Exception e ) { Note = e.Message; }
    }
}
