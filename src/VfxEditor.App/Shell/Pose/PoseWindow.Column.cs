using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.FileManager;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The left column of the pose workspace: bringing a motion in, what is being worked on (pose, physics or the skeleton),
/// whose skeleton it is, the bone panel, and the animation's layers and clips under it.
/// </summary>
internal sealed partial class PoseWindow {
    /// <summary>Opens the import wizard. The arrow beside its button has the ways to bring something straight onto the character.</summary>
    public Action? OpenImport;
    /// <summary>Brings an editor forward on the right; set by the host.</summary>
    public Action<FileManagerGroupBase?> ShowEditor = _ => { };
    /// <summary>The character's settings, from the skeleton's button.</summary>
    public Action CharacterMenu = () => { };

    /// <summary>What the column and the settings on the right are for. The preview, its camera and the time stay as they are.</summary>
    private static FileManagerGroupBase? Working => Gui.ShownEditor?.Group;

    private void Column( ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        ColumnTop( skeleton );
        if( Working == ( object? )Plugin.PhybManager && preview.PhysicsPanel() ) return;
        // The panel has the room a person needs; the layers and clips get the rest, and at least a few lines
        var width = ImGui.GetContentRegionAvail().X;
        var body = 12 * ( Math.Clamp( width / 12.5f, BoneLayout.Least * s, 38 * s ) + 3 * s ) + 2 * s;
        BonePanel( caster, skeleton, body );
        ImGui.Spacing();
        if( ImGui.BeginChild( "##layersandclips", new Vector2( 0, Math.Max( ImGui.GetContentRegionAvail().Y, 150 * s ) ) ) ) {
            Clips();
            LayersCard( skeleton );
        }
        ImGui.EndChild();
    }

    /// <summary>The part that is there with or without a character.</summary>
    private void ColumnTop( Standalone.Core.HavokSkeleton? skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
        ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 1, 1, 1, 1 ) );
        var arrow = OpenImport == null ? 0 : 30 * s;
        var others = false;
        if( ImGui.Button( $"{FontAwesomeIcon.FileImport.ToIconString()}  {Gui.T( "导入动作¦Import motion" )}###importmotion", new Vector2( width - arrow, 30 * s ) ) ) {
            if( OpenImport != null ) OpenImport();
            else others = true;
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把 Mixamo、MMD 或动捕的动作换到一个表情或技能上，直接做成模组¦Puts a Mixamo, MMD or mocap motion in place of an emote or a skill and makes a mod of it" );
        if( arrow > 0 ) {
            ImGui.SameLine( 0, 1 );
            others |= ImGui.Button( $"{FontAwesomeIcon.CaretDown.ToIconString()}###importothers", new Vector2( arrow - 1, 30 * s ) );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "只放到预览的角色上：BVH、VMD、FBX、视频动捕、姿势文件¦Only onto the character here: BVH, VMD, FBX, video capture, pose files" );
        }
        if( others ) ImGui.OpenPopup( "##importmotion" );
        ImGui.PopStyleColor( 3 );
        if( skeleton != null ) {
            FinishLoading( skeleton ); // a file Blender is turning over goes on with the popup closed
            if( ShowCard == "mocap" ) ImGui.OpenPopup( "##importmotion" );
            ImGui.SetNextWindowSizeConstraints( new Vector2( 420 * s, 0 ), new Vector2( 420, 640 ) * s );
            if( ImGui.BeginPopup( "##importmotion" ) ) {
                if( ImGui.IsWindowAppearing() ) ShowCard = "mocap";
                MocapCard( skeleton );
                ImGui.Separator();
                if( Modern.Secondary( FontAwesomeIcon.Male, "读取姿势文件（.pose）…¦Read a pose file (.pose)…" ) && preview.Caster is { } caster
                    && NativeDialogs.OpenFile( owner, "Brio / Anamnesis / Ktisis 姿势或本程序的姿势¦Brio, Anamnesis, Ktisis or this editor's pose", "*.pose;*.json" ) is { Length: > 0 } pose ) { PoseLayer.Remember(); Load( pose, caster, skeleton ); }
                ImGui.EndPopup();
            }
        }

        // Pose, physics or skeleton: only the columns at the sides change
        var third = ( width - 6 * s ) / 3;
        var pose_ = Working != ( object? )Plugin.PhybManager && Working != ( object? )Plugin.SklbManager;
        if( Segment( "摆动作¦Pose", pose_, third ) ) { ShowEditor( Plugin.PapManager ); ShowProps( front: true ); }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "摆姿势、打关键帧，改 .pap 动作¦Pose, key and change the .pap animation" );
        ImGui.SameLine( 0, 3 * s );
        if( Segment( "调物理¦Physics", Working == ( object? )Plugin.PhybManager, third ) ) ShowEditor( Plugin.PhybManager );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "头发、裙摆、尾巴怎么摆，改 .phyb¦How hair, skirt and tail sway: the .phyb" );
        ImGui.SameLine( 0, 3 * s );
        if( Segment( "改骨架¦Skeleton", Working == ( object? )Plugin.SklbManager, third ) ) ShowEditor( Plugin.SklbManager );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "增减和移动骨骼，改 .sklb¦Add, remove and move bones: the .sklb" );

        SkeletonRow( width );
    }

    /// <summary>Whose skeleton is in the preview.</summary>
    private void SkeletonRow( float width ) {
        var name = CharacterPanel.RaceName( CharacterSetup.Current.Race );
        var mods = CharacterSetup.Current.BaseMods.Count > 0 ? "自定义骨架¦custom skeleton" : "原版骨架¦the game's skeleton";
        if( ImGui.Button( $"{FontAwesomeIcon.Bone.ToIconString()}  {Fit( $"{Gui.T( name )} · {Gui.T( mods )}", width - 50 * ImGuiHelpers.GlobalScale )} {FontAwesomeIcon.CaretDown.ToIconString()}###skeleton", new Vector2( width, 0 ) ) ) CharacterMenu();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "预览和骨骼面板用的骨架¦The skeleton the preview and the bone panel use" );
    }

    /// <summary>The animations in the open .pap; the one chosen plays.</summary>
    private static void Clips() {
        if( Plugin.PapManager?.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null )?.File is not { } pap || pap.Animations.Count == 0 ) return;
        if( !ImGui.CollapsingHeader( $"{FontAwesomeIcon.Running.ToIconString()}  {Gui.T( $"这个文件里的动作（{pap.Animations.Count}）¦Animations in this file ({pap.Animations.Count})" )}###clips", ImGuiTreeNodeFlags.DefaultOpen ) ) return;
        var rows = Math.Min( pap.Animations.Count, 6 );
        ImGui.BeginChild( "##cliplist", new Vector2( 0, rows * ImGui.GetTextLineHeightWithSpacing() + 4 ) );
        var shown = pap.AnimationsDropdown.GetSelected();
        for( var i = 0; i < pap.Animations.Count; i++ ) if( ImGui.Selectable( $"{pap.Animations[i].GetName()}##{i}", pap.Animations[i] == shown ) ) pap.AnimationsDropdown.SetSelected( pap.Animations[i] );
        ImGui.EndChild();
    }
}
