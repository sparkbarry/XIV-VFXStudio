using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Under the outline: what can be dragged into the effect. Each kind is a page; add one to <see cref="Pages"/> and, if it is
/// dragged, to <see cref="EffectDrops.Kinds"/>.
/// </summary>
internal sealed class EffectShelf {
    public const string Title = "预设和模板¦Presets & templates###EffectShelf";
    public bool IsOpen;

    public sealed record Page( string Name, Action Draw );
    public readonly List<Page> Pages = [];
    private string Chosen = "";

    private readonly HostUi Ui;
    private List<EffectTemplates.Template>? Templates;
    private EffectTemplates.Template? Dragged;
    private string Words = "";

    public readonly MyPresets Mine;

    public EffectShelf( HostUi ui, PresetsWindow motions, MyPresets mine ) {
        (Ui, Mine) = (ui, mine);
        Pages.Add( new( MyPresets.Title, mine.Draw ) );
        Pages.Add( new( "动效¦Motions", motions.Body ) );
        Pages.Add( new( "模板¦Templates", DrawTemplates ) );
        EffectDrops.Kinds.Add( new( "EffectPreset", true, ( file, nodes ) => { if( file != null && PresetsWindow.Dragging is { } preset ) motions.Use( preset, file, nodes ); } ) );
        EffectDrops.Kinds.Add( new( "EffectTemplate", false, ( _, _ ) => { if( Dragged is { } template ) Make( template ); } ) );
    }

    public void Choose( string page ) => Chosen = page;

    public void Draw() {
        Mine.DrawDialogs();
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 420, 420 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            var s = ImGuiHelpers.GlobalScale;
            var page = Pages.FirstOrDefault( p => p.Name == Chosen ) ?? Pages[0];
            foreach( var p in Pages ) {
                if( p != Pages[0] ) ImGui.SameLine( 0, 6 * s );
                if( Modern.ChipButton( $"##{p.Name}", p.Name, p == page ? Modern.Blue : Modern.Grey ) ) Chosen = p.Name;
            }
            ImGui.Dummy( new Vector2( 0, 1 * s ) );
            if( ImGui.BeginChild( page.Name ) ) page.Draw();
            ImGui.EndChild();
        }
        ImGui.End();
    }

    private void Make( EffectTemplates.Template template ) {
        var made = Ui.MakeTemplate( template.Id, new( template.Main, template.Accent ), null );
        if( made["ok"]?.GetValue<bool>() != true ) Toasts.Show( made["error"]?["message"]?.ToString() ?? "生成失败¦Failed", true );
    }

    private void DrawTemplates() {
        if( Templates == null ) {
            try { Templates = EffectTemplates.All(); }
            catch( Exception e ) { Dalamud.Error( e, "Effect templates" ); Templates = []; }
        }
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##find", "搜索模板¦Search templates", ref Words, 64 );
        if( !Ui.HasGameInstall ) Modern.Hint( "用模板生成特效要读取游戏文件，请先在“界面 > 设置游戏目录”里选择游戏¦Making an effect reads game files: choose the game folder in View > Game Folder first" );
        var s = ImGuiHelpers.GlobalScale;
        var gap = 6 * s;
        var room = ImGui.GetContentRegionAvail().X;
        var columns = Math.Clamp( ( int )( ( room + gap ) / ( 130 * s ) ), 1, 6 );
        var cell = MathF.Floor( ( room - gap * ( columns - 1 ) ) / columns );
        var picture = new Vector2( cell, cell * 0.6f );
        var card = picture + new Vector2( 0, ImGui.GetTextLineHeight() + 8 * s );
        var column = 0;
        foreach( var t in Templates.Where( t => Words.Trim().Length == 0 || $"{t.Title} {t.Use}".Contains( Words.Trim(), StringComparison.OrdinalIgnoreCase ) ) ) {
            if( column++ % columns != 0 ) ImGui.SameLine( 0, gap );
            var at = ImGui.GetCursorScreenPos();
            if( ImGui.InvisibleButton( $"##{t.Id}", card ) ) Ui.OpenTemplates( t.Id );
            var hovered = ImGui.IsItemHovered();
            if( Ui.HasGameInstall && ImGui.BeginDragDropSource() ) {
                Dragged = t;
                unsafe { ImGui.SetDragDropPayload( "EffectTemplate", null, 0 ); }
                Gui.TextUnformatted( Gui.T( t.Title ) );
                Gui.TextDisabled( "放到大纲或预览里，生成一个新特效¦Drop on the outline or the preview to make a new effect" );
                ImGui.EndDragDropSource();
            }
            else if( hovered ) Gui.SetTooltip( Gui.T( t.Help ) + "\n" + Gui.T( "点击选颜色和大小，拖进预览直接生成¦Click to choose colours and size, or drag into the preview to make it at once" ) );
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled( at, at + card, hovered ? 0xFF2D2E32u : 0xFF232325u, 5 * s );
            if( Dalamud.TextureProvider?.GetFromFile( t.Picture )?.GetWrapOrDefault() is { } wrap && wrap.Handle.Handle != 0 )
                unsafe { draw.AddImageRounded( new ImTextureRef( null, wrap.Handle ), at, at + picture, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 5 * s, ImDrawFlags.RoundCornersTop ); }
            draw.AddText( at + new Vector2( 6 * s, picture.Y + 4 * s ), 0xFFE2E2E2, global::VfxEditor.Standalone.Editor.Pages.Fit( Gui.T( t.Title ), cell - 12 * s ) );
        }
    }
}
