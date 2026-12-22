using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

// Baking the physics sway into keys: all of it, or only some chains while the others go on swaying live.
internal sealed partial class PoseWindow {
    private readonly HashSet<PhybChain> LeftOut = [];
    private string BakeFind = "";

    private void BakeButton( PreviewWindow preview ) {
        var sway = preview.PlayingSkill?.Sway;
        if( Modern.Secondary( FontAwesomeIcon.Wind, "烘焙物理摆动…¦Bake physics sway…", sway is { Chains: > 0 } && Playback.Host is { Length: > 0 } ) ) { LeftOut.Clear(); BakeFind = ""; ImGui.OpenPopup( "##bake" ); }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把头发、裙摆、尾巴等的物理摆动逐帧算出来，写成最上面的新动作层的关键帧（有播放范围时只烘焙范围内）。可以只选几条骨骼链。之后可以手动修改、导出到 .pap，在游戏里不依赖物理也能这样摆¦Works out the hair, skirt and tail sway frame by frame and keys it in a new layer on top (only the play range when one is set), for all chains or some. Then it can be edited by hand and written into the .pap" );
        if( !ImGui.BeginPopup( "##bake" ) ) return;
        if( preview.PlayingSkill is { Sway: { } now } player && Playback.Host is { } host ) DrawBake( player, now, host.Length );
        else ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawBake( SkillPlayer player, PhysicsSway sway, int length ) {
        var s = RigUi.S;
        var held = PoseLayer.Swaying;
        var chains = sway.Swinging.Select( c => (c.Path, c.Chain, c.Bones, Held: c.Bones.All( held.Contains )) ).ToList();
        var free = chains.Where( c => !c.Held ).ToList();
        ImGui.SetNextItemWidth( 300 * s );
        Gui.InputTextWithHint( "##find", "搜索骨骼链：头发、j_kami…¦Search chains: hair, j_kami…", ref BakeFind, 32 );
        var words = BakeFind.Trim();
        var shown = chains.Where( c => words.Length == 0 || c.Bones.Any( b => b.Contains( words, StringComparison.OrdinalIgnoreCase ) || RigUi.Meaning( b ).Contains( words ) ) ).ToList();
        if( Gui.SmallButton( "全选¦All" ) ) foreach( var c in shown ) LeftOut.Remove( c.Chain );
        ImGui.SameLine();
        if( Gui.SmallButton( "全不选¦None" ) ) foreach( var c in shown ) LeftOut.Add( c.Chain );
        if( ImGui.BeginChild( "##chains", new Vector2( 300 * s, Math.Clamp( shown.Count + shown.Select( c => c.Path ).Distinct().Count(), 3, 12 ) * ImGui.GetFrameHeightWithSpacing() ) ) ) {
            foreach( var file in shown.GroupBy( c => c.Path ) ) {
                Gui.TextDisabled( $"{System.IO.Path.GetFileName( file.Key )}" );
                foreach( var (_, chain, bones, done) in file ) {
                    ImGui.PushID( System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( chain ) );
                    var on = !done && !LeftOut.Contains( chain );
                    ImGui.BeginDisabled( done );
                    if( ImGui.Checkbox( $"{bones[0]}##on", ref on ) ) { if( on ) LeftOut.Remove( chain ); else LeftOut.Add( chain ); }
                    ImGui.EndDisabled();
                    ImGui.SameLine();
                    Gui.TextDisabled( done ? "已烘焙¦baked" : $"{RigUi.Meaning( bones[0] )} {Gui.T( $"{bones.Length} 节¦{bones.Length} bones" )}" );
                    ImGui.PopID();
                }
            }
        }
        ImGui.EndChild();
        var picked = free.Where( c => !LeftOut.Contains( c.Chain ) ).ToList();
        var whole = picked.Count == chains.Count;
        var hint = ImGui.GetCursorPosY();
        ImGui.PushTextWrapPos( ImGui.GetCursorPosX() + 300 * s );
        Modern.Hint( whole ? "全部烘焙后实时物理会关掉（避免摆两次）¦With all of them baked, live physics goes off (so nothing sways twice)" : "没选的继续按物理实时摆；选中的只按关键帧动，静音那一层就恢复¦The others go on swaying live; those chosen move by their keys, until the layer is muted" );
        ImGui.PopTextWrapPos();
        ImGui.SetCursorPosY( hint + 2 * ImGui.GetTextLineHeight() + 8 * s ); // as tall with either, so that the button stays where it is
        if( !Modern.Primary( FontAwesomeIcon.Wind, $"烘焙 {picked.Count} 条¦Bake {picked.Count}", Modern.Blue, picked.Count > 0 ) ) return;
        ImGui.CloseCurrentPopup();
        PoseLayer.Remember();
        var (from, to) = Playback.Range is { } range && range.End > range.Start ? (range.Start, range.End) : (0, length);
        var name = whole || picked.Count != 1 ? "物理摆动¦Physics sway" : $"物理摆动 {picked[0].Bones[0]}¦Physics sway {picked[0].Bones[0]}";
        var baked = player.BakeSway( from, to, Gui.T( name ), only: whole ? null : [.. picked.SelectMany( c => c.Bones )] );
        Say( baked is not { } done2 ? "选中的骨骼链没有摆动¦The chains chosen do not sway"
            : whole ? $"已把第 {from}–{to} 帧的物理摆动烘焙成新层“物理摆动”：{done2.Bones} 根骨骼，{done2.Keys} 个关键帧。实时物理已关掉（避免摆两次），静音这一层再打开物理即可恢复¦Baked the sway of frames {from}–{to} into a new layer: {done2.Bones} bones, {done2.Keys} keys. Live physics is now off (so it does not sway twice); mute the layer and turn physics on to go back"
            : $"已把 {picked.Count} 条骨骼链第 {from}–{to} 帧的摆动烘焙成新层：{done2.Bones} 根骨骼，{done2.Keys} 个关键帧。其他骨骼链继续实时摆动¦Baked the sway of {picked.Count} chains, frames {from}–{to}, into a new layer: {done2.Bones} bones, {done2.Keys} keys. The others go on swaying live", baked == null );
        Changed();
    }
}
