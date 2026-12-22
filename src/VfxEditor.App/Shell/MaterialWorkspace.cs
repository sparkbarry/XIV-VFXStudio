using Dalamud.Interface;
using VfxEditor.FileManager;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>Gear and materials: the piece and its parts on the left, worn in the middle, the settings of the part on the right.</summary>
internal sealed class MaterialWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Palette;
    public override string Name => "装备与材质¦Gear & Material";
    public override string Short => "装备¦Gear";
    public override string Tip => "左边选装备和它的部件，把本地文件拖到部件上就换上；中间看穿上的样子；右边改选中的材质、模型、贴图¦Pick gear and its parts on the left, drop a file of your own on a part to use it; see it worn in the middle; change the chosen material, model or texture on the right";
    public override Shares Layout => new( 0.25f, 0, 0.31f, 0 );
    public override Shares OldLayout => new( 0, 0, 0.43f, 0 );
    public override string Front => ModelSwapWindow.Title;
    public override IEnumerable<FileManagerGroupBase?> Editors => [Plugin.MtrlManager, Plugin.ShpkManager, Plugin.MdlManager];

    public override Place? PlaceOf( string title ) => title == TexViewer.Title ? Place.Right : title.EndsWith( "###ModelSwap" ) ? Place.Left : null;

    public override void Open( HostUi ui ) {
        ui.OpenSwap();
        Plugin.TextureManager?.Show();
    }

    public override IEnumerable<Trail.Source> Selections( HostUi ui ) => [
        new( "gear", () => ui.GearNow, thing => ui.GoToGear( ( ModelSwap.Thing )thing ) ),
    ];
}
