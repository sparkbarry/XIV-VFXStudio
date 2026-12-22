using Dalamud.Interface;
using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>Animation, skeleton and physics: the pose studio on the left, its timeline under the preview.</summary>
internal sealed class PoseWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Bone;
    public override string Name => "动作与骨骼¦Pose & Rig";
    public override string Short => "动作¦Pose";
    public override string Tip => "左侧导入动作和骨骼面板，中间预览和动作时间轴，右侧选中骨骼的属性和动作文件¦Importing motions and the bone panel on the left, the preview and its timeline in the middle, the chosen bone's settings and the animation file on the right";
    public override Shares Layout => new( 0.24f, 0, 0.27f, 0.31f );
    public override string Front => PoseTimeline.Title;
    public override string RightFront => PoseWindow.PropsTitle;
    public override IEnumerable<FileManagerGroupBase?> Editors => [Plugin.PapManager, Plugin.SklbManager, Plugin.PhybManager];
    public override bool Skills => true;
    public override bool Sway => true;

    public override void Open( HostUi ui ) => ui.ShowPoseStudio();
}
