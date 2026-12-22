using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;

namespace VfxEditor.App;

/// <summary>The way in for motions made elsewhere, at the top of the pose studio.</summary>
internal sealed partial class PoseWindow {
    /// <summary>Opens the import wizard.</summary>
    public Action? OpenWizard;

    private void ImportButton() {
        if( OpenWizard == null ) return;
        if( Modern.Primary( FontAwesomeIcon.FileImport, "导入动作¦Import motion", Modern.Blue, width: ImGui.GetContentRegionAvail().X ) ) OpenWizard();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把 Mixamo、MMD 或动捕的动作换到一个表情或技能上，直接做成模组¦Puts a Mixamo, MMD or mocap motion in place of an emote or a skill and makes a mod of it" );
        ImGui.Dummy( new Vector2( 0, 2 ) );
    }
}
