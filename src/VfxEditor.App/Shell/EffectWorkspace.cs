using Dalamud.Interface;
using VfxEditor.AvfxFormat;
using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>Effects: the outline over presets and templates on the left, the selected part's settings on the right, layers below.</summary>
internal sealed class EffectWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Magic;
    public override string Name => "特效 VFX¦VFX";
    public override string Short => "特效¦VFX";
    public override string Tip => "左边选节点、拖预设，右边改选中的节点，下面是图层时间轴¦Pick nodes and drag presets on the left, change the selected node on the right, the layer timeline is below";
    public override Shares Layout => new( 0.19f, 0.4f, 0.28f, 0.32f, true );
    public override Shares OldLayout => new( 0.19f, 0, 0.28f, 0.35f, true );
    public override string Front => TimelineWindow.Title;
    public override IEnumerable<FileManagerGroupBase?> Editors => [Plugin.AvfxManager];

    public override void Open( HostUi ui ) {
        ui.ShowOutliner();
        ui.ShowPresets( true );
        ui.ShowTimeline( true );
        // Textures are changed from the settings that use them; their own window is in the format list
    }

    public override IEnumerable<Trail.Source> Selections( HostUi ui ) => [
        new( "node", () => ui.Selection?.Active, node => ui.GoToNode( ( AvfxNode )node ) ),
    ];
}
