using Dalamud.Interface;
using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>Whole skills: the arrangement across the bottom, skill timelines and sounds on the right.</summary>
internal sealed class SkillWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Film;
    public override string Name => "技能与模组¦Skill & Mod";
    public override string Short => "技能¦Skill";
    public override string Tip => "技能预览和全宽的技能排布，右侧技能时间轴、声音、替换和导出¦The skill preview over a full-width arrangement, with skill timelines, sounds, replacing and exporting on the right";
    public override Shares Layout => new( 0, 0, 0.35f, 0.36f, true );
    public override string Front => ArrangeWindow.Title;
    public override IEnumerable<FileManagerGroupBase?> Editors => [Plugin.TmbManager, Plugin.ScdManager, Plugin.UldManager];
    public override bool Skills => true;

    public override void Open( HostUi ui ) {
        ui.OpenArrange();
        if( ui.HasGameInstall ) { ui.OpenReplace(); ui.OpenSwap(); }
        ui.OpenExport();
    }
}
