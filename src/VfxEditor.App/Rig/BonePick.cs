using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;

namespace VfxEditor.App;

/// <summary>
/// Choosing a bone without typing its name: from a list that is searched in Chinese or by the game's name, or by clicking it in the
/// preview (the dropper). Whatever draws bones in a picture calls <see cref="Offer"/> with the one clicked while <see cref="Waiting"/>.
/// </summary>
internal static class BonePick {
    private static Vector2 Below; // the field, for its list
    private static uint Owner, Listing;
    private static string? Taken;
    private static int Seen;
    private static string Words = "";
    private static Func<string, bool>? Allowed;

    /// <summary>A field waits for a bone to be clicked in the picture.</summary>
    public static bool Waiting => Owner != 0 && Taken == null && ImGui.GetFrameCount() - Seen < 3;
    /// <summary>The bone under the mouse in the list, to be shown in the picture.</summary>
    public static string? Over { get; private set; }
    private static int OverAt;
    public static string? Shown => ImGui.GetFrameCount() - OverAt < 2 ? Over : null;

    /// <summary>A bone clicked in a picture. True when a field was waiting for it.</summary>
    public static bool Offer( string bone ) {
        if( !Waiting || Allowed?.Invoke( bone ) == false ) return false;
        Taken = bone;
        return true;
    }

    public static bool Fits( string bone ) => Allowed?.Invoke( bone ) != false;

    public static void Cancel() => (Owner, Taken) = (0, null);

    /// <summary>A field with a bone in it, as wide as the next item is to be. Null, or the bone just chosen ("" for none).</summary>
    /// <param name="known">The bones there are; empty when nobody knows, then nothing is marked as missing.</param>
    /// <param name="fits">Leaves out bones that make no sense here.</param>
    /// <param name="none">The words for no bone at all, when that may be chosen.</param>
    public static string? Field( string id, string bone, IReadOnlyCollection<string> known, Func<string, bool>? fits = null, string? none = null ) {
        var s = RigUi.S;
        var width = ImGui.CalcItemWidth();
        ImGui.PushID( id );
        var self = ImGui.GetID( "bone" );
        string? result = null;
        var mine = Owner == self;
        if( mine ) {
            Seen = ImGui.GetFrameCount();
            Allowed = fits;
            if( Taken != null ) { result = Taken; Cancel(); mine = false; }
            else if( ImGui.IsKeyPressed( ImGuiKey.Escape, false ) ) { Cancel(); mine = false; }
        }
        var dropper = ImGui.GetFrameHeight();
        var missing = bone.Length > 0 && known.Count > 0 && !known.Contains( bone );
        var text = mine ? Gui.T( "在画面里点一根骨骼…¦Click a bone in the picture…" ) : bone.Length == 0 ? Gui.T( none ?? "选择骨骼…¦Choose a bone…" ) : RigUi.Meaning( bone ) is { Length: > 0 } means ? $"{bone}  {means}" : bone;
        if( missing ) ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
        ImGui.PushStyleVar( ImGuiStyleVar.ButtonTextAlign, new Vector2( 0, 0.5f ) );
        var wide = MathF.Max( 40 * s, width - dropper - 3 * s );
        if( ImGui.Button( $"{VfxEditor.Standalone.Editor.Pages.Fit( text, wide - 12 * s )}###open", new Vector2( wide, 0 ) ) ) {
            ImGui.OpenPopup( "##bones" );
            Below = new Vector2( ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 2 * s );
            Words = "";
            Cancel();
        }
        ImGui.PopStyleVar();
        if( missing ) ImGui.PopStyleColor();
        if( ImGui.IsItemHovered() ) {
            Gui.SetTooltip( missing ? $"这个角色没有 {bone}，点这里换一根¦This character has no {bone}; click to choose another" : text + Gui.T( "\n点开可以搜索¦\nClick to search" ) );
            if( !missing ) (Over, OverAt) = (bone, ImGui.GetFrameCount());
        }
        ImGui.SameLine( 0, 3 * s );
        if( mine ) ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
        if( ImGui.Button( $"{FontAwesomeIcon.EyeDropper.ToIconString()}##dropper", new Vector2( dropper, 0 ) ) ) (Owner, Taken, Seen) = (mine ? 0u : self, null, ImGui.GetFrameCount());
        if( mine ) ImGui.PopStyleColor();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "吸管：点一下，再到画面里点要用的骨骼（Esc 取消）¦Dropper: click it, then the bone in the picture (Esc to stop)" );

        ImGui.SetNextWindowPos( Below, ImGuiCond.Appearing );
        ImGui.SetNextWindowSizeConstraints( new Vector2( MathF.Max( width, 240 * s ), 0 ), new Vector2( 460 * s, 420 * s ) );
        if( ImGui.BeginPopup( "##bones" ) ) {
            if( List( bone, known, fits, none ) is { } chosen ) { result = chosen; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        ImGui.PopID();
        return result == bone ? null : result;
    }

    /// <summary>The list itself, for a popup.</summary>
    public static string? List( string bone, IReadOnlyCollection<string> known, Func<string, bool>? fits = null, string? none = null ) {
        string? result = null;
        Listing = ImGui.GetID( "list" );
        if( ImGui.IsWindowAppearing() ) { Words = ""; ImGui.SetKeyboardFocusHere(); }
        ImGui.SetNextItemWidth( -1 );
        var enter = Gui.InputTextWithHint( "##find", "搜索：头发、j_kami…¦Search: hair, j_kami…", ref Words, 32, ImGuiInputTextFlags.EnterReturnsTrue );
        var words = Words.Trim();
        var found = known.Where( b => fits?.Invoke( b ) != false && ( words.Length == 0 || b.Contains( words, StringComparison.OrdinalIgnoreCase ) || RigUi.Meaning( b ).Contains( words ) ) ).ToList();
        if( bone.Length > 0 && known.Count > 0 && !known.Contains( bone ) ) ImGui.TextColored( Modern.Red, Gui.T( $"现在是 {bone}，这个角色没有它¦It is {bone} now, which this character has not got" ) );
        if( ImGui.BeginChild( "##found", new Vector2( 0, Math.Clamp( found.Count + 1, 3, 13 ) * ImGui.GetTextLineHeightWithSpacing() ) ) ) {
            if( none != null && words.Length == 0 && Gui.Selectable( none, bone.Length == 0 ) ) result = "";
            foreach( var b in found ) {
                if( ImGui.Selectable( $"{b}##{b}", b == bone ) ) result = b;
                if( ImGui.IsItemHovered() ) (Over, OverAt) = (b, ImGui.GetFrameCount());
                if( b == bone && ImGui.IsWindowAppearing() ) ImGui.SetScrollHereY();
                if( RigUi.Meaning( b ) is { Length: > 0 } means ) { ImGui.SameLine(); ImGui.TextDisabled( means ); }
            }
        }
        ImGui.EndChild();
        if( enter && found.Count > 0 ) result = found[0];
        // A bone of a skeleton that is not here: the name as it was typed
        if( words.Length > 0 && !known.Contains( words ) && fits == null && Gui.Selectable( $"就用这个名字：{words}¦Use this name: {words}" ) ) result = words;
        return result;
    }
}
