using Dalamud.Interface;
using Hexa.NET.ImGui;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.AvfxFormat;
using VfxEditor.Localization;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.Standalone.Editor {
    /// <summary>
    /// The look of a tool's Properties page. The upstream editors keep their code: while such a page is drawn, their tabs, lists
    /// and settings come through here and are drawn flatter, one kind of control for each level. Old pages are drawn as before.
    /// </summary>
    public static unsafe class Pages {
        private static readonly HashSet<string> Old = [];
        /// <summary>Whether what is being drawn now is a Properties page.</summary>
        public static bool New { get; private set; }
        /// <summary>The effect editor's Properties page, from the host.</summary>
        public static Action<AvfxFile> EffectPage { get; set; }
        /// <summary>The material editor's Properties page, from the host.</summary>
        public static Action<Formats.MtrlFormat.MtrlFile> MaterialPage { get; set; }
        /// <summary>The physics editor's Properties page, from the host.</summary>
        public static Action<PhybFormat.PhybFile> PhysicsPage { get; set; }
        /// <summary>The skeleton editor's Properties page, from the host.</summary>
        public static Action<SklbFormat.SklbFile> SkeletonPage { get; set; }
        /// <summary>Whether the rows that choose what is loaded and what it replaces are open.</summary>
        public static bool SourceOpen { get; set; }

        private static float S => ImGuiHelpers.GlobalScale;

        public static bool IsOld( string format ) => Old.Contains( format );
        public static void SetOld( string format, bool old ) { if( old ) Old.Add( format ); else Old.Remove( format ); }

        public readonly struct Scope( bool on ) : IDisposable {
            public void Dispose() {
                if( !on ) return;
                New = false;
                ImGui.PopStyleColor( 3 );
            }
        }

        /// <summary>Draws a tool's page in the look chosen for its format.</summary>
        public static Scope Page( string format ) {
            Open.Clear();
            (Splits, InRow, Muted) = (0, false, null);
            New = Gui.Modern && !Old.Contains( format );
            if( !New ) return default;
            ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
            ImGui.PushStyleColor( ImGuiCol.HeaderHovered, Gui.AeInputBg );
            ImGui.PushStyleColor( ImGuiCol.HeaderActive, Gui.AeInputBg );
            return new( true );
        }

        /// <summary>In the menu bar beside Edit: Properties, or the old pages.</summary>
        public static void Switch( string format ) {
            if( !Gui.Modern ) return;
            var old = IsOld( format );
            foreach( var (text, tip, to) in new[] {
                ("属性¦Properties", "全部属性，层级更少¦Every setting, with fewer levels", false),
                ("旧版页签¦Old pages", "原来的多级页签，内容相同，改动互通¦The original nested tabs: the same contents, and changes show in both", true) } ) {
                var words = Gui.T( text );
                var size = new Vector2( ImGui.CalcTextSize( words ).X + 18 * S, ImGui.GetFrameHeight() );
                var at = ImGui.GetCursorScreenPos();
                if( ImGui.InvisibleButton( $"##page{to}", size ) ) SetOld( format, to );
                var on = old == to;
                var over = ImGui.IsItemHovered();
                if( over ) Gui.SetTooltip( tip );
                var draw = ImGui.GetWindowDrawList();
                if( over && !on ) draw.AddRectFilled( at, at + size, ImGui.GetColorU32( Gui.AeInputBg ), 3 * S );
                draw.AddText( at + new Vector2( 9 * S, ( size.Y - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( on || over ? Bright : Dim ), words );
                if( on ) draw.AddRectFilled( at + new Vector2( 6 * S, size.Y - 2.5f * S ), at + new Vector2( size.X - 6 * S, size.Y ), ImGui.GetColorU32( Gui.AeBlueActive ), 1 );
                ImGui.SameLine( 0, 2 * S );
            }
        }

        private static readonly Vector4 Bright = new( 0.95f, 0.96f, 0.97f, 1 );
        private static readonly Vector4 Dim = new( 0.62f, 0.63f, 0.65f, 1 );

        // ===== Tabs =====

        private sealed class Bar {
            public bool Native;
            public List<(string Key, string Text)> Items = [], Now = [];
            public string Chosen, Next;
        }

        private static readonly Bar NativeBar = new() { Native = true };
        private static readonly Dictionary<uint, Bar> Known = [];
        private static readonly Stack<Bar> Open = [];

        public static bool BeginBar( string label, ImGuiTabBarFlags flags ) {
            if( !New ) {
                if( !ImGui.BeginTabBar( label, flags ) ) return false;
                Open.Push( NativeBar );
                return true;
            }
            var id = ImGui.GetID( label );
            if( !Known.TryGetValue( id, out var bar ) ) Known[id] = bar = new();
            (bar.Items, bar.Now) = (bar.Now, bar.Items);
            bar.Now.Clear();
            if( bar.Next != null ) (bar.Chosen, bar.Next) = (bar.Next, null);
            if( bar.Items.Count > 0 && !bar.Items.Exists( i => i.Key == bar.Chosen ) ) bar.Chosen = bar.Items[0].Key;
            ImGui.PushID( label );
            if( bar.Items.Count > 1 ) DrawBar( bar, Open.Count( b => !b.Native ) );
            Open.Push( bar );
            return true;
        }

        public static void EndBar() {
            if( Open.TryPop( out var bar ) && !bar.Native ) ImGui.PopID();
            else ImGui.EndTabBar();
        }

        public static bool BeginItem( string label, ImGuiTabItemFlags flags = ImGuiTabItemFlags.None ) {
            if( !Open.TryPeek( out var bar ) || bar.Native ) return ImGui.BeginTabItem( label, flags );
            var hash = label.IndexOf( "##", StringComparison.Ordinal );
            var stable = label.IndexOf( "###", StringComparison.Ordinal );
            var key = stable >= 0 ? label[( stable + 3 )..] : label;
            bar.Now.Add( (key, hash >= 0 ? label[..hash] : label) );
            bar.Chosen ??= key;
            if( ( flags & ImGuiTabItemFlags.SetSelected ) != 0 && bar.Chosen != key ) bar.Next = key;
            if( bar.Chosen != key ) return false;
            ImGui.PushID( key );
            return true;
        }

        public static void EndItem() {
            if( Open.TryPeek( out var bar ) && !bar.Native ) ImGui.PopID();
            else ImGui.EndTabItem();
        }

        /// <summary>The first level is a row of words with a line under the one shown; deeper ones are small buttons.</summary>
        private static void DrawBar( Bar bar, int level ) {
            var draw = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            var room = ImGui.GetContentRegionAvail().X;
            var pad = ( level == 0 ? 10 : 9 ) * S;
            var height = level == 0 ? ImGui.GetFrameHeight() + 2 * S : ImGui.GetFrameHeight() - 3 * S;
            float x = 0, y = 0, gap = ( level == 0 ? 2 : 4 ) * S;
            for( var i = 0; i < bar.Items.Count; i++ ) {
                var (key, text) = bar.Items[i];
                var size = new Vector2( ImGui.CalcTextSize( text ).X + pad * 2, height );
                if( x > 0 && x + size.X > room ) (x, y) = (0, y + height + gap);
                var at = start + new Vector2( x, y );
                ImGui.SetCursorScreenPos( at );
                if( ImGui.InvisibleButton( $"##tab{i}", size ) ) bar.Chosen = key;
                var on = bar.Chosen == key;
                var over = ImGui.IsItemHovered();
                if( level > 0 ) {
                    draw.AddRectFilled( at, at + size, ImGui.GetColorU32( on ? Gui.Accent with { W = 0.32f } : over ? Gui.AeInputBg : Gui.AeCardBg ), height / 2 );
                    if( on ) draw.AddRect( at, at + size, ImGui.GetColorU32( Gui.AeBlueActive with { W = 0.75f } ), height / 2 );
                }
                else if( over && !on ) draw.AddRectFilled( at, at + size, ImGui.GetColorU32( Gui.AeInputBg ), 3 * S );
                draw.AddText( at + new Vector2( pad, ( height - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( on || over ? Bright : Dim ), text );
                if( level == 0 && on ) draw.AddRectFilled( at + new Vector2( pad / 2, height - 2.5f * S ), at + new Vector2( size.X - pad / 2, height ), ImGui.GetColorU32( Gui.AeBlueActive ), 1 );
                x += size.X + gap;
            }
            ImGui.SetCursorScreenPos( start );
            ImGui.Dummy( new Vector2( room, y + height ) );
            if( level == 0 ) draw.AddLine( start + new Vector2( 0, y + height ), start + new Vector2( room, y + height ), 0xFF3B3B3B );
            ImGui.Dummy( new Vector2( 0, 2 * S ) );
        }

        // ===== Lists: one to choose from =====

        private static int Splits; // lists drawn around the one being drawn
        private static string Words = ""; // typed into the search of the list being drawn
        private static string PickerWords = "";
        private static readonly Dictionary<uint, float> Widths = [];

        /// <summary>Whether a search leaves an item out of the list being drawn.</summary>
        public static bool Hides( string text ) => New && Words.Length > 0 && !( UiText.Text( text ) + " " + text ).Contains( Words, StringComparison.OrdinalIgnoreCase );

        /// <summary>A list with its settings beside it when there is room, else a bar to choose with and the settings below it at full width.</summary>
        public static void Split<T>( List<T> items, T chosen, Func<T, int, string> text, Action<T> choose, ref string words, Action controls, Action list, Action right ) where T : class {
            var room = ImGui.GetContentRegionAvail();
            if( Splits == 0 && room.X >= 520 * S && room.Y >= 180 * S ) {
                var width = Math.Clamp( room.X * 0.28f, 140 * S, 230 * S );
                ImGui.PushStyleColor( ImGuiCol.ChildBg, Gui.AeCardBg );
                ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 6, 6 ) * S );
                var shown = ImGui.BeginChild( "Left", new Vector2( width, 0 ), ImGuiChildFlags.AlwaysUseWindowPadding );
                ImGui.PopStyleVar();
                ImGui.PopStyleColor();
                if( shown ) {
                    controls();
                    if( items.Count > 8 ) {
                        ImGui.SetNextItemWidth( -1 );
                        Gui.InputTextWithHint( "##find", "搜索¦Search", ref words, 64 );
                    }
                    else words = "";
                    Words = words.Trim();
                    if( ImGui.BeginChild( "Items" ) ) list();
                    ImGui.EndChild();
                    Words = "";
                }
                ImGui.EndChild();
                ImGui.SameLine( 0, 10 * S );
                Splits++;
                if( ImGui.BeginChild( "Right" ) ) right();
                ImGui.EndChild();
                Splits--;
                return;
            }
            Picker( items, chosen, text, choose, controls, list );
            ImGui.Dummy( new Vector2( 0, 1 * S ) );
            Splits++;
            if( ImGui.BeginChild( "Right" ) ) right();
            ImGui.EndChild();
            Splits--;
        }

        /// <summary>One line: the one before and after, a list with a search, how many there are, and what else can be done with it.</summary>
        public static void Picker<T>( List<T> items, T chosen, Func<T, int, string> text, Action<T> choose, Action controls, Action list ) where T : class {
            ImGui.PushID( "picker" );
            ImGui.PushStyleVar( ImGuiStyleVar.ItemSpacing, new Vector2( 3 * S, ImGui.GetStyle().ItemSpacing.Y ) );
            var id = ImGui.GetID( "controls" );
            var index = chosen == null ? -1 : items.IndexOf( chosen );
            var count = $"{index + 1} / {items.Count}";
            var room = ImGui.GetContentRegionAvail().X;
            void Step( string arrow, int to, string tip ) {
                ImGui.BeginDisabled( to < 0 || to >= items.Count );
                if( ImGui.Button( arrow ) ) choose( items[to] );
                ImGui.EndDisabled();
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( tip );
                ImGui.SameLine();
            }
            Step( FontAwesomeIcon.ChevronLeft.ToIconString(), index - 1, "上一个¦The one before" );
            Step( FontAwesomeIcon.ChevronRight.ToIconString() + "##next", index + 1, "下一个¦The one after" );
            var used = Widths.GetValueOrDefault( id ) + ImGui.CalcTextSize( count ).X + 14 * S + ImGui.GetItemRectSize().X * 2 + 6 * S;
            ImGui.SetNextItemWidth( MathF.Max( 90 * S, room - used ) );
            if( ImGui.BeginCombo( "##pick", chosen == null ? Gui.T( "没有内容¦Nothing here" ) : UiText.Text( text( chosen, index ) ), ImGuiComboFlags.HeightLarge ) ) {
                if( ImGui.IsWindowAppearing() ) PickerWords = "";
                if( items.Count > 8 ) {
                    if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
                    ImGui.SetNextItemWidth( -1 );
                    Gui.InputTextWithHint( "##find", "搜索¦Search", ref PickerWords, 64 );
                }
                Words = PickerWords.Trim();
                list();
                Words = "";
                ImGui.EndCombo();
            }
            ImGui.SameLine( 0, 7 * S );
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled( count );
            ImGui.SameLine( 0, 7 * S );
            ImGui.BeginGroup();
            var before = ImGui.GetCursorPosX();
            controls();
            ImGui.EndGroup();
            Widths[id] = ImGui.GetItemRectSize().X;
            ImGui.PopStyleVar();
            ImGui.PopID();
        }

        // ===== Settings: the name on the left, what changes it on the right =====

        private static bool InRow;
        /// <summary>The name already written on the left; the control leaves it out.</summary>
        public static string Muted { get; private set; }

        public readonly struct RowScope( bool on ) : IDisposable {
            public void Dispose() {
                if( !on ) return;
                ImGui.PopItemWidth();
                ImGui.EndGroup();
                (InRow, Muted) = (false, null);
            }
        }

        public readonly struct MuteScope( string before ) : IDisposable { public void Dispose() => Muted = before; }
        /// <summary>For a control whose name is written elsewhere.</summary>
        public static MuteScope Mute( string name ) { var before = Muted; Muted = name; return new( before ); }

        /// <summary>Starts a setting's row, where there is a line of its own for it; a control placed in a table or beside another stays as it is.</summary>
        public static RowScope Row( string name, float widest = 320 ) {
            if( !New || InRow || string.IsNullOrEmpty( name ) || name.StartsWith( "##", StringComparison.Ordinal ) ) return default;
            var window = ImGuiP.GetCurrentWindow();
            var context = ImGui.GetCurrentContext();
            var room = ImGui.GetContentRegionAvail().X;
            if( window.DC.IsSameLine != 0 || ( ( uint )context.NextItemData.HasFlags & 1 ) != 0 || !context.CurrentTable.IsNull || room < 210 * S ) return default;
            var hash = name.IndexOf( "##", StringComparison.Ordinal );
            var words = UiText.Text( hash < 0 ? name : name[..hash] );
            var label = Math.Clamp( room * 0.34f, 90 * S, 180 * S );
            var x = ImGui.GetCursorPosX();
            var at = ImGui.GetCursorScreenPos();
            var size = new Vector2( label - 8 * S, ImGui.GetFrameHeight() );
            ImGui.Dummy( size );
            var fit = Fit( words, size.X );
            if( ImGui.IsItemHovered() && ( fit != words || Gui.Chinese && words != name ) ) ImGui.SetTooltip( fit != words && words != name ? $"{words}\n{name}" : name );
            ImGui.GetWindowDrawList().AddText( at + new Vector2( 0, ( size.Y - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( new Vector4( 0.82f, 0.83f, 0.85f, 1 ) ), fit );
            ImGui.SameLine( 0, 0 );
            ImGui.SetCursorPosX( x + label );
            ImGui.BeginGroup();
            ImGui.PushItemWidth( MathF.Min( room - label - 4 * S, widest * S ) );
            (InRow, Muted) = (true, name);
            return new( true );
        }

        public static string Fit( string text, float width ) {
            if( ImGui.CalcTextSize( text ).X <= width ) return text;
            while( text.Length > 1 && ImGui.CalcTextSize( text + "…" ).X > width ) text = text[..^1];
            return text + "…";
        }

        /// <summary>How wide a control with buttons after it may be: in a row, what the row leaves.</summary>
        public static float WidthLess( float buttons ) => InRow ? MathF.Max( 60 * S, ImGui.CalcItemWidth() - buttons ) : -1;

        /// <summary>Puts the next of several switches beside the last while there is room.</summary>
        public static void Flow( float width ) {
            if( !InRow ) return;
            var style = ImGui.GetStyle();
            if( ImGui.GetItemRectMax().X + style.ItemSpacing.X * 1.5f + width < ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - style.WindowPadding.X ) ImGui.SameLine( 0, style.ItemSpacing.X * 1.5f );
        }
    }
}
