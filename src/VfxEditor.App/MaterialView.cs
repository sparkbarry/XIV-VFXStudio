using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Ties the material editor to the preview: the colour row chosen (or under the mouse) is marked on the model, a click on the model
/// chooses its row, and the preview can wear dyes and other skin and eye colours. Nothing here changes a file.
/// </summary>
internal sealed class MaterialView( PreviewRenderer renderer ) {
    /// <summary>Marks what is chosen; switched off, the model keeps its plain look.</summary>
    public bool On = true;
    /// <summary>Opens a material found under the mouse: a game path or a file on disk.</summary>
    public Action<string> Open = _ => { };
    /// <summary>The dyes or colours changed: models take their materials anew.</summary>
    public Action Changed = () => { };

    private string Note = "";
    private double EditedAt = -10;
    private int SeenStamp = -1;
    private (string File, int Row, int Until)? Wanted; // a row to go to once its material is open
    private (int Stamp, MtrlFile? File, RowMap? Map) Rows;
    private (int Stamp, string Texture, CharacterModel? Model, List<string> Materials) Textured = (-1, "", null, []);

    private static (MtrlFile File, string Path)? Shown() {
        var doc = Plugin.MtrlManager?.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
        if( doc?.File == null ) return null;
        var summary = doc.AutomationSummary();
        return (doc.File, summary["replace"]?.ToString() is { Length: > 0 } replace ? replace : summary["source"]?.ToString() ?? "");
    }

    private static string FileName( string path ) => Path.GetFileName( path.Replace( '\\', '/' ) );

    private RowMap? RowsOf( MtrlFile file, int stamp ) {
        if( Rows.File != file || Rows.Stamp != stamp ) Rows = (stamp, file, MdlMaterials.RowsOf( file.ToBytes() ));
        return Rows.Map;
    }

    private static bool IsUsed( RowMap map, int row ) => map.Share( row ) >= 0.00002; // a stray pixel is not a use

    /// <summary>Works out what to mark in the picture about to be drawn.</summary>
    /// <param name="stamp">Goes up with every change to an open material.</param>
    public void Update( SceneProp? shown, int stamp ) {
        renderer.Marked = null;
        Note = "";
        if( stamp != SeenStamp ) {
            if( SeenStamp >= 0 ) EditedAt = ImGui.GetTime();
            SeenStamp = stamp;
        }
        if( shown == null || Shown() is not { } open ) return;
        if( Wanted is { } wanted ) {
            if( ImGui.GetFrameCount() > wanted.Until ) Wanted = null;
            else if( FileName( open.Path ).Equals( wanted.File, StringComparison.OrdinalIgnoreCase ) ) { Choose( open.File, wanted.Row ); Wanted = null; }
        }
        var table = open.File.ColourRows > 0 ? open.File.ColourTable : null;
        var map = table == null ? null : RowsOf( open.File, stamp );
        if( table != null ) table.Used = map == null ? null : row => IsUsed( map, row );
        if( !On ) return;
        var materials = shown.Model.Parts.Select( p => p.Material );
        MaterialMark? mark = null;
        if( open.File.ShownTexture is { Length: > 0 } texture ) {
            if( Textured.Texture != texture || Textured.Stamp != stamp || Textured.Model != shown.Model )
                Textured = (stamp, texture, shown.Model, [.. materials.Distinct().Where( m => MdlMaterials.Find( m, shown.Source ) is { } found && MdlMaterials.Textures( found.Data ).Contains( texture, StringComparer.OrdinalIgnoreCase ) )]);
            if( Textured.Materials.Count < materials.Distinct().Count() ) mark = new( Textured.Materials ); // all of them: nothing to tell apart
        }
        if( mark == null && table != null && ImGui.GetFrameCount() - table.SeenAt <= 1 ) {
            var row = table.HoveredRow >= 0 ? table.HoveredRow : table.ChosenRow;
            if( row < 0 ) return;
            if( map == null ) Note = "这个材质分不出行：没有 id 贴图，法线贴图里也没有行号¦This material does not say where its rows go: no id texture, and no row numbers in a normal map";
            else if( !IsUsed( map, row ) ) Note = $"第 #{row} 行没有用在这个材质的贴图上¦Row #{row} is not used by this material's textures";
            else mark = new( MdlMaterials.Named( materials, open.Path ), map, row );
        }
        // Out of the way while a colour is being dragged, and a moment after
        var dragging = ImGui.IsMouseDragging( ImGuiMouseButton.Left, 2 ) && ImGui.IsAnyItemActive() && !OverPicture;
        if( !dragging && ImGui.GetTime() - EditedAt > 0.8 ) renderer.Marked = mark;
    }
    private bool OverPicture;

    private static void Choose( MtrlFile file, int row ) { if( file.ColourTable?.RowAt( row ) is { } target ) Reveal.Show( target ); }

    /// <summary>The mouse over the picture: a click, not a drag, goes to the row that colours what is under it.</summary>
    public void Mouse( SceneProp? shown, Vector2 corner, Vector2 size, bool hovered ) {
        OverPicture = ImGui.IsItemActive();
        if( shown == null || !hovered || !ImGui.IsMouseReleased( ImGuiMouseButton.Left ) || Vector2.Distance( ImGui.GetIO().MouseClickedPos[0], ImGui.GetMousePos() ) >= 4 ) return;
        if( renderer.MaterialAt( ( ImGui.GetMousePos() - corner ) / size ) is not { Material: { Length: > 0 } material } seen || seen.Model != shown.Model ) return;
        if( Shown() is { } open && MdlMaterials.Named( shown.Model.Parts.Select( p => p.Material ), open.Path ).Contains( material, StringComparer.OrdinalIgnoreCase ) ) {
            if( RowsOf( open.File, SeenStamp ) is { } map ) Choose( open.File, map.RowAt( seen.Uv ) );
            else Playback.Say( "这个材质分不出行¦This material does not say where its rows go" );
            return;
        }
        // Another material of the same model: open it first
        if( MdlMaterials.Find( material, shown.Source ) is not { } found ) { Playback.Say( $"找不到材质 {FileName( material )}¦Material not found: {FileName( material )}" ); return; }
        if( MdlMaterials.ModelForMaterial( found.Path ) == null ) { Playback.Say( $"这里是 {FileName( material )}，不属于这件装备¦This is {FileName( material )}, not part of this piece of gear" ); return; }
        if( MdlMaterials.RowsOf( found.Data ) is { } rows ) Wanted = (FileName( found.Path ), rows.RowAt( seen.Uv ), ImGui.GetFrameCount() + 120);
        Open( found.Path );
    }

    /// <summary>What there is to say about the row chosen, under the preview's own note; "" for nothing.</summary>
    public string Say( bool material ) => Note.Length > 0 ? Gui.T( Note ) : material ? Gui.T( "点模型上的一处，会选中它用的颜色行¦Click the model to choose the colour row it uses there" ) : "";

    // ===== Dyes, skin and eyes =====

    /// <summary>The two controls on the preview's bar.</summary>
    public void DrawButtons() {
        Gui.Toggle( FontAwesomeIcon.Highlighter, "高亮选中的颜色行（J）¦Mark the chosen colour row (J)", ref On );
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.Tint, "染色、肤色、瞳色：只影响预览¦Dyes, skin and eyes: in the preview only", PreviewDyes.Any || CharacterLook.Skin != null || CharacterLook.Eyes != null ) ) Gui.OpenPopup( "##dyes" );
        if( !ImGui.BeginPopup( "##dyes" ) ) return;
        Draw();
        ImGui.EndPopup();
    }

    private string Search = "";

    private void Draw() {
        var stains = Plugin.MtrlManager?.Stains ?? [];
        if( stains.Count == 0 ) Gui.TextDisabled( "找到游戏后才能选染剂¦Dyes can be chosen once the game is found" );
        else for( var slot = 0; slot < 2; slot++ ) {
            var now = stains.FirstOrDefault( s => s.Id == PreviewDyes.Stains[slot] );
            Swatch( now?.Color, slot );
            ImGui.SetNextItemWidth( 200 * ImGuiHelpers.GlobalScale );
            if( !Gui.BeginCombo( $"染色 {slot + 1}¦Dye {slot + 1}", now?.Name ?? "不染¦None" ) ) continue;
            if( ImGui.IsWindowAppearing() ) Search = "";
            ImGui.SetNextItemWidth( -1 );
            Gui.InputTextWithHint( "##find", "搜索¦Search", ref Search, 64 );
            if( Gui.Selectable( "不染¦None", now == null ) ) Dye( slot, 0 );
            foreach( var stain in stains.Where( s => s.Id != 0 && s.Name.Contains( Search, StringComparison.OrdinalIgnoreCase ) ) ) {
                Swatch( stain.Color, ( int )stain.Id );
                if( ImGui.Selectable( $"{stain.Name}##{stain.Id}", stain == now ) ) Dye( slot, ( int )stain.Id );
            }
            ImGui.EndCombo();
        }
        ImGui.Separator();
        Tint( "肤色¦Skin", ref CharacterLook.Skin, CharacterLook.Current.OwnSkin );
        Tint( "瞳色¦Eyes", ref CharacterLook.Eyes, CharacterLook.Current.OwnEyes );
        Gui.TextDisabled( "只影响预览，不写进文件¦In the preview only; no file changes" );
    }

    private static void Swatch( Vector3? colour, int id ) {
        ImGui.ColorButton( $"##swatch{id}", new Vector4( colour ?? Vector3.Zero, colour == null ? 0.2f : 1 ), ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoPicker | ImGuiColorEditFlags.NoDragDrop, new Vector2( ImGui.GetTextLineHeight() ) );
        ImGui.SameLine();
    }

    private void Dye( int slot, int stain ) {
        PreviewDyes.Stains[slot] = stain;
        Changed();
    }

    /// <summary>As in the texture, the character's own, or a colour picked.</summary>
    private void Tint( string name, ref Vector3? colour, Vector3? own ) {
        ImGui.PushID( name );
        var on = colour != null;
        if( Gui.Checkbox( name, ref on ) ) { colour = on ? own ?? new Vector3( 0.85f, 0.68f, 0.58f ) : null; Changed(); }
        if( colour is { } value ) {
            ImGui.SameLine();
            if( ImGui.ColorEdit3( "##colour", ref value, ImGuiColorEditFlags.NoInputs ) ) colour = value;
            if( ImGui.IsItemDeactivatedAfterEdit() ) Changed();
            if( own is { } its ) {
                ImGui.SameLine();
                if( Gui.SmallButton( "用角色的¦The character's" ) ) { colour = its; Changed(); }
            }
        }
        ImGui.PopID();
    }
}
