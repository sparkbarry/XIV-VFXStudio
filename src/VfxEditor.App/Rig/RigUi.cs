using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Parsing;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>What the physics and skeleton panels are drawn with: rows of a name and its control, list lines, sections; and edits where one drag is one step to undo.</summary>
internal sealed class RigUi {
    public static float S => ImGuiHelpers.GlobalScale;
    public static readonly Vector4 Bright = new( 0.92f, 0.93f, 0.95f, 1 ), Dim = new( 0.55f, 0.56f, 0.59f, 1 );

    // ===== Edits =====

    private object Gesture = new();
    private uint Item;
    private readonly Dictionary<ParsedBase, float> Began = [];
    private uint Dragging;

    /// <summary>Call once a frame before drawing what edits.</summary>
    public void Frame() {
        var active = ImGuiP.GetActiveID();
        if( active == 0 || active != Item ) (Gesture, Item) = (new(), active);
        if( active != Dragging ) { Dragging = 0; Began.Clear(); }
    }

    /// <summary>An edit; those of one drag undo together.</summary>
    public void Do( CommandManager commands, Action edit ) {
        commands.Gesture = Gesture;
        try { commands.ExecuteAutomation( edit ); }
        finally { commands.Gesture = null; }
    }

    // ===== Rows =====

    /// <summary>A setting's name on the left; the next control takes the rest of the line, less what is to follow it.</summary>
    public static void Label( string name, string help = "", float after = 0 ) {
        var room = ImGui.GetContentRegionAvail().X;
        var width = Math.Clamp( room * 0.32f, 62 * S, 130 * S );
        var words = Gui.T( name );
        var at = ImGui.GetCursorScreenPos();
        var x = ImGui.GetCursorPosX();
        ImGui.Dummy( new Vector2( width - 6 * S, ImGui.GetFrameHeight() ) );
        var fit = Pages.Fit( words, width - 6 * S );
        if( ImGui.IsItemHovered() && ( help.Length > 0 || fit != words ) ) Gui.SetTooltip( help.Length > 0 ? help : name );
        ImGui.GetWindowDrawList().AddText( at + new Vector2( 0, ( ImGui.GetFrameHeight() - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( Bright with { W = 0.85f } ), fit );
        ImGui.SameLine( 0, 0 );
        ImGui.SetCursorPosX( x + width );
        ImGui.SetNextItemWidth( MathF.Max( 40 * S, MathF.Min( room - width - after, 340 * S ) ) );
    }

    /// <summary>
    /// One slider for a value of several things, each of them with one or more numbers: each thing's average goes to it, and
    /// what gets softer towards its tip goes on doing so.
    /// </summary>
    public void Slider( CommandManager commands, string name, IReadOnlyList<ParsedFloat[]> groups, float low, float high, string help = "", float unit = 1 ) {
        var all = groups.Where( g => g.Length > 0 ).ToList();
        if( all.Count == 0 ) return;
        var now = all[0].Average( v => v.Value ) / unit;
        var same = all.All( g => MathF.Abs( g.Average( v => v.Value ) / unit - now ) < 1e-4f * MathF.Max( 1, high ) );
        var next = now;
        Label( name, help );
        ImGui.PushID( name );
        var number = high > 10 ? "%.0f" : "%.3f";
        if( ImGui.SliderFloat( "##value", ref next, low, high, same ? number : Gui.T( $"各不相同（{number}）¦Mixed ({number})" ) ) && next != now ) {
            var id = ImGui.GetItemID();
            if( Dragging != id || Began.Count == 0 ) {
                Began.Clear();
                Dragging = id;
                foreach( var value in all.SelectMany( g => g ) ) Began[value] = value.Value;
            }
            Do( commands, () => {
                foreach( var group in all ) {
                    var middle = group.Average( v => Began.GetValueOrDefault( v, v.Value ) );
                    foreach( var value in group ) PhybEdit.Set( value, middle < 1e-5f ? next * unit : Began.GetValueOrDefault( value, value.Value ) * next * unit / middle );
                }
            } );
        }
        if( help.Length > 0 && ImGui.IsItemHovered() && !ImGui.IsItemActive() ) Gui.SetTooltip( help );
        ImGui.PopID();
    }

    /// <summary>Three numbers to drag. Null: not changed.</summary>
    public static Vector3? Three( string name, Vector3 value, float speed = 0.001f, string format = "%.4f", string help = "" ) {
        Label( name, help );
        ImGui.PushID( name );
        var hit = ImGui.DragFloat3( "##value", ref value, speed, 0, 0, format );
        ImGui.PopID();
        return hit ? value : null;
    }

    // ===== Lists =====

    public static bool Section( string id, string title, bool open = true, FontAwesomeIcon? icon = null ) {
        ImGui.Dummy( new Vector2( 0, 1 * S ) );
        ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderHovered, Gui.AeInputBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderActive, Gui.AeInputBg );
        ImGui.SetNextItemOpen( open, ImGuiCond.Once );
        var shown = ImGui.CollapsingHeader( $"{( icon is { } i ? i.ToIconString() + "  " : "" )}{Gui.T( title )}###{id}" );
        ImGui.PopStyleColor( 3 );
        return shown;
    }

    public enum Mark { None, Chosen, Related }
    public static readonly Vector4 RelatedColour = new( 0.95f, 0.72f, 0.32f, 1 );

    /// <summary>A line of a list: an icon, a name, quieter words after it when there is room, and small buttons at the end.</summary>
    /// <param name="buttons">What they show, whether they are on (then always seen, otherwise only under the mouse), and what they are for.</param>
    /// <returns>Clicked; the button clicked, or -1; and under the mouse.</returns>
    public static (bool Clicked, int Button, bool Hovered) Line( string id, FontAwesomeIcon icon, string name, string detail, Mark mark, bool faded, params ReadOnlySpan<(FontAwesomeIcon Icon, bool On, string Help)> buttons ) {
        var height = ImGui.GetTextLineHeight() + 7 * S;
        var width = ImGui.GetContentRegionAvail().X;
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        ImGui.PushID( id );
        ImGui.SetNextItemAllowOverlap();
        var clicked = ImGui.InvisibleButton( "##line", new Vector2( MathF.Max( 10, width ), height ) );
        var over = ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenOverlappedByItem );
        var end = ImGui.GetCursorScreenPos();
        if( mark == Mark.Chosen ) draw.AddRectFilled( at, at + new Vector2( width, height ), ImGui.GetColorU32( Gui.AeSelectedBg ), 3 * S );
        else if( over ) draw.AddRectFilled( at, at + new Vector2( width, height ), ImGui.GetColorU32( Gui.AeInputBg ), 3 * S );
        if( mark != Mark.None ) draw.AddRectFilled( at, at + new Vector2( 3 * S, height ), ImGui.GetColorU32( mark == Mark.Chosen ? Gui.AeBlueActive : RelatedColour ), 1 );
        var pressed = -1;
        var right = width;
        var side = ImGui.GetTextLineHeight() + 6 * S;
        for( var i = buttons.Length - 1; i >= 0; i-- ) {
            if( !over && !buttons[i].On ) continue;
            right -= side;
            ImGui.SetCursorScreenPos( at + new Vector2( right, 0 ) );
            if( ImGui.InvisibleButton( $"##button{i}", new Vector2( side, height ) ) ) pressed = i;
            var lit = ImGui.IsItemHovered();
            if( lit ) Gui.SetTooltip( buttons[i].Help );
            var glyph = buttons[i].Icon.ToIconString();
            draw.AddText( at + new Vector2( right + ( side - ImGui.CalcTextSize( glyph ).X ) / 2, 3.5f * S ), ImGui.GetColorU32( buttons[i].On ? Gui.AeScrubBlue : lit ? Bright : Dim ), glyph );
        }
        var x = 9 * S;
        var alpha = faded ? 0.4f : 1;
        draw.AddText( at + new Vector2( x, 3.5f * S ), ImGui.GetColorU32( ( mark == Mark.Related ? RelatedColour : Dim ) with { W = alpha } ), icon.ToIconString() );
        x += 22 * S;
        var fit = Pages.Fit( name, right - x - 4 * S );
        draw.AddText( at + new Vector2( x, 3.5f * S ), ImGui.GetColorU32( ( mark == Mark.None ? Bright with { W = 0.9f } : Bright ) with { W = alpha } ), fit );
        x += ImGui.CalcTextSize( fit ).X + 9 * S;
        if( detail.Length > 0 && fit == name && right - x > 26 * S ) draw.AddText( at + new Vector2( x, 3.5f * S ), ImGui.GetColorU32( Dim with { W = alpha } ), Pages.Fit( detail, right - x - 4 * S ) );
        if( over && pressed < 0 && fit != name ) ImGui.SetTooltip( $"{name}\n{detail}" );
        ImGui.SetCursorScreenPos( end );
        ImGui.PopID();
        return (clicked && pressed < 0, pressed, over);
    }

    public static float LineHeight => ImGui.GetTextLineHeight() + 7 * S + ImGui.GetStyle().ItemSpacing.Y;

    /// <summary>A list and the settings of what is chosen in it: beside each other when there is room, otherwise the list above.</summary>
    public static void Beside( string id, Action list, Action page ) {
        var room = ImGui.GetContentRegionAvail();
        var wide = room.X >= 560 * S;
        ImGui.PushStyleColor( ImGuiCol.ChildBg, Gui.AePanelBg );
        if( ImGui.BeginChild( $"{id}list", wide ? new Vector2( Math.Clamp( room.X * 0.4f, 220 * S, 320 * S ), 0 ) : new Vector2( 0, room.Y * 0.42f ), wide ? ImGuiChildFlags.None : ImGuiChildFlags.ResizeY ) ) list();
        ImGui.EndChild();
        ImGui.PopStyleColor();
        if( wide ) ImGui.SameLine( 0, 10 * S );
        else ImGui.Separator();
        if( ImGui.BeginChild( $"{id}page" ) ) page();
        ImGui.EndChild();
    }

    /// <summary>One of the old editor's lists, which take all the height there is, in a part of a page that scrolls.</summary>
    public static void Boxed( string id, Action draw, float height = 300 ) {
        if( ImGui.BeginChild( id, new Vector2( 0, height * S ), ImGuiChildFlags.Borders ) ) draw();
        ImGui.EndChild();
    }

    /// <summary>The bone's name, and what it is.</summary>
    public static string Meaning( string bone, bool both = false ) {
        if( Gui.Chinese ) { var name = BoneNames.Of( bone ) ?? ""; return both ? name.Replace( "（左）", "（左右）" ).Replace( "（右）", "（左右）" ) : name; }
        var part = Gui.T( BoneNames.Part( bone ) ?? "" );
        var side = bone.EndsWith( "_l", StringComparison.Ordinal ) ? both ? " L/R" : " L" : bone.EndsWith( "_r", StringComparison.Ordinal ) ? both ? " L/R" : " R" : "";
        return part.Length > 0 ? part + side : "";
    }
}
