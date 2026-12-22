using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The bone panel for what is not a person: the bones as they hang from each other, to fold and unfold.</summary>
internal sealed partial class PoseWindow {
    private Standalone.Core.HavokSkeleton? TreeFor;
    private List<int>[] TreeChildren = [];
    /// <summary>The chosen bone the tree was last opened to.</summary>
    private string? TreeAt;
    /// <summary>Every branch, or those under one bone, open or shut in the next frame.</summary>
    private (int From, bool Open)? TreeFold;

    private void BoneTree( Standalone.Core.HavokSkeleton skeleton, float height ) {
        if( TreeFor != skeleton ) {
            TreeFor = skeleton;
            TreeChildren = [.. Enumerable.Range( 0, skeleton.Count ).Select( _ => new List<int>() )];
            for( var i = 0; i < skeleton.Count; i++ ) if( skeleton.Parents[i] >= 0 ) TreeChildren[skeleton.Parents[i]].Add( i );
            TreeAt = null;
        }
        Gui.TextDisabled( $"{skeleton.Count} 根骨骼¦{skeleton.Count} bones" );
        ImGui.SameLine();
        if( Gui.SmallButton( "全部展开¦Unfold all" ) ) TreeFold = (-1, true);
        ImGui.SameLine();
        if( Gui.SmallButton( "全部收起¦Fold all" ) ) TreeFold = (-1, false);

        // Chosen elsewhere (in the preview, the timeline): the branches over it open, and it scrolls into sight
        var wanted = Bone != TreeAt && Bone != null ? skeleton.IndexOf( Bone ) : -1;
        TreeAt = Bone;
        var over = new HashSet<int>();
        for( var b = wanted; b >= 0; b = skeleton.Parents[b] ) over.Add( b );
        var fold = TreeFold is { } asked ? (Bones: asked.From < 0 ? null : Hanging( skeleton, asked.From ).ToHashSet(), asked.Open) : default((HashSet<string>? Bones, bool Open)?);
        TreeFold = null;

        ImGui.BeginChild( "##tree", new Vector2( 0, height ), ImGuiChildFlags.Borders );
        for( var i = 0; i < skeleton.Count; i++ ) if( skeleton.Parents[i] < 0 ) Branch( skeleton, i, 0, wanted, over, fold );
        ImGui.EndChild();
        PanelName( skeleton );
        WaitingBones();
        OwnGroups( skeleton );
    }

    private void Branch( Standalone.Core.HavokSkeleton skeleton, int bone, int deep, int wanted, HashSet<int> over, (HashSet<string>? Bones, bool Open)? fold ) {
        var s = ImGuiHelpers.GlobalScale;
        var (name, children) = (skeleton.Names[bone], TreeChildren[bone]);
        if( fold is { } all && ( all.Bones == null ? deep > 0 || all.Open : all.Bones.Contains( name ) ) ) ImGui.SetNextItemOpen( all.Open );
        if( bone != wanted && over.Contains( bone ) ) ImGui.SetNextItemOpen( true );
        var chosen = Chosen.Contains( name );
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ( deep < 3 || skeleton.Count <= 40 ? ImGuiTreeNodeFlags.DefaultOpen : 0 ) | ( children.Count == 0 ? ImGuiTreeNodeFlags.Leaf : 0 ) | ( chosen ? ImGuiTreeNodeFlags.Selected : 0 );
        // Its left blue, its right orange, as in the preview
        var side = PoseTools.IsLeft( name ) ? 0xFFF0A860u : PoseTools.IsRight( name ) ? 0xFF60A0F0u : 0xFFD8D8D8u;
        ImGui.PushStyleColor( ImGuiCol.Text, chosen ? 0xFF30E0FFu : side );
        var open = ImGui.TreeNodeEx( $"{BoneNames.Full( name )}###{bone}", flags );
        ImGui.PopStyleColor();
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var draw = ImGui.GetWindowDrawList();
        if( ViewOver == name ) draw.AddRect( min, max, 0xFFFFFFFF, 3 * s );
        if( PoseLayer.Bones.ContainsKey( name ) ) draw.AddCircleFilled( new Vector2( max.X - 8 * s, ( min.Y + max.Y ) / 2 ), 3.2f * s, Playback.RecordColor );
        if( bone == wanted ) ImGui.SetScrollHereY();
        if( ImGui.IsItemHovered() ) {
            PanelOver = [name];
            if( children.Count > 0 ) Gui.SetTooltip( "单击选中，Ctrl 加选，双击连同下面的一串，右键有更多¦Click chooses, Ctrl adds, double click takes what hangs from it, right click for more" );
        }
        if( ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen() ) {
            if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) ChooseAll( Hanging( skeleton, bone ), ImGui.GetIO().KeyCtrl, true );
            else Choose( name, ImGui.GetIO().KeyCtrl, reveal: false );
            TreeAt = Bone; // it is in sight already
        }
        if( ImGui.BeginPopupContextItem( $"##branch{bone}" ) ) {
            if( Gui.MenuItem( "选中它和下面的一串¦Choose it and what hangs from it" ) ) { ChooseAll( Hanging( skeleton, bone ), false, true ); TreeAt = Bone; }
            if( Gui.MenuItem( "展开下面全部¦Unfold everything below", "", false, children.Count > 0 ) ) TreeFold = (bone, true);
            if( Gui.MenuItem( "收起下面全部¦Fold everything below", "", false, children.Count > 0 ) ) TreeFold = (bone, false);
            if( Gui.MenuItem( "清除这一串的关键帧¦Clear the keys of all these" ) ) { PoseLayer.Remember(); foreach( var b in Hanging( skeleton, bone ) ) PoseLayer.Clear( b ); Changed(); }
            ImGui.EndPopup();
        }
        if( !open ) return;
        foreach( var child in children ) Branch( skeleton, child, deep + 1, wanted, over, fold );
        ImGui.TreePop();
    }

    private static string[] Hanging( Standalone.Core.HavokSkeleton skeleton, int bone ) {
        var inside = new HashSet<int> { bone };
        for( var i = bone + 1; i < skeleton.Count; i++ ) if( inside.Contains( skeleton.Parents[i] ) ) inside.Add( i );
        return [.. inside.Order().Select( i => skeleton.Names[i] )];
    }
}
