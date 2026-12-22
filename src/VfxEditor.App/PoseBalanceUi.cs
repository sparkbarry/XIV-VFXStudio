using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Feet and balance: the centre of mass over the ground and the area the planted feet hold up, drawn in the preview
/// (Cascadeur's way), and a check of the whole motion for feet that slide or go through the ground.
/// </summary>
internal sealed partial class PoseWindow {
    private bool ShowBalance;
    private (float Ankle, float Toe)[]? Soles;
    private object? SolesFor;
    /// <summary>What the last check found, for the list and the timeline.</summary>
    public List<PoseBalance.Finding> Findings { get; private set; } = [];
    private string CheckNote = "";
    private bool Checking;

    private static readonly string[] SideNames = ["左脚¦Left foot", "右脚¦Right foot"];

    private void BalanceButton() {
        if( Modern.Primary( FontAwesomeIcon.BalanceScale, "重心¦Balance", ShowBalance ? Modern.Amber : Modern.Grey ) ) ShowBalance = !ShowBalance;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在预览里显示身体的重心（按各部位重量算）、它在地面上的投影，以及踩在地上的脚撑起的范围：投影在范围里是绿色，偏出去是橙色（站不稳）。脚踩实是绿点，穿进地面是红点¦Shows the body's centre of mass (from the weight of each part), where it falls on the ground, and the area the planted feet hold up: green inside, amber outside (off balance). Planted feet green, feet through the ground red" );
    }

    private (float Ankle, float Toe)[] SolesOf( Standalone.Core.HavokSkeleton skeleton ) {
        if( Soles == null || SolesFor != skeleton ) (Soles, SolesFor) = (PoseBalance.Soles( skeleton ), skeleton);
        return Soles;
    }

    private static Matrix4x4 Placement( ActorRig caster ) => Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position );

    /// <summary>The centre of mass, the support area and the feet, over the preview.</summary>
    private void DrawBalance( ImDrawListPtr draw, ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        if( !ShowBalance || caster.Pose is not { } pose ) return;
        var state = PoseBalance.At( skeleton, pose, Placement( caster ), SolesOf( skeleton ) );
        var s = ImGuiHelpers.GlobalScale;
        var off = state.Outside > 0.01f;
        var colour = state.Support.Count < 3 ? 0xFFB0B0B0u : off ? 0xFF30A0F0u : 0xFF50D070u;
        // The area the planted feet hold up, on the ground
        var outline = state.Support.Select( p => preview.ScreenOf( new Vector3( p.X, 0.002f, p.Y ) ) ).ToList();
        if( outline.Count >= 3 && outline.All( p => p != null ) ) {
            var points = outline.Select( p => p!.Value ).ToArray();
            for( var i = 1; i + 1 < points.Length; i++ ) draw.AddTriangleFilled( points[0], points[i], points[i + 1], colour & 0x30FFFFFF );
            for( var i = 0; i < points.Length; i++ ) draw.AddLine( points[i], points[( i + 1 ) % points.Length], colour, 1.5f * s );
        }
        // The feet: planted, in the air, through the ground
        foreach( var foot in state.Feet ) {
            if( foot is not { } f ) continue;
            var footColour = f.Under ? 0xFF4040FFu : f.Down ? 0xFF50D070u : 0x90FFFFFFu;
            foreach( var point in new[] { f.Heel, f.Toe } )
                if( preview.ScreenOf( point ) is { } at ) draw.AddCircleFilled( at, 3.5f * s, footColour );
        }
        // The centre of mass and the line down from it
        if( state.Centre is { } centre && preview.ScreenOf( centre ) is { } high && preview.ScreenOf( centre with { Y = 0 } ) is { } low ) {
            for( var t = 0f; t < 1; t += 0.08f ) draw.AddLine( Vector2.Lerp( high, low, t ), Vector2.Lerp( high, low, MathF.Min( 1, t + 0.04f ) ), colour, 1.2f * s );
            draw.AddCircle( low, 7 * s, colour, 0, 2 * s );
            draw.AddLine( low - new Vector2( 9 * s, 0 ), low + new Vector2( 9 * s, 0 ), colour, 1.5f * s );
            draw.AddLine( low - new Vector2( 0, 9 * s ), low + new Vector2( 0, 9 * s ), colour, 1.5f * s );
            // The usual centre-of-mass mark: a disc in quarters
            draw.AddCircleFilled( high, 7 * s, 0xFF202020 );
            draw.PathArcTo( high, 7 * s, 0, MathF.PI / 2 ); draw.PathLineTo( high ); draw.PathFillConvex( colour );
            draw.PathArcTo( high, 7 * s, MathF.PI, MathF.PI * 1.5f ); draw.PathLineTo( high ); draw.PathFillConvex( colour );
            draw.AddCircle( high, 7 * s, colour, 0, 1.5f * s );
            var text = state.Support.Count < 3 ? Gui.T( "双脚离地¦Both feet off the ground" )
                : off ? Gui.T( $"重心偏出 {state.Outside * 100:0} cm¦Off balance by {state.Outside * 100:0} cm" ) : Gui.T( "重心稳定¦Balanced" );
            draw.AddText( low + new Vector2( 12 * s, -ImGui.GetTextLineHeight() / 2 ), colour, text );
        }
    }

    /// <summary>The check of the whole motion: feet sliding and through the ground, off balance; a click goes there.</summary>
    private void FeetCard( ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        if( ShowCard == "feet" ) ImGui.SetNextItemOpen( true );
        var open = ImGui.CollapsingHeader( $"{FontAwesomeIcon.ShoePrints.ToIconString()}  {Gui.T( "落地检查¦Feet and balance" )}###feetcheck" );
        if( ShowCard == "feet" ) { ImGui.SetScrollHereY( 0 ); ShowCard = null; }
        if( !open ) return;
        var s = ImGuiHelpers.GlobalScale;
        ImGui.PushTextWrapPos( 0 );
        ImGui.TextDisabled( Gui.T( "找出踩在地上却在滑的脚（滑步）、穿进地面的脚，以及双脚着地时重心长时间偏出支撑范围的地方。有播放范围时只查范围内¦Finds planted feet that slide, feet through the ground, and the centre of mass staying outside the feet while both are down. Only the play range when one is set" ) );
        ImGui.PopTextWrapPos();
        BalanceButton();
        ImGui.SameLine();
        var player = preview.PlayingSkill;
        if( Modern.Primary( Checking ? FontAwesomeIcon.Spinner : FontAwesomeIcon.Search, Checking ? "检查中…¦Checking…" : "检查整段动作¦Check the motion", Modern.Blue, !Checking && Planting == null && player != null && Playback.Host is { Length: > 0 } ) && player != null ) CheckMotion( player, caster, skeleton );
        if( player == null && ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "播放一个技能或动作后才能检查整段¦Play a skill or animation to check it" );
        if( CheckNote.Length > 0 ) {
            ImGui.PushTextWrapPos( 0 );
            Gui.TextDisabled( CheckNote );
            ImGui.PopTextWrapPos();
        }
        if( Findings.Count == 0 ) return;
        PlantButton( player, caster, skeleton );
        var height = Math.Min( Findings.Count, 8 ) * ImGui.GetTextLineHeightWithSpacing() + 8 * s;
        if( ImGui.BeginChild( "##findings", new Vector2( -1, height ), ImGuiChildFlags.Borders ) ) {
            for( var i = 0; i < Findings.Count; i++ ) {
                var f = Findings[i];
                var sideName = f.Side >= 0 && f.Side < SideNames.Length ? Gui.T( SideNames[f.Side] ) : Gui.T( "脚¦Foot" );
                var (icon, colour, what) = f.Kind switch {
                    PoseBalance.Problem.Slide => (FontAwesomeIcon.ArrowsAltH, Modern.Amber, Gui.T( $"{sideName} 滑步 {f.Worst * 100:0} cm¦{sideName} slides {f.Worst * 100:0} cm" )),
                    PoseBalance.Problem.Through => (FontAwesomeIcon.LevelDownAlt, Modern.Red, Gui.T( $"{sideName} 穿地 {f.Worst * 100:0} cm¦{sideName} {f.Worst * 100:0} cm through the ground" )),
                    _ => (FontAwesomeIcon.BalanceScale, Modern.Purple, Gui.T( $"重心偏出 {f.Worst * 100:0} cm¦Off balance by {f.Worst * 100:0} cm" )),
                };
                ImGui.PushID( i );
                using( global::Dalamud.Interface.Utility.Raii.ImRaii.PushFont( global::Dalamud.Interface.UiBuilder.IconFont ) ) ImGui.TextColored( colour, icon.ToIconString() );
                ImGui.SameLine();
                if( ImGui.Selectable( $"{what}  ·  {Gui.T( $"第 {f.From}–{f.To} 帧¦frames {f.From}–{f.To}" )}" ) ) {
                    if( Playback.Host is { } at ) { at.Playing = false; at.Seek( f.From ); }
                    ShowBalance = true;
                    if( f.Side >= 0 && f.Side < PoseBalance.Sides.Length ) Choose( $"j_asi_d_{PoseBalance.Sides[f.Side]}", false );
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( f.Kind == PoseBalance.Problem.Balance
                    ? "点一下跳到那一帧。调整腰（j_kosi / n_hara）的位置，让重心回到两脚之间¦Click to go there. Move the hips (j_kosi / n_hara) so the centre comes back between the feet"
                    : f.Kind == PoseBalance.Problem.Slide ? "点一下跳到那一帧并选中这只脚。右键可以只钉住这一段¦Click to go there and choose the foot. Right click to pin only this stretch"
                    : "点一下跳到那一帧并选中这只脚。可以在“IK / FK”里用常驻 IK 把脚钉在地上，或者在那几帧给脚打关键帧¦Click to go there and choose the foot. Pin it to the ground with the always-on IK under IK / FK, or key the foot on those frames" );
                if( f.Kind == PoseBalance.Problem.Slide && player != null && ImGui.BeginPopupContextItem( "##one" ) ) {
                    if( Gui.Selectable( "只钉住这一段¦Pin only this stretch", false, Planting == null && !Checking ? 0 : ImGuiSelectableFlags.Disabled ) ) Plant( player, caster, skeleton, [f] );
                    ImGui.EndPopup();
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
    }
}
