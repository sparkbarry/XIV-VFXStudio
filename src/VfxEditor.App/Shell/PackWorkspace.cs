using Dalamud.Interface;

namespace VfxEditor.App;

/// <summary>Packing: the mod's groups and options in the middle, SlotFX on the right.</summary>
internal sealed class PackWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.BoxOpen;
    public override string Name => "打包与 SlotFX¦Pack & SlotFX";
    public override string Short => "打包¦Pack";
    public override string Tip => "做 Penumbra 模组：选项组、选项和文件，打包成 .pmp；右侧用 SlotFX 做穿上装备才出现的特效¦Make a Penumbra mod: groups, options and files, packed as a .pmp; on the right, gear effects with SlotFX";
    public override Shares Layout => new( 0, 0, 0.36f, 0 );
    public override string Front => PackWindow.Title;

    public override void Open( HostUi ui ) {
        ui.OpenPack();
        Gui.ToFront( PackWindow.Title );
        Gui.ToFront( SlotFxWindow.Title );
    }
}
