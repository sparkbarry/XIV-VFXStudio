using Dalamud.Interface.Utility;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>The button beside "send to game" that says where an effect plays there and whether it loops, with a small menu to choose.</summary>
internal sealed class GameStagingMenu {
    private static readonly (string Place, string Name, string Help)[] Places = [
        ("self", "自己身上¦On me", "跟着你的角色走¦Follows your character"),
        ("target", "目标身上¦On my target", "先在游戏里选中一个目标，特效会跟着它走¦Target someone in the game first; the effect follows them"),
        ("ground", "地面¦On the ground", "放在角色现在站的位置，走开后留在原地¦Put where your character stands now; stays when you walk away"),
    ];

    private string Place = "self";
    private bool Loop, OwnInterval;
    private float Every = 3;

    private string PlaceName => Places.First( p => p.Place == Place ).Name;

    /// <summary>The button: the choice made, so that it shows without opening.</summary>
    public string Label {
        get {
            var name = PlaceName.Split( '¦' );
            return $"放在{name[0]}{( Loop ? "，循环" : "" )}…¦Play {char.ToLowerInvariant( name[1][0] )}{name[1][1..]}{( Loop ? ", looping" : "" )}…";
        }
    }

    public static string Words( EffectStaging staging ) => Places.First( p => p.Place == staging.Place ).Name.Split( '¦' )[0] + ( staging.Loop ? "，循环" : "" );

    /// <summary>What was chosen, for an effect: without an interval of one's own it repeats when it is over.</summary>
    public EffectStaging For( AvfxFile? file, bool stay ) {
        double? every = !Loop ? null : OwnInterval ? Math.Round( Math.Clamp( Every, EffectStaging.Shortest, EffectStaging.Longest ), 2 ) : file == null ? null : EffectStaging.SecondsOf( file );
        return new( Place, Loop, every, stay );
    }

    public void Draw() {
        if( ImGui.Button( $"{Gui.T( Label )}###gamestaging" ) ) ImGui.OpenPopup( "##gamestagingmenu" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "单独的特效在游戏里放在哪里、要不要循环；技能和动作总是在自己身上播放一次¦Where an effect on its own plays in the game, and whether it loops; skills and animations always play once on your character" );
        if( !ImGui.BeginPopup( "##gamestagingmenu" ) ) return;
        DrawItems();
        ImGui.EndPopup();
    }

    /// <summary>The choices, in the button's menu or the top bar's.</summary>
    public void DrawItems() {
        Gui.TextDisabled( "特效在游戏里放在哪里¦Where the effect plays in the game" );
        foreach( var (place, name, help) in Places ) {
            if( Gui.RadioButton( name, Place == place ) ) Place = place;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( help );
        }
        ImGui.Separator();
        Gui.Checkbox( "循环播放，直到点“停止”¦Loop until Stop", ref Loop );
        ImGui.BeginDisabled( !Loop );
        if( Gui.RadioButton( "放完一遍就重来¦Again when it is over", !OwnInterval ) ) OwnInterval = false;
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "按预览里的长度计算；本来就不会结束的特效不会重来¦By its length in the preview; an effect that never ends is not started again" );
        if( Gui.RadioButton( "固定间隔¦Every", OwnInterval ) ) OwnInterval = true;
        ImGui.SameLine();
        ImGui.SetNextItemWidth( 90 * ImGuiHelpers.GlobalScale );
        if( Gui.DragFloat( "##every", ref Every, 0.05f, ( float )EffectStaging.Shortest, ( float )EffectStaging.Longest, "%.1f 秒¦%.1f s" ) ) OwnInterval = true;
        ImGui.EndDisabled();
        ImGui.Separator();
        Gui.TextDisabled( Gui.Modern ? "下次点“在游戏里试”时生效¦Takes effect with the next Try in game" : "下次点“发送到游戏”时生效¦Takes effect with the next Send to game" );
    }
}
