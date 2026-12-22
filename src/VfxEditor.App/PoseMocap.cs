using System.Diagnostics;
using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Motion capture: a BVH (from RGBMoCap, or any mocap tool) keyed onto the character. RGBMoCap is a program of its own
/// the user installs; this only starts it and reads what it exports.
/// </summary>
internal sealed partial class PoseWindow {
    private static string MocapSettings => Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "mocap.json" );
    private string? MocapFolder, BlenderChosen;
    private System.Threading.Tasks.Task<BvhImport.Motion>? MotionLoading;
    private string MotionLoadingPath = "";
    private bool MocapLoaded, MocapReduce = true, MocapHips = true, MocapLayer = true;

    private string? RgbMocapExe => MocapFolder is { } folder ? new[] { "RGBMoCap.exe", "RGBMoCap.cmd" }.Select( f => Path.Combine( folder, f ) ).FirstOrDefault( File.Exists ) : null;

    private void LoadMocapSettings() {
        if( MocapLoaded ) return;
        MocapLoaded = true;
        try {
            if( File.Exists( MocapSettings ) ) {
                var root = System.Text.Json.JsonDocument.Parse( File.ReadAllText( MocapSettings ) ).RootElement;
                if( root.TryGetProperty( "folder", out var f ) ) MocapFolder = f.GetString();
                if( root.TryGetProperty( "blender", out var b ) ) BlenderChosen = b.GetString();
            }
        }
        catch( Exception ) { }
    }

    private void SaveMocapSettings() {
        try { File.WriteAllText( MocapSettings, System.Text.Json.JsonSerializer.Serialize( new { folder = MocapFolder, blender = BlenderChosen } ) ); }
        catch( Exception ) { }
    }

    private void MocapCard( Standalone.Core.HavokSkeleton skeleton ) {
        FinishLoading( skeleton );
        if( ShowCard == "mocap" ) ImGui.SetNextItemOpen( true );
        if( !ImGui.CollapsingHeader( $"{FontAwesomeIcon.Video.ToIconString()}  {Gui.T( "导入动作 / 视频动捕 (BVH · VMD · FBX)¦Import motion / capture (BVH · VMD · FBX)" )}###mocap" ) ) return;
        if( ShowCard == "mocap" ) { ImGui.SetScrollHereY( 0 ); ShowCard = null; }
        LoadMocapSettings();
        Modern.Hint( "导入别的软件做的动作，从当前帧开始打关键帧：动捕和 Mixamo、Rokoko 的 BVH，MMD 的 VMD（含足IK 和镜头），以及 FBX（用你电脑上的 Blender 在后台转换）。视频可以先用 RGBMoCap 转成 BVH。¦Bring in motions made elsewhere, keyed from this frame: BVH from mocap, Mixamo or Rokoko, MMD's VMD (with leg IK and camera), and FBX (turned over by your own Blender in the background). Turn a video into a BVH with RGBMoCap first." );
        var loading = MotionLoading != null;
        if( Modern.Primary( loading ? FontAwesomeIcon.Spinner : FontAwesomeIcon.FileImport, loading ? "正在用 Blender 转换…¦Blender is turning it over…" : "导入动作文件…¦Import motion…", Modern.Blue, !loading )
            && !loading && NativeDialogs.OpenFile( owner, "动作文件 (BVH, VMD, FBX)¦Motion (BVH, VMD, FBX)", "*.bvh;*.vmd;*.fbx" ) is { Length: > 0 } path ) StartImport( path, skeleton );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "原文件的 T 姿势或 MMD 姿势会自动对齐到游戏的 A 姿势；没播动作时效果最好（可以先在动作编辑里新建空白动作）¦The file's T pose or MMD pose is matched to the game's A pose; works best with no animation playing (add a blank animation in the animation editor first)" );
        Modern.Flow( "打开 RGBMoCap¦Open RGBMoCap" );
        var exe = RgbMocapExe;
        if( Modern.Primary( FontAwesomeIcon.ExternalLinkAlt, "打开 RGBMoCap¦Open RGBMoCap", exe != null ? Modern.Purple : Modern.Grey, exe != null ) && exe != null ) {
            try { Process.Start( new ProcessStartInfo( exe ) { WorkingDirectory = MocapFolder!, UseShellExecute = true } ); }
            catch( Exception e ) { Say( e.Message, true ); }
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( exe != null ? exe : Gui.T( "先在下面找到 RGBMoCap.exe¦Find RGBMoCap.exe below first" ) );
        Gui.Checkbox( "导入后精简关键帧¦Reduce keys after", ref MocapReduce );
        Modern.Flow( ImGui.CalcTextSize( Gui.T( "腰部跟着移动¦Move the hips" ) ).X + 40 * ImGuiHelpers.GlobalScale );
        Gui.Checkbox( "腰部跟着移动¦Move the hips", ref MocapHips );
        Gui.Checkbox( "导入到新的动作层¦Import into a new layer", ref MocapLayer );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "动捕单独放一层：可以调权重、静音，再在上面一层手动修¦The capture gets a layer of its own: weigh or mute it, and fix it by hand in a layer above" );
        var droop = VmdImport.ArmDroop;
        ImGui.SetNextItemWidth( Math.Min( 140 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X * 0.5f ) );
        if( ImGui.SliderFloat( Gui.T( "MMD 模型手臂下垂角度¦MMD model's arm droop" ), ref droop, 0, 60, "%.0f°" ) ) VmdImport.ArmDroop = droop;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "VMD 记录的是相对于原 MMD 模型站姿的转动；标准模型手臂比水平低约 37°。导入后手臂偏高或偏低就调这里再导入一次¦A VMD's turns are against its MMD model's stance; standard models hold their arms about 37° below level. If the arms come in too high or low, change this and import again" );
        CameraControls( skeleton );
        // Blender, for FBX
        var blender = FbxImport.FindBlender( BlenderChosen );
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "Blender（FBX 用）：¦Blender (for FBX):" );
        ImGui.SameLine();
        Modern.Hint( blender ?? Gui.T( "没有找到¦not found" ) );
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "选择 blender.exe…¦Find blender.exe…" ) && NativeDialogs.OpenFile( owner, "Blender", "blender.exe" ) is { Length: > 0 } chosenBlender ) {
            BlenderChosen = chosenBlender;
            SaveMocapSettings();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "Blender 只在后台用出厂设置运行，不会改动你的 Blender 设置和插件¦Blender runs in the background with factory settings: your own settings and add-ons are left alone" );
        // Where RGBMoCap is
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "RGBMoCap：¦RGBMoCap:" );
        ImGui.SameLine();
        Modern.Hint( MocapFolder ?? Gui.T( "未设置¦not set" ) );
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "选择 RGBMoCap.exe…¦Find RGBMoCap.exe…" ) && NativeDialogs.OpenFile( owner, "RGBMoCap", "RGBMoCap.exe;RGBMoCap.cmd" ) is { Length: > 0 } picked ) {
            MocapFolder = Path.GetDirectoryName( picked );
            SaveMocapSettings();
            if( RgbMocapExe == null ) Say( "这个文件夹里没有 RGBMoCap.exe¦No RGBMoCap.exe in that folder", true );
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "RGBMoCap 要自己下载安装：github.com/toyxyz/toyxyz_RGBMocap¦Install RGBMoCap yourself: github.com/toyxyz/toyxyz_RGBMocap" );
        Modern.Hint( "注意：RGBMoCap 本身是 MIT 协议，但它用的很多识别模型（GVHMR、PromptHMR、SMPL 等）只允许非商业或研究用途。¦Note: RGBMoCap itself is MIT, but many models it uses (GVHMR, PromptHMR, SMPL and others) are for noncommercial or research use only." );
    }

    /// <summary>BVH and VMD are read at once; an FBX goes through Blender in the background first.</summary>
    private void StartImport( string path, Standalone.Core.HavokSkeleton skeleton ) {
        var kind = Path.GetExtension( path ).ToLowerInvariant();
        if( kind == ".fbx" ) {
            var blender = FbxImport.FindBlender( BlenderChosen );
            if( blender == null ) { Say( "导入 FBX 需要 Blender：在“导入动作”卡片里选择 blender.exe¦FBX needs Blender: find blender.exe in the Import motion card", true ); return; }
            MotionLoadingPath = path;
            MotionLoading = System.Threading.Tasks.Task.Run( () => FbxImport.Read( path, blender ) );
            Say( "正在用 Blender 转换 FBX…¦Blender is turning the FBX over…" );
            return;
        }
        if( kind == ".vmd" ) { ImportVmd( path, skeleton ); return; }
        try { ImportMotion( path, BvhImport.Read( path ), skeleton ); }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private void FinishLoading( Standalone.Core.HavokSkeleton skeleton ) {
        if( MotionLoading is not { IsCompleted: true } done ) return;
        MotionLoading = null;
        if( done.IsFaulted ) { Say( done.Exception!.InnerException?.Message ?? done.Exception.Message, true ); return; }
        ImportMotion( MotionLoadingPath, done.Result, skeleton );
    }

    private void ImportMotion( string path, BvhImport.Motion motion, Standalone.Core.HavokSkeleton skeleton ) {
        try {
            PoseLayer.Remember();
            if( MocapLayer ) PoseLayer.AddLayer( Path.GetFileNameWithoutExtension( path ) );
            var (frames, bones) = BvhImport.Apply( motion, skeleton, Frame, MocapHips );
            var reduced = MocapReduce ? PoseLayer.Reduce( bones, 0.5f ) : 0;
            Changed();
            if( !Timeline.IsOpen ) Timeline.IsOpen = true;
            var length = Playback.Host?.Length ?? 0;
            var tooLong = length > 0 && Frame + frames > length;
            if( tooLong ) {
                Standalone.Editor.PapMotionPanel.BlankFrames = Frame + frames;
                Playback.Host?.SetLength( Math.Clamp( Frame + frames, 10, 30000 ) );
            }
            Say( $"已导入 {Path.GetFileName( path )}：{bones.Count} 根骨骼，{frames} 帧{( reduced > 0 ? $"，精简掉 {reduced} 个关键帧" : "" )}"
                + ( tooLong ? $"。动作比现在的动画长（{Frame + frames} 帧 > {length} 帧），超出的部分播不出来：在编辑器的动作面板点“新建空白动作”（帧数已填好 {Frame + frames}），打开它再写入" : "" )
                + $"¦Imported {Path.GetFileName( path )}: {bones.Count} bones, {frames} frames{( reduced > 0 ? $", {reduced} keys reduced" : "" )}"
                + ( tooLong ? $". It is longer than this animation ({Frame + frames} > {length} frames), so the rest does not play: add a blank animation in the editor's animation panel (frames already set to {Frame + frames}), open it and write it in" : "" ) );
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }
}
