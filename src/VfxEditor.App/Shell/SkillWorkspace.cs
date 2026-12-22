using Dalamud.Interface;
using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>Whole skills: the list on the left, the arrangement across the bottom, the event chosen in it on the right.</summary>
internal sealed class SkillWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Film;
    public override string Name => "技能与模组¦Skill & Mod";
    public override string Short => "技能¦Skill";
    public override string Tip => "左边选技能，下面是它的动作、特效和声音，右边改选中的那一条¦Pick a skill on the left; its motions, effects and sounds are below, and the chosen one is changed on the right";
    public override Shares Layout => new( 0.17f, 0, 0.24f, 0.32f, true );
    public override Shares OldLayout => new( 0, 0, 0.35f, 0.36f, true );
    public override string Front => ArrangeWindow.Title;
    public override string RightFront => SkillEvent.Title;
    /// <summary>The sound editor joins it while a sound is chosen.</summary>
    public override IEnumerable<FileManagerGroupBase?> Editors => [Plugin.TmbManager];
    public override bool Skills => true;

    public override void Open( HostUi ui ) {
        ui.OpenSkills();
        if( ui.HasGameInstall ) ui.OpenSwap();
        ui.OpenExport();
    }
}
