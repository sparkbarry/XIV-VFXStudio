using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

/// <summary>
/// The check of the feet, and pinning the ones that slide with one click: worked out beside the interface, put on as a
/// layer of its own, then checked again so the list shows what is left.
/// </summary>
internal sealed partial class PoseWindow {
    private sealed record PlantJob( Task<FootPlant.Plan> Work, int Version, SkillPlayer Player );
    private PlantJob? Planting;

    private static (int From, int To) CheckedFrames( IPlayback host ) => Playback.Range is { } range && range.End > range.Start ? (range.Start, range.End) : (0, host.Length);

    private void CheckMotion( SkillPlayer player, ActorRig caster, Standalone.Core.HavokSkeleton skeleton, string after = "" ) {
        if( Playback.Host is not { } host ) return;
        var (from, to) = CheckedFrames( host );
        var world = Placement( caster );
        Checking = true;
        CheckNote = after;
        Task.Run( () => {
            try {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var found = PoseBalance.Check( skeleton, f => player.PoseAt( f ), world, from, to );
                Findings = found;
                var slides = found.Count( f => f.Kind == PoseBalance.Problem.Slide );
                CheckNote = after.Length > 0 ? after + Gui.T( slides == 0 ? "。复查：没有滑步了¦. Checked again: nothing slides" : $"。复查：还有 {slides} 处滑步¦. Checked again: {slides} still slide" )
                    : found.Count == 0 ? Gui.T( $"第 {from}–{to} 帧没有发现问题¦Nothing found in frames {from}–{to}" )
                    : Gui.T( $"第 {from}–{to} 帧：{found.Count} 处（{clock.ElapsedMilliseconds} ms）¦Frames {from}–{to}: {found.Count} found ({clock.ElapsedMilliseconds} ms)" );
            }
            catch( Exception e ) { CheckNote = Gui.T( $"检查没完成：{e.Message}¦The check did not finish: {e.Message}" ); }
            finally { Checking = false; }
        } );
    }

    private void PlantButton( SkillPlayer? player, ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var slides = Findings.Where( f => f.Kind == PoseBalance.Problem.Slide ).ToList();
        if( slides.Count == 0 ) return;
        var busy = Planting != null;
        if( Modern.Primary( busy ? FontAwesomeIcon.Spinner : FontAwesomeIcon.Thumbtack, busy ? "正在钉脚…¦Pinning…" : $"钉住滑步的脚（{slides.Count} 处）¦Pin the sliding feet ({slides.Count})", Modern.Green, !busy && !Checking && player != null ) && player != null ) Plant( player, caster, skeleton, slides );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "踩在地上还在滑的脚固定在原地，前后几帧平滑过渡；腿够不着时腰会稍微降低。改动放在新的动作层“钉脚”里，可以调权重、静音，也能撤销。原地走、原地转身这类本来就该滑的，不要用¦Planted feet that slide are held on one spot, easing in and out over a few frames; the hips come down a little where a leg cannot reach. It goes into a new layer, “Pinned feet”: weigh it, mute it or undo it. Not for motions meant to slide, such as walking or turning on the spot" );
    }

    private void Plant( SkillPlayer player, ActorRig caster, Standalone.Core.HavokSkeleton skeleton, List<PoseBalance.Finding> slides ) {
        if( Playback.Host is not { } host || Planting != null ) return;
        var (world, last) = (Placement( caster ), host.Length);
        Planting = new( Task.Run( () => FootPlant.Work( skeleton, f => player.PoseAt( f ), world, last, slides ) ), PoseLayer.Version, player );
    }

    /// <summary>Puts the pinned feet on once they are worked out, unless the pose or the skill changed meanwhile.</summary>
    private void FinishPlant( ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        if( Planting is not { Work.IsCompleted: true } done ) return;
        Planting = null;
        if( done.Work.IsFaulted ) { Say( done.Work.Exception!.InnerException?.Message ?? done.Work.Exception.Message, true ); return; }
        if( done.Version != PoseLayer.Version || done.Player != preview.PlayingSkill ) { Say( "动作在计算时变了，请重新检查一次¦The motion changed meanwhile: check it again", true ); return; }
        var plan = done.Work.Result;
        if( !plan.Any ) { Say( "没有可以钉住的脚¦No foot to pin", true ); return; }
        PoseLayer.Remember();
        FootPlant.Put( plan, "钉脚¦Pinned feet" );
        Changed();
        var note = Gui.T( $"钉住了 {plan.Stretches} 段，脚最多挪 {plan.Furthest * 100:0.#} cm¦Pinned {plan.Stretches} stretches, moving a foot {plan.Furthest * 100:0.#} cm at most" );
        if( plan.Drop > 0.001f ) note += Gui.T( $"，腰最多降低 {plan.Drop * 100:0.#} cm¦, the hips down {plan.Drop * 100:0.#} cm at most" );
        if( plan.OutOfReach ) note += Gui.T( "。有的地方滑得太远，腿够不着¦. Some slide too far for the leg to reach" );
        CheckMotion( done.Player, caster, skeleton, note );
    }
}
