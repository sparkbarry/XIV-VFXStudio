using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The settings on the right while posing: the file the motion is written to in one line, the chosen bone, and under it the
/// groups that have something to do with that bone.
/// </summary>
internal sealed partial class PoseWindow {
    public const string PropsTitle = "骨骼属性¦Bone###PoseProps";
    private bool PropsOpen = true;

    /// <summary>The bone's settings come forward when the animation is what is being worked on.</summary>
    private void ShowProps( bool front = false ) {
        if( !Gui.Modern ) return;
        PropsOpen = true;
        if( front || Working == null || Working == ( object? )Plugin.PapManager ) Gui.Raise( PropsTitle );
    }

    private void DrawProps() {
        if( !PropsOpen ) return;
        if( !Gui.Begin( PropsTitle, ref PropsOpen, ImGuiWindowFlags.MenuBar ) ) { ImGui.End(); return; }
        var focused = ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows );
        // With this in front the animation is the file being worked on, as it is with its own editor in front
        var file = Plugin.PapManager?.Managers.FirstOrDefault();
        if( file != null ) {
            Gui.EditorDrawn( file, focused );
            if( PoseLayer.Enabled ) file.DrawLineIn( PoseLayer.CanUndo, () => { PoseLayer.Undo(); Changed(); }, PoseLayer.CanRedo, () => { PoseLayer.Redo(); Changed(); } );
            else file.DrawLineIn( file.ActiveCommands?.CanUndo == true, () => file.ActiveCommands?.TryUndo(), file.ActiveCommands?.CanRedo == true, () => file.ActiveCommands?.TryRedo() );
        }
        if( focused && !ImGui.GetIO().WantTextInput ) SharedKeys();
        if( preview.Caster is not { Skeleton: { } skeleton } caster ) Modern.Hint( FontAwesomeIcon.InfoCircle, "预览里有角色时，这里是选中骨骼的数值¦With a character in the preview, the chosen bone's values are here" );
        else {
            WriteBack();
            if( !PoseLayer.Enabled ) SwitchedOff();
            if( Status.Length > 0 ) {
                ImGui.PushStyleColor( ImGuiCol.Text, StatusBad ? Modern.Red : Modern.Green );
                ImGui.TextWrapped( Status );
                ImGui.PopStyleColor();
            }
            BoneCard( skeleton );
            ImGui.Spacing();
            Groups( caster, skeleton );
        }
        ImGui.End();
    }

    /// <summary>
    /// The changes are switched off once they are in the animation, or they would count twice. A bone moved now would
    /// not be seen to move, so the way on is right here.
    /// </summary>
    private void SwitchedOff() {
        Gui.TextWrapped( "姿势改动现在是关着的，预览里只有动作本身。¦The pose changes are off now; the preview shows the animation alone." );
        if( Gui.SmallButton( "清掉旧改动，接着改¦Clear them and go on" ) ) {
            PoseLayer.Remember();
            PoseLayer.Clear();
            PoseLayer.Enabled = true;
            Changed();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "已经写进动作里的不受影响；可以撤销¦What is written into the animation stays; can be undone" );
        ImGui.SameLine();
        if( Gui.SmallButton( "重新打开¦Switch them on" ) ) {
            PoseLayer.Enabled = true;
            Changed();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "撤销了写入，或者想再叠加一次时用¦After undoing the writing, or to add them once more" );
    }

    /// <summary>Puts the posing into the animation that plays, so that a mod carries it.</summary>
    private void WriteBack() {
        var motion = MotionNow();
        var can = motion != null && PoseLayer.Any;
        var width = ImGui.GetContentRegionAvail().X;
        var text = motion == null ? Gui.T( "写入动作¦Write into the animation" ) : Gui.T( $"写入动作 {motion.Clip.Name}¦Write into {motion.Clip.Name}" );
        ImGui.BeginDisabled( !can );
        ImGui.PushStyleColor( ImGuiCol.Button, can ? Modern.Green with { W = 0.55f } : Gui.AeInputBg );
        if( ImGui.Button( $"{FontAwesomeIcon.Save.ToIconString()}  {Fit( text, width - 40 * ImGuiHelpers.GlobalScale )}###writeback", new Vector2( width, 0 ) ) ) WriteInto( motion! );
        ImGui.PopStyleColor();
        ImGui.EndDisabled();
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( motion == null ? "先打开一个 .pap 动作或播放一个技能¦Open a .pap animation or play a skill first" : !PoseLayer.Any ? "还没有改动可写¦There is no change to write yet"
            : "把摆的姿势和关键帧烘焙进游戏动作（pap）的每一帧，做成模组。只能改这段动作本来就动到的骨骼¦Bakes the posing and its keys into every frame of the game animation (.pap), so a mod carries it. Only bones the animation already moves can change" );
    }

    private void BoneCard( Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        if( Bone == null || skeleton.IndexOf( Bone ) < 0 ) {
            Modern.Hint( FontAwesomeIcon.MousePointer, "在左边的骨骼面板或预览里点一根骨骼¦Click a bone in the panel on the left, or in the preview" );
            return;
        }
        Modern.Card( "##bonecard", () => {
            Modern.Title( BoneNames.Of( Bone ) ?? Bone, 1.15f );
            if( BoneNames.Of( Bone ) != null ) { ImGui.SameLine(); ImGui.TextDisabled( Bone ); }
            Modern.Chip( $"第 {Frame} 帧¦Frame {Frame}", Modern.Grey, FontAwesomeIcon.Clock );
            if( PoseLayer.Bones.TryGetValue( Bone, out var keys ) ) { ImGui.SameLine(); Modern.Chip( $"{keys.Count} 个关键帧¦{keys.Count} keys", Playback.RecordColorV, FontAwesomeIcon.Key ); }
            if( Chosen.Count > 1 ) { ImGui.SameLine(); Modern.Chip( $"共选 {Chosen.Count} 根¦{Chosen.Count} chosen", Modern.Amber, FontAwesomeIcon.Link ); }

            var now = PoseLayer.At( Bone, Frame );
            var (turn, move, size) = (now.Turn, now.Move, Vector3.One + now.Size);
            var label = Math.Max( ImGui.CalcTextSize( Gui.T( "旋转°¦Turn°" ) ).X, ImGui.CalcTextSize( Gui.T( "移动¦Move" ) ).X ) + 10 * s;
            var changed = false;
            void Value( string name, ref Vector3 value, string format ) {
                Label( name, label );
                ImGui.SetNextItemWidth( -1 );
                changed |= Scrub.Float3( "##" + name, ref value, format );
            }
            Value( "旋转°¦Turn°", ref turn, "%.1f" );
            Value( "移动¦Move", ref move, "%.3f" );
            Value( "缩放¦Size", ref size, "%.2f" );
            changed |= Trackball( ref turn, hints: false );
            if( changed ) Edit( skeleton, now, new( turn, move, size - Vector3.One ) );

            ImGui.SameLine();
            ImGui.BeginGroup();
            if( Modern.Secondary( FontAwesomeIcon.Undo, "归零¦Reset" ) ) { PoseLayer.Remember(); Apply( skeleton, now, default ); }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "当前帧回到动作原来的样子¦This frame goes back to how the animation has it" );
            if( Modern.Secondary( FontAwesomeIcon.Eraser, "清除这根骨骼的关键帧¦Clear the bone's keys" ) ) { PoseLayer.Remember(); foreach( var b in Chosen ) PoseLayer.Clear( b ); Changed(); }
            var other = PoseTools.MirrorBone( Bone );
            if( other != Bone && skeleton.IndexOf( other ) >= 0 && Modern.Secondary( FontAwesomeIcon.ExchangeAlt, "镜像到另一侧¦Mirror across" ) ) MirrorAcross( Bone, other );
            ImGui.EndGroup();
        } );
    }

    // ===== Groups =====

    private void Groups( ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var page = Bone == null ? ( BoneLayout.Page? )null : BoneLayout.PageOf( Bone );
        var limb = Bone != null && PoseIk.Chains.Any( c => c.Upper == Bone || c.Middle == Bone || c.End == Bone );
        var leg = Bone != null && ( Bone.StartsWith( "j_asi_", StringComparison.Ordinal ) || Bone is "n_hara" or "j_kosi" );
        // What fits the bone; a group in use, or asked for from elsewhere, is always there
        if( ShowCard == "ik" || Bone == null || limb || PoseIk.Tracks.Any() || PoseIk.JointTracks.Any() || PoseIk.PinTracks.Any() ) IkCard( skeleton );
        if( ShowCard == "constraints" || Bone != null && page != BoneLayout.Page.Face || PoseConstraints.List.Count > 0 ) ConstraintsCard( caster, skeleton );
        if( ShowCard == "physics" || Bone == null || page is BoneLayout.Page.Chains or BoneLayout.Page.More || PoseRigidBody.Bodies.Count > 0 ) PhysicsCard( caster, skeleton );
        if( Person && ( ShowCard == "feet" || Bone == null || leg ) ) FeetCard( caster, skeleton );
        LibraryCard( caster, skeleton );
        WholePose();
        if( ShowCard is "layers" ) ShowCard = null; // those are on the left
    }

    /// <summary>What is done to the whole pose at once.</summary>
    private void WholePose() {
        if( !ImGui.CollapsingHeader( $"{FontAwesomeIcon.Male.ToIconString()}  {Gui.T( "整个姿势¦The whole pose" )}###wholepose" ) ) return;
        void Do( FontAwesomeIcon icon, string text, Action act ) {
            Modern.Flow( text );
            if( Modern.Secondary( icon, text ) ) act();
        }
        void Pose( Action act ) { PoseLayer.Remember(); act(); Changed(); }
        if( Modern.Secondary( FontAwesomeIcon.LongArrowAltRight, "镜像：左 → 右¦Mirror: left → right" ) ) Pose( () => PoseTools.MirrorPose( "_l" ) );
        Do( FontAwesomeIcon.LongArrowAltLeft, "镜像：右 → 左¦Mirror: right → left", () => Pose( () => PoseTools.MirrorPose( "_r" ) ) );
        Do( FontAwesomeIcon.ExchangeAlt, "左右翻转¦Flip sides", () => Pose( () => PoseTools.MirrorPose() ) );
        Do( FontAwesomeIcon.FileExport, "导出 Brio 姿势…¦Export a Brio pose…", () => ExportAt( Frame ) );
        Do( FontAwesomeIcon.Save, "保存关键帧…¦Save the keys…", () => {
            if( NativeDialogs.SaveFile( owner, "姿势关键帧¦Pose keys", "json", "pose.json" ) is not { } save ) return;
            SaveKeys( save );
        } );
        Do( LiveGame ? FontAwesomeIcon.Link : FontAwesomeIcon.Unlink, LiveGame ? "停止同步到游戏¦Stop the live pose" : "实时同步到游戏¦Live in the game", ToggleLive );
        Do( FontAwesomeIcon.Eraser, "清除全部改动¦Clear every change", () => Pose( () => PoseLayer.Clear() ) );
    }
}
