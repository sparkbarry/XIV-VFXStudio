using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Animation layers, as Maya's layer editor: a stack, the lowest first, each added on top of, in place of, or
/// scaling what is below it, by its weight; mute and solo per layer. Keys go into the highlighted layer.
/// </summary>
internal sealed partial class PoseWindow {
    private static readonly string[] ModeNames = [
        "叠加¦Add", "覆盖¦Override", "放大动作¦Scale motion",
    ];
    private static readonly string[] ModeTips = [
        "这一层的改动加在下面各层之上（权重 50% 就加一半）¦This layer's changes go on top of the layers below (at 50% weight, half of them)",
        "这一层改过的骨骼，用它自己的改动取代下面各层对这些骨骼的改动；权重 50% 就各占一半¦For the bones this layer changes, its own change replaces what the layers below did; at 50% weight, half each",
        "不用关键帧：把下面算出来的整个动作放大或缩小（以静止姿势为准），就是原来动作编辑里的幅度层¦No keys: makes the whole motion so far bigger or smaller (from the rest pose), as the amplitude layer in the animation editor",
    ];
    private int RenamingLayer = -1;
    /// <summary>A card to open and scroll to once (command line).</summary>
    public string? ShowCard;
    private string LayerName = "";

    private void LayersCard( Standalone.Core.HavokSkeleton skeleton ) {
        if( ShowCard == "layers" ) ImGui.SetNextItemOpen( true );
        var open = ImGui.CollapsingHeader( $"{FontAwesomeIcon.LayerGroup.ToIconString()}  {Gui.T( "动作层¦Animation layers" )}###layers", ImGuiTreeNodeFlags.DefaultOpen );
        if( ShowCard == "layers" ) { ImGui.SetScrollHereY( 0 ); ShowCard = null; }
        if( !open ) return;
        var s = ImGuiHelpers.GlobalScale;
        var layers = PoseLayer.Layers;

        if( Modern.Primary( FontAwesomeIcon.Plus, "新建层¦New layer", Modern.Blue ) ) {
            PoseLayer.Remember();
            PoseLayer.AddLayer( Gui.T( $"层 {layers.Count + 1}¦Layer {layers.Count + 1}" ) );
            Changed();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在当前层上面加一个空层，之后的关键帧打在新层里¦A new empty layer above the chosen one; keys from now on go into it" );
        Modern.Flow( "复制当前层¦Copy this layer", true );
        if( Modern.Secondary( FontAwesomeIcon.Copy, "复制当前层¦Copy this layer" ) ) {
            PoseLayer.Remember();
            PoseLayer.AddLayer( $"{Gui.T( layers[PoseLayer.Active].Name )} {Gui.T( "副本¦copy" )}", copy: true );
            Changed();
        }
        Modern.Flow( "合并到下一层¦Merge down", true );
        if( Modern.Secondary( FontAwesomeIcon.CompressArrowsAlt, "合并到下一层¦Merge down", PoseLayer.Active > 0 && PoseLayer.CanMergeDown ) ) {
            PoseLayer.Remember();
            var keys = PoseLayer.MergeDown( skeleton, Playback.Host?.Length ?? 0 );
            Say( $"已合并，下一层现在有 {keys} 个关键帧¦Merged; the layer below now has {keys} keys" );
            Changed();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把当前层烘焙进它下面那一层（每帧算出合起来的结果再打关键帧），然后删掉当前层¦Bakes this layer into the one below it (the two together, keyed at every frame), then removes it" );
        Modern.Flow( "烘焙物理摆动…¦Bake physics sway…", true );
        BakeButton( preview );

        ImGui.Spacing();
        var rowHeight = ImGui.GetFrameHeight() + 6 * s;
        // Top of the stack first, as Maya lists them
        for( var n = layers.Count - 1; n >= 0; n-- ) LayerRow( n, rowHeight );

        // The chosen layer's settings
        var layer = layers[PoseLayer.Active];
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "混合方式¦Blend" );
        ImGui.SameLine();
        ImGui.SetNextItemWidth( Math.Min( 150 * s, ImGui.GetContentRegionAvail().X ) );
        var mode = ( int )layer.Mode;
        if( ImGui.BeginCombo( "##blend", Gui.T( ModeNames[mode] ) ) ) {
            for( var m = 0; m < ModeNames.Length; m++ ) {
                if( ImGui.Selectable( Gui.T( ModeNames[m] ), m == mode ) && m != mode ) {
                    PoseLayer.Remember();
                    layer.Mode = ( PoseLayer.Blend )m;
                    PoseLayer.LayersChanged();
                    Changed();
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( ModeTips[m] );
            }
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( ModeTips[mode] );
        if( layer.Mode == PoseLayer.Blend.Scale ) {
            ImGui.SetNextItemWidth( Math.Min( 200 * s, ImGui.GetContentRegionAvail().X - 60 * s ) );
            var amount = layer.Amount;
            if( ImGui.SliderFloat( Gui.T( "倍数¦Amount" ), ref amount, 0, 3, "%.2fx" ) ) { layer.Amount = amount; PoseLayer.LayersChanged(); Changed(); }
            if( ImGui.IsItemActivated() ) PoseLayer.Remember();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "1 不变，2 动作幅度加倍，0 停在静止姿势¦1 leaves it, 2 doubles the motion, 0 holds the rest pose" );
            var only = layer.Only.Count == 0 ? Gui.T( "全部骨骼¦Every bone" ) : string.Join( ", ", layer.Only );
            ImGui.AlignTextToFramePadding();
            Gui.TextDisabled( "范围¦Bones" );
            ImGui.SameLine();
            Modern.Hint( only );
            if( Gui.SmallButton( "用选中的骨骼¦Use the chosen bones" ) ) {
                PoseLayer.Remember();
                layer.Only = [.. Chosen];
                PoseLayer.LayersChanged();
                Changed();
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "只放大选中的骨骼和它们下面的骨骼；没选骨骼就是全部¦Scale only the chosen bones and those under them; none chosen: every bone" );
            if( layer.Only.Count > 0 ) {
                ImGui.SameLine();
                if( Gui.SmallButton( "全部骨骼¦Every bone" ) ) { PoseLayer.Remember(); layer.Only = []; PoseLayer.LayersChanged(); Changed(); }
            }
        }
        else Modern.Hint( layer.Bones.Count == 0
            ? "这一层还没有关键帧：选中它后再改骨骼，改动就记在这一层¦No keys on this layer yet: with it chosen, changes to bones are keyed here"
            : $"这一层改了 {layer.Bones.Count} 根骨骼；时间轴只显示当前层的关键帧¦This layer changes {layer.Bones.Count} bones; the timeline shows the chosen layer's keys" );
    }

    private void LayerRow( int n, float rowHeight ) {
        var s = ImGuiHelpers.GlobalScale;
        var layer = PoseLayer.Layers[n];
        var active = n == PoseLayer.Active;
        var soloing = PoseLayer.Layers.Any( l => l.Solo );
        var heard = soloing ? layer.Solo : !layer.Mute;
        ImGui.PushID( $"layer{n}" );
        var corner = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( corner, corner + new Vector2( width, rowHeight - 2 * s ), active ? 0x50D08040u : 0x30FFFFFFu & 0x18FFFFFF, 5 * s );
        if( active ) draw.AddRectFilled( corner, corner + new Vector2( 3 * s, rowHeight - 2 * s ), 0xFFF0A050, 2 * s );
        ImGui.SetCursorScreenPos( corner + new Vector2( 6 * s, 3 * s ) );

        // Mute and solo, as Maya's M and S
        if( Toggle( "M", layer.Mute, Modern.Amber, "静音：这一层不起作用¦Mute: this layer does nothing" ) ) { PoseLayer.Remember(); layer.Mute = !layer.Mute; PoseLayer.LayersChanged(); Changed(); }
        ImGui.SameLine( 0, 2 * s );
        if( Toggle( "S", layer.Solo, Modern.Green, "独奏：只播放独奏的层¦Solo: only soloed layers play" ) ) { PoseLayer.Remember(); layer.Solo = !layer.Solo; PoseLayer.LayersChanged(); Changed(); }
        ImGui.SameLine();

        // Name: click to choose, double click to rename
        var buttons = 3 * ( ImGui.GetFrameHeight() + 10 * s ) + 70 * s + ImGui.GetStyle().ItemSpacing.X + 8 * s;
        var nameWidth = Math.Max( 40 * s, ImGui.GetContentRegionAvail().X - buttons );
        if( RenamingLayer == n ) {
            ImGui.SetNextItemWidth( nameWidth );
            ImGui.SetKeyboardFocusHere();
            if( ImGui.InputText( "##name", ref LayerName, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll ) || ImGui.IsItemDeactivated() ) {
                if( LayerName.Trim().Length > 0 ) { PoseLayer.Remember(); layer.Name = LayerName.Trim(); PoseLayer.LayersChanged(); }
                RenamingLayer = -1;
            }
        }
        else {
            var label = $"{Gui.T( layer.Name )}{( layer.Mode == PoseLayer.Blend.Override ? Gui.T( "  · 覆盖¦  · override" ) : layer.Mode == PoseLayer.Blend.Scale ? $"  · ×{layer.Amount:0.##}" : "" )}";
            ImGui.PushStyleColor( ImGuiCol.Text, heard ? ImGui.GetColorU32( ImGuiCol.Text ) : ImGui.GetColorU32( ImGuiCol.TextDisabled ) );
            if( ImGui.Selectable( $"{label}##pick", active, ImGuiSelectableFlags.AllowDoubleClick, new Vector2( nameWidth, ImGui.GetFrameHeight() ) ) ) {
                if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) { RenamingLayer = n; LayerName = Gui.T( layer.Name ); }
                else if( !active ) { PoseLayer.Choose( n ); Changed(); }
            }
            ImGui.PopStyleColor();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{Gui.T( "单击：在这一层打关键帧；双击改名¦Click: key into this layer; double click to rename" )}\n{Gui.T( ModeTips[( int )layer.Mode] )}" );
        }

        // Weight
        ImGui.SameLine();
        ImGui.SetNextItemWidth( 70 * s );
        var weight = layer.Weight * 100;
        if( ImGui.DragFloat( "##weight", ref weight, 1, 0, 100, "%.0f%%" ) ) { layer.Weight = Math.Clamp( weight / 100, 0, 1 ); PoseLayer.LayersChanged(); Changed(); }
        if( ImGui.IsItemActivated() ) PoseLayer.Remember();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "权重：这一层起多大作用（拖动或双击输入）¦Weight: how much this layer counts (drag, or double click to type)" );

        // Order and delete
        ImGui.SameLine( 0, 2 * s );
        ImGui.BeginDisabled( n == PoseLayer.Layers.Count - 1 );
        if( Modern.Icon( FontAwesomeIcon.ArrowUp, "上移¦Move up", "up" ) ) { PoseLayer.Remember(); PoseLayer.MoveLayer( n, 1 ); Changed(); }
        ImGui.EndDisabled();
        ImGui.SameLine( 0, 2 * s );
        ImGui.BeginDisabled( n == 0 );
        if( Modern.Icon( FontAwesomeIcon.ArrowDown, "下移¦Move down", "down" ) ) { PoseLayer.Remember(); PoseLayer.MoveLayer( n, -1 ); Changed(); }
        ImGui.EndDisabled();
        ImGui.SameLine( 0, 2 * s );
        if( Modern.Icon( FontAwesomeIcon.Trash, PoseLayer.Layers.Count == 1 ? "清空这一层¦Empty this layer" : "删除这一层¦Delete this layer", "del", Modern.Red ) ) { PoseLayer.Remember(); PoseLayer.RemoveLayer( n ); Changed(); }

        ImGui.SetCursorScreenPos( corner + new Vector2( 0, rowHeight ) );
        ImGui.Dummy( new Vector2( width, 0 ) );
        ImGui.PopID();
    }

    private static bool Toggle( string text, bool on, Vector4 colour, string tip ) {
        var size = new Vector2( ImGui.GetFrameHeight() );
        ImGui.PushStyleColor( ImGuiCol.Button, on ? colour : new Vector4( 1, 1, 1, 0.06f ) );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, on ? colour * 1.1f : new Vector4( 1, 1, 1, 0.14f ) );
        ImGui.PushStyleColor( ImGuiCol.Text, on ? new Vector4( 0.08f, 0.08f, 0.1f, 1 ) : ImGui.GetStyle().Colors[( int )ImGuiCol.TextDisabled] );
        var pressed = ImGui.Button( text, size );
        ImGui.PopStyleColor( 3 );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( tip );
        return pressed;
    }

    /// <summary>The chosen layer, for the timeline's play row: a chip that opens a list to choose another.</summary>
    public void LayerChip() {
        var layer = PoseLayer.Layers[PoseLayer.Active];
        var text = PoseLayer.Layers.Count > 1 ? $"{Gui.T( "层¦Layer" )}: {Gui.T( layer.Name )}" : Gui.T( "基础层¦Base layer" );
        if( Modern.Secondary( FontAwesomeIcon.LayerGroup, $"{text}##layerchip" ) ) ImGui.OpenPopup( "##layerpick" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "时间轴显示并编辑这一层的关键帧；点击换一层，层的设置在“动作”窗口的“动作层”里¦The timeline shows and edits this layer's keys; click for another, set layers up under Animation layers in the studio" );
        if( ImGui.BeginPopup( "##layerpick" ) ) {
            for( var n = PoseLayer.Layers.Count - 1; n >= 0; n-- ) {
                if( ImGui.Selectable( $"{Gui.T( PoseLayer.Layers[n].Name )}##{n}", n == PoseLayer.Active ) ) { PoseLayer.Choose( n ); Changed(); }
            }
            ImGui.EndPopup();
        }
    }
}
