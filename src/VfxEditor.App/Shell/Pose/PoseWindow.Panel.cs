using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The bone panel: a person in buttons that stay where they are, whichever way the preview looks. The places come from
/// <see cref="BoneLayout"/>; here they are drawn, clicked, dragged over and searched.
/// </summary>
internal sealed partial class PoseWindow {
    private BoneLayout.Page PanelPage = BoneLayout.Page.Body;
    /// <summary>The map of before, with the bones where they are in the character.</summary>
    private bool RealPlaces;
    /// <summary>What the mouse is over in the panel, shown in the preview, and the other way round.</summary>
    private string[] PanelOver = [];
    private string? ViewOver;
    private Vector2? BoxFrom;
    private bool BoxMoved;

    private (Standalone.Core.HavokSkeleton Skeleton, BoneLayout.Page Page, float Width, float Scale, bool Chinese) MapFor;
    private BoneLayout.Map? MapNow;

    /// <summary>Whether a bone is on the page in front, in the panel that is used.</summary>
    private bool Shows( string bone ) => Gui.Modern && !RealPlaces ? !Person || BoneLayout.PageOf( bone ) == PanelPage : PoseTools.OnPage( bone, Page );
    private bool Person => Skeleton is { } skeleton && ( PersonFor.Skeleton == skeleton ? PersonFor.Is : ( PersonFor = (skeleton, BoneLayout.IsPerson( skeleton )) ).Is );
    private (Standalone.Core.HavokSkeleton? Skeleton, bool Is) PersonFor;

    private static uint SideColour( int side ) => side < 0 ? 0xFFB06A2Cu : side > 0 ? 0xFF2C66B4u : 0xFF5A5C62u;

    private void BonePanel( ActorRig caster, Standalone.Core.HavokSkeleton skeleton, float height ) {
        PanelOver = [];
        PanelSearch( skeleton );
        if( Query.Length > 0 || KeyedOnly ) { Found( skeleton, height ); return; }
        if( !Person ) { BoneTree( skeleton, height ); return; }
        PanelPages();
        if( RealPlaces ) {
            Pages();
            BodyMap( caster, skeleton, Math.Max( 185 * ImGuiHelpers.GlobalScale, height - 3 * ImGui.GetFrameHeightWithSpacing() ) );
            return;
        }
        PanelMap( skeleton, height );
        PanelName( skeleton );
        WaitingBones();
        OwnGroups( skeleton );
    }

    // ===== Over the map =====

    private void PanelSearch( Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth( ImGui.GetContentRegionAvail().X - 2 * ImGui.GetFrameHeight() - 14 * s );
        Gui.InputTextWithHint( "##panelquery", $"{FontAwesomeIcon.Search.ToIconString()}  {Gui.T( "搜索骨骼：手、裙、j_te…¦Search bones: hand, j_te…" )}", ref Query, 64 );
        if( ImGui.IsItemFocused() && ImGui.IsKeyPressed( ImGuiKey.Enter ) && Query.Length > 0 && skeleton.Names.FirstOrDefault( n => BoneNames.Matches( n, Query ) ) is { } first ) { Choose( first, false ); Query = ""; }
        ImGui.SameLine( 0, 4 * s );
        if( Modern.Icon( FontAwesomeIcon.Circle, "只看改过的骨骼¦Only the bones that were posed", "keyedonly", KeyedOnly ? Modern.Red : Modern.Grey ) ) KeyedOnly = !KeyedOnly;
        ImGui.SameLine( 0, 2 * s );
        if( Modern.Icon( RealPlaces ? FontAwesomeIcon.User : FontAwesomeIcon.StreetView, RealPlaces ? "回到按钮面板¦Back to the buttons" : "换成按实际位置画的骨骼图¦The map with the bones where they really are", "realplaces", RealPlaces ? Modern.Blue : Modern.Grey ) ) RealPlaces = !RealPlaces;
    }

    private void PanelPages() {
        if( RealPlaces ) return;
        var s = ImGuiHelpers.GlobalScale;
        var width = ( ImGui.GetContentRegionAvail().X - 9 * s ) / 4;
        foreach( var (page, name) in new[] { (BoneLayout.Page.Body, "身体¦Body"), (BoneLayout.Page.Face, "脸¦Face"), (BoneLayout.Page.Chains, "头发衣物¦Hair, cloth"), (BoneLayout.Page.More, "更多¦More") } ) {
            if( page != BoneLayout.Page.Body ) ImGui.SameLine( 0, 3 * s );
            if( Segment( name, PanelPage == page, width ) ) PanelPage = page;
            // A page that is not in front says when something is chosen on it
            if( PanelPage != page && Chosen.Any( b => BoneLayout.PageOf( b ) == page ) ) ImGui.GetWindowDrawList().AddCircleFilled( new Vector2( ImGui.GetItemRectMax().X - 6 * s, ImGui.GetItemRectMin().Y + 6 * s ), 3 * s, 0xFF30E0FF );
        }
    }

    private static bool Segment( string text, bool on, float width ) {
        ImGui.PushStyleColor( ImGuiCol.Button, on ? Gui.Accent : Gui.AeInputBg );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, on ? Gui.AeBlueActive : new Vector4( 0.27f, 0.27f, 0.27f, 1 ) );
        ImGui.PushStyleColor( ImGuiCol.Text, on ? new Vector4( 1, 1, 1, 1 ) : new Vector4( 0.78f, 0.78f, 0.78f, 1 ) );
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 2, 4 ) * ImGuiHelpers.GlobalScale );
        var hit = ImGui.Button( $"{Fit( Gui.T( text ), width )}###{text}", new Vector2( width, 0 ) );
        ImGui.PopStyleVar();
        ImGui.PopStyleColor( 3 );
        return hit;
    }

    private static string Fit( string text, float width ) => global::VfxEditor.Standalone.Editor.Pages.Fit( text, width - 4 * ImGuiHelpers.GlobalScale );

    // ===== The map =====

    private void PanelMap( Standalone.Core.HavokSkeleton skeleton, float height ) {
        var s = ImGuiHelpers.GlobalScale;
        // Buttons as wide as the column; the bar of a long page beside them
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.BeginChild( "##bonemap", new Vector2( 0, height ), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar );
        var room = PanelPage == BoneLayout.Page.Body ? width : width - ImGui.GetStyle().ScrollbarSize - 2 * s;
        var wanted = (skeleton, PanelPage, room, s, Gui.Chinese);
        if( MapNow == null || MapFor != wanted ) (MapFor, MapNow) = (wanted, BoneLayout.Of( skeleton, PanelPage, room, s, label => ImGui.CalcTextSize( Gui.T( label ) ).X ));
        var map = MapNow;
        var corner = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton( "##panelmap", new Vector2( map.Size.X, Math.Max( map.Size.Y, 1 ) ) );
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var mouse = ImGui.GetMousePos();
        var io = ImGui.GetIO();
        var under = hovered && !BoxMoved ? map.Buttons.FirstOrDefault( b => Inside( b, corner, mouse ) ) : null;

        foreach( var (text, at) in map.Words ) draw.AddText( corner + at, 0xFFA0A4AA, Gui.T( text ) );
        var box = BoxFrom is { } start && BoxMoved ? (Min: Vector2.Min( start, mouse ), Max: Vector2.Max( start, mouse )) : default;
        foreach( var button in map.Buttons ) DrawBoneButton( draw, button, corner, button == under, BoxMoved && Crosses( button, corner, box.Min, box.Max ) );

        if( under != null ) {
            PanelOver = under.Bones;
            Gui.SetTooltip( under.Bone is { } bone ? $"{BoneNames.Full( bone )}{( ExtraBones.Contains( bone ) ? Gui.T( "  （原版骨架没有，游戏里要装这个骨架模组才会动）¦  (not in the game's skeleton; needs the skeleton mod in the game)" ) : "" )}\n{Gui.T( "单击选中，Ctrl 加选，双击连同下面的一串，拖框多选¦Click chooses, Ctrl adds, double click takes the chain below, drag a box for several" )}"
                : $"{Gui.T( under.Label )}  {Gui.T( $"{under.Bones.Length} 根骨骼¦{under.Bones.Length} bones" )}" );
        }
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) (BoxFrom, BoxMoved) = (mouse, false);
        if( BoxFrom is not { } from ) { ImGui.EndChild(); return; }
        if( Vector2.Distance( from, mouse ) > 5 * s ) BoxMoved = true;
        if( BoxMoved ) {
            draw.AddRectFilled( box.Min, box.Max, 0x3030E0FF );
            draw.AddRect( box.Min, box.Max, 0xFF30E0FF );
        }
        if( ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) { ImGui.EndChild(); return; }
        if( BoxMoved ) {
            var caught = map.Buttons.Where( b => b.Bone != null && Crosses( b, corner, box.Min, box.Max ) ).Select( b => b.Bone ).ToArray();
            ChooseAll( caught, io.KeyCtrl );
        }
        else if( map.Buttons.FirstOrDefault( b => Inside( b, corner, from ) ) is { } hit ) {
            var twice = LastPress.Button == hit.Label && ImGui.GetTime() - LastPress.At < io.MouseDoubleClickTime;
            LastPress = (hit.Label, ImGui.GetTime());
            if( hit.Bone is not { } bone ) ChooseAll( hit.Bones, io.KeyCtrl, hit.Together );
            else if( twice ) ChooseAll( BoneLayout.Below( skeleton, bone ), io.KeyCtrl, true );
            else Choose( bone, io.KeyCtrl );
        }
        else if( !io.KeyCtrl ) Chosen.Clear(); // beside the buttons
        (BoxFrom, BoxMoved) = (null, false);
        ImGui.EndChild();
    }

    private (string Button, double At) LastPress = ("", -1);

    private static bool Inside( BoneLayout.Button b, Vector2 corner, Vector2 p ) => p.X >= corner.X + b.At.X && p.Y >= corner.Y + b.At.Y && p.X < corner.X + b.At.X + b.Size.X && p.Y < corner.Y + b.At.Y + b.Size.Y;
    private static bool Crosses( BoneLayout.Button b, Vector2 corner, Vector2 min, Vector2 max ) => corner.X + b.At.X < max.X && corner.X + b.At.X + b.Size.X > min.X && corner.Y + b.At.Y < max.Y && corner.Y + b.At.Y + b.Size.Y > min.Y;

    private void DrawBoneButton( ImDrawListPtr draw, BoneLayout.Button button, Vector2 corner, bool over, bool caught ) {
        var s = ImGuiHelpers.GlobalScale;
        var (min, max) = (corner + button.At, corner + button.At + button.Size);
        var chosen = button.Bones.All( Chosen.Contains );
        var several = button.Bone == null;
        over |= caught || ViewOver != null && button.Bone == ViewOver;
        var side = SideColour( button.Side );
        var fill = chosen ? 0xFF30E0FFu : several ? 0xFF2A2B2Fu : side;
        draw.AddRectFilled( min, max, fill, 5 * s );
        if( over && !chosen ) draw.AddRectFilled( min, max, 0x40FFFFFF, 5 * s );
        draw.AddRect( min, max, over ? 0xFFFFFFFF : several ? side | 0xFF000000 : 0x50000000, 5 * s, ImDrawFlags.None, ( over ? 1.6f : 1f ) * s );
        if( button.Bone != null && button.Bone == Bone && Chosen.Count > 1 ) draw.AddRect( min + new Vector2( 2 * s ), max - new Vector2( 2 * s ), 0xFF101010, 4 * s, ImDrawFlags.None, 1.5f * s ); // the one the fields show
        var text = Fit( Gui.T( button.Label ), button.Size.X );
        var size = ImGui.CalcTextSize( text );
        draw.AddText( min + ( button.Size - size ) / 2, chosen ? 0xFF101010 : 0xFFF0F0F0, text );
        if( button.Bone != null && ExtraBones.Contains( button.Bone ) ) draw.AddRectFilled( new Vector2( min.X + 5 * s, max.Y - 4 * s ), new Vector2( max.X - 5 * s, max.Y - 2 * s ), 0xFFFFD060, s ); // only a skeleton mod has it
        if( button.Bones.Any( PoseLayer.Bones.ContainsKey ) ) draw.AddCircleFilled( new Vector2( max.X - 5 * s, min.Y + 5 * s ), 3.2f * s, Playback.RecordColor );
    }

    /// <summary>What is under the mouse, else what is chosen, by both its names.</summary>
    private void PanelName( Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        var bone = PanelOver.Length == 1 ? PanelOver[0] : ViewOver ?? Bone;
        ImGui.AlignTextToFramePadding();
        if( bone == null ) { Gui.TextDisabled( "点一个部位选中骨骼¦Click a part to choose its bone" ); return; }
        ImGui.TextUnformatted( BoneNames.Of( bone ) ?? bone );
        if( BoneNames.Of( bone ) != null ) {
            ImGui.SameLine( 0, 8 * s );
            ImGui.PushFont( ImGui.GetFont(), ImGui.GetFontSize() * 0.85f );
            ImGui.TextDisabled( bone );
            ImGui.PopFont();
        }
        if( Chosen.Count > 1 ) { ImGui.SameLine( 0, 8 * s ); Gui.TextDisabled( $"共选 {Chosen.Count} 根¦{Chosen.Count} chosen" ); }
    }

    // ===== Lists =====

    /// <summary>What the search or "only posed" finds, the names people use first.</summary>
    private void Found( Standalone.Core.HavokSkeleton skeleton, float height ) {
        ImGui.BeginChild( "##found", new Vector2( 0, height + ImGui.GetFrameHeightWithSpacing() ), ImGuiChildFlags.Borders );
        var any = false;
        for( var i = 0; i < skeleton.Count; i++ ) {
            var name = skeleton.Names[i];
            if( KeyedOnly && !PoseLayer.Bones.ContainsKey( name ) || Query.Length > 0 && !BoneNames.Matches( name, Query ) ) continue;
            any = true;
            BoneRow( name, $"{i}" );
        }
        foreach( var name in PoseLayer.Bones.Keys.Where( Lacks ).Where( n => Query.Length == 0 || BoneNames.Matches( n, Query ) ) ) {
            any = true;
            Gui.TextDisabled( $"{BoneNames.Full( name )}（这个骨架没有）¦{BoneNames.Full( name )} (not in this skeleton)" );
        }
        if( !any ) Gui.TextDisabled( Query.Length > 0 ? "没有找到这样的骨骼¦No such bone" : "还没有改过任何骨骼¦No bone has been posed yet" );
        ImGui.EndChild();
    }

    private unsafe void BoneRow( string name, string id ) {
        var s = ImGuiHelpers.GlobalScale;
        if( ImGui.Selectable( $"{BoneNames.Of( name ) ?? name}##{id}", Chosen.Contains( name ) ) ) Choose( name, ImGui.GetIO().KeyCtrl, reveal: false );
        if( ImGui.IsItemHovered() ) PanelOver = [name];
        var draw = ImGui.GetWindowDrawList();
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        if( PoseLayer.Bones.ContainsKey( name ) ) draw.AddCircleFilled( new Vector2( max.X - 8 * s, ( min.Y + max.Y ) / 2 ), 3.2f * s, Playback.RecordColor );
        if( BoneNames.Of( name ) == null ) return;
        var small = ImGui.GetFontSize() * 0.85f;
        var width = ImGui.CalcTextSize( name ).X * 0.85f;
        draw.AddText( ImGui.GetFont(), small, new Vector2( max.X - width - 18 * s, min.Y + ( max.Y - min.Y - small ) / 2 ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), name );
    }

    /// <summary>Bones that are not a person's, as they hang from each other.</summary>
    private void BoneTree( Standalone.Core.HavokSkeleton skeleton, float height ) {
        ImGui.BeginChild( "##tree", new Vector2( 0, height + ImGui.GetFrameHeightWithSpacing() ), ImGuiChildFlags.Borders );
        void Node( int i, int deep ) {
            var children = Enumerable.Range( i + 1, skeleton.Count - i - 1 ).Where( c => skeleton.Parents[c] == i ).ToList();
            var name = skeleton.Names[i];
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ( deep < 2 ? ImGuiTreeNodeFlags.DefaultOpen : 0 ) | ( children.Count == 0 ? ImGuiTreeNodeFlags.Leaf : 0 ) | ( Chosen.Contains( name ) ? ImGuiTreeNodeFlags.Selected : 0 );
            var open = ImGui.TreeNodeEx( $"{( PoseLayer.Bones.ContainsKey( name ) ? "● " : "" )}{BoneNames.Full( name )}###{i}", flags );
            if( ImGui.IsItemHovered() ) PanelOver = [name];
            if( ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen() ) {
                if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) ChooseAll( Hanging( skeleton, i ), ImGui.GetIO().KeyCtrl, true );
                else Choose( name, ImGui.GetIO().KeyCtrl, reveal: false );
            }
            if( !open ) return;
            foreach( var child in children ) Node( child, deep + 1 );
            ImGui.TreePop();
        }
        for( var i = 0; i < skeleton.Count; i++ ) if( skeleton.Parents[i] < 0 ) Node( i, 0 );
        ImGui.EndChild();
    }

    private static string[] Hanging( Standalone.Core.HavokSkeleton skeleton, int bone ) {
        var inside = new HashSet<int> { bone };
        for( var i = bone + 1; i < skeleton.Count; i++ ) if( inside.Contains( skeleton.Parents[i] ) ) inside.Add( i );
        return [.. inside.Order().Select( i => skeleton.Names[i] )];
    }

    // ===== Choosing several =====

    /// <param name="together">Whether they turn together from now on; null leaves that as it is.</param>
    private void ChooseAll( IReadOnlyCollection<string> bones, bool add, bool? together = null ) {
        if( !add ) Chosen.Clear();
        else if( bones.Count > 0 && bones.All( Chosen.Contains ) ) { Chosen.RemoveAll( bones.Contains ); return; }
        foreach( var bone in bones ) if( !Chosen.Contains( bone ) ) Chosen.Add( bone );
        if( bones.Count > 1 && !add && together is { } link ) Together = link;
        if( Chosen.Count > 0 ) ShowProps();
    }

    // ===== The user's own groups =====

    private static string GroupsFile => Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "bone-groups.json" );
    private Dictionary<string, string[]>? ownGroups;
    private Dictionary<string, string[]> Own {
        get {
            if( ownGroups != null ) return ownGroups;
            try { if( File.Exists( GroupsFile ) ) ownGroups = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>( File.ReadAllText( GroupsFile ) ); }
            catch( Exception e ) { global::VfxEditor.Dalamud.Error( e, "Bone groups" ); }
            return ownGroups ??= [];
        }
    }
    private string NewGroup = "";

    private void SaveGroups() {
        try { File.WriteAllText( GroupsFile, System.Text.Json.JsonSerializer.Serialize( Own, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) ); }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private void OwnGroups( Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        foreach( var (name, bones) in Own.ToList() ) {
            var there = bones.Where( b => skeleton.IndexOf( b ) >= 0 ).ToArray();
            ImGui.BeginDisabled( there.Length == 0 );
            if( CompactPill( $"{name}¦{name}###own{name}", there.Length > 0 && there.All( Chosen.Contains ) ) ) ChooseAll( there, ImGui.GetIO().KeyCtrl, true );
            ImGui.EndDisabled();
            if( ImGui.IsItemHovered() ) { PanelOver = there; Gui.SetTooltip( $"{there.Length} 根骨骼，右键删除¦{there.Length} bones; right click to delete" ); }
            if( ImGui.BeginPopupContextItem( $"##groupmenu{name}" ) ) {
                if( Gui.MenuItem( "改成现在选中的骨骼¦Make it the bones chosen now", "", false, Chosen.Count > 0 ) ) { Own[name] = [.. Chosen]; SaveGroups(); }
                if( Gui.MenuItem( "删除这个分组¦Delete this group" ) ) { Own.Remove( name ); SaveGroups(); }
                ImGui.EndPopup();
            }
            Modern.Flow( 90 * s );
        }
        ImGui.BeginDisabled( Chosen.Count == 0 );
        if( CompactPill( $"{FontAwesomeIcon.Plus.ToIconString()} 存为分组¦Save group###addgroup", false ) ) { NewGroup = ""; ImGui.OpenPopup( "##newgroup" ); }
        ImGui.EndDisabled();
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "把选中的骨骼存成一个按钮，以后一次点选¦Keeps the chosen bones as a button, to choose them in one click" );
        if( !ImGui.BeginPopup( "##newgroup" ) ) return;
        if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth( 180 * s );
        var enter = ImGui.InputTextWithHint( "##groupname", Gui.T( "分组名¦Name" ), ref NewGroup, 32, ImGuiInputTextFlags.EnterReturnsTrue );
        ImGui.SameLine();
        if( ( Gui.Button( "保存¦Save" ) || enter ) && NewGroup.Trim().Length > 0 ) {
            Own[NewGroup.Trim()] = [.. Chosen];
            SaveGroups();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
}
