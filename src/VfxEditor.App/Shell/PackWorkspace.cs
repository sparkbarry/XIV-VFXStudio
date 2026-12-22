using Dalamud.Interface;

namespace VfxEditor.App;

/// <summary>Packing: groups and options on the left, the chosen option in the preview over its files, what it is called and shows on the right.</summary>
internal sealed class PackWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.BoxOpen;
    public override string Name => "打包¦Pack";
    public override string Short => "打包¦Pack";
    public override string Tip => "做 Penumbra 模组：左边是选项组和选项，点一个就在中间看它的效果和文件，右边填名字和说明。穿上装备才出现的特效（SlotFX）也在左边¦Make a Penumbra mod: groups and options on the left, the chosen one with its files in the middle, its name and description on the right. Effects that come with gear (SlotFX) are on the left too";
    public override Shares Layout => new( 0.235f, 0, 0.28f, 0.36f );
    public override Shares OldLayout => new( 0, 0, 0.36f, 0 );
    public override string Front => PreviewWindow.Title;
    public override string OldFront => PackWindow.Title;

    public override Place? PlaceOf( string title ) => title == TexViewer.Title ? Place.Right : null;

    public override void Open( HostUi ui ) {
        var pack = ui.OpenPack().Pack;
        if( pack.Split ) { pack.Raise(); return; }
        Gui.ToFront( PackWindow.Title );
        Gui.ToFront( SlotFxWindow.Title );
    }
}
