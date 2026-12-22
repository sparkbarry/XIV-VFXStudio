using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// In the gear workspace the window is the left column: what is worked on in one line, its parts below, and the part that is open
// beside the preview marked among them
internal sealed unsafe partial class ModelSwapWindow {
    /// <summary>Opens a part beside the preview, in its editor or, for a picture, in the viewer.</summary>
    public Action<ModelSwap.Part>? OpenPart;
    /// <summary>The game paths with changes in an editor that are not saved.</summary>
    public Func<IReadOnlySet<string>> Unsaved = () => new HashSet<string>();
    /// <summary>Whether the preview shows the piece without the character.</summary>
    public (Func<bool> Get, Action<bool> Set)? Only;

    private string Opened = "", Wanted = "";
    private bool Reveal;
    private IReadOnlySet<string> Changed = new HashSet<string>();
    private double ChangedAt;

    public ModelSwap.Thing? Chosen => Target;

    /// <summary>Whether the file is one of the thing's, by its path.</summary>
    public bool Owns( string path ) => Target is { } thing && ( Parts.Any( p => p.Path.Equals( path, StringComparison.OrdinalIgnoreCase ) ) || path.StartsWith( ModelSwap.Folder( thing ), StringComparison.OrdinalIgnoreCase ) );

    /// <summary>Goes to a thing as if it had been picked in the list.</summary>
    public void GoTo( ModelSwap.Thing thing ) {
        if( Target?.Key == thing.Key ) return;
        (Kind, SourceKind, Target, Source, PickingSource, Local, Status, ListedFor, Opened) = (thing.Kind, thing.Kind, null, null, false, true, "", "", "");
        Choose( thing );
    }

    /// <summary>Marks the part a file is, choosing the thing it belongs to first when another one is there.</summary>
    public void Select( string gamePath ) => (Wanted, Reveal) = (gamePath.Replace( '\\', '/' ).ToLowerInvariant(), true);

    // The list of things may still be read when a part is asked for
    private void TakeWanted() {
        if( Wanted.Length == 0 || Reading?.IsCompletedSuccessfully != true ) return;
        if( !Owns( Wanted ) && ModelSwap.Guess( Wanted ) is { } thing ) GoTo( thing );
        if( Target != null && Owns( Wanted ) ) Opened = Wanted;
        Wanted = "";
    }

    /// <summary>What is worked on, in one line: a click on it picks another.</summary>
    private void Header( ModelSwap.Thing thing ) {
        var side = 36 * S;
        var top = ImGui.GetCursorScreenPos();
        var at = ImGui.GetCursorPos();
        var wide = ImGui.GetContentRegionAvail().X;
        var button = Modern.Width( "换一件¦Another", true );
        LocalFiles.Picture( thing, side );
        var room = wide - side - button - 20 * S;
        ImGui.PushClipRect( top, top + new Vector2( side + 10 * S + room, side ), true );
        ImGui.SetCursorPos( at + new Vector2( side + 10 * S, 0 ) );
        ImGui.TextUnformatted( thing.Name );
        ImGui.SetCursorPos( at + new Vector2( side + 10 * S, side - ImGui.GetTextLineHeight() ) );
        ImGui.TextDisabled( $"{Gui.T( NameOf( thing.Kind ) )}  {thing.Code}" );
        ImGui.PopClipRect();
        if( ImGui.IsMouseHoveringRect( top, top + new Vector2( side + room, side ) ) && ImGui.IsWindowHovered() ) ImGui.SetTooltip( $"{thing.Name}  {thing.Number}" );
        ImGui.SetCursorPos( at + new Vector2( wide - button, 2 * S ) );
        if( Modern.Secondary( FontAwesomeIcon.Search, "换一件¦Another" ) ) (PickingSource, Focus, Target, Source, Status, Query, Local) = (false, true, null, null, "", "", true);
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "选另一件装备、宠物或坐骑来改。已经改了的留着¦Pick another piece of gear, minion or mount to work on. What has been changed stays" );
        ImGui.SetCursorPos( at + new Vector2( 0, side + 6 * S ) );
        ImGui.Dummy( Vector2.Zero );
        if( Target == null ) return;
        if( Only is { } only && !thing.Creature ) {
            var on = only.Get();
            if( Gui.Checkbox( "只看这件¦Only this piece", ref on ) ) only.Set( on );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "预览里只显示这一件，不显示角色¦The preview shows this piece alone, without the character" );
        }
        Way();
    }

    // ===== On each row =====

    private void RowMarks( ModelSwap.Part part, Vector2 top, float wide, float side ) {
        if( OpenPart == null ) return;
        var draw = ImGui.GetWindowDrawList();
        if( ImGui.GetTime() - ChangedAt > 0.5 ) (Changed, ChangedAt) = (Unsaved(), ImGui.GetTime());
        if( part.Path == Opened ) {
            draw.AddRectFilled( top - new Vector2( 4, 3 ) * S, top + new Vector2( wide + 4 * S, side + 3 * S ), ImGui.GetColorU32( Gui.AeSelectedBg ), 5 * S );
            draw.AddRectFilled( top - new Vector2( 4, 3 ) * S, top + new Vector2( -1 * S, side + 3 * S ), ImGui.GetColorU32( Gui.Accent ), 2 * S );
            if( Reveal ) { ImGui.SetScrollFromPosY( top.Y + side / 2 - ImGui.GetWindowPos().Y ); Reveal = false; }
        }
    }

    /// <summary>A dot on the picture of a part that has changes in an editor.</summary>
    private void RowDot( ModelSwap.Part part, Vector2 top, float side ) {
        if( OpenPart != null && Changed.Contains( part.Path ) ) ImGui.GetWindowDrawList().AddCircleFilled( top + new Vector2( side - 5 * S, 5 * S ), 4 * S, ImGui.GetColorU32( Modern.Amber ) );
    }

    private string RowHelp( ModelSwap.Part part ) => OpenPart == null || part.Data == null ? "" : Gui.T( Changed.Contains( part.Path )
        ? "\n在编辑器里改过，还没有保存。点一下在右边打开¦\nChanged in the editor, not saved. Click to open it on the right" : "\n点一下在右边打开¦\nClick to open it on the right" );

    private void RowClick( ModelSwap.Part part ) {
        if( OpenPart == null || part.Data == null ) return;
        ImGui.SetMouseCursor( ImGuiMouseCursor.Hand );
        if( !ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) return;
        Opened = part.Path;
        OpenPart( part );
    }
}
