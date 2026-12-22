using Dalamud.Interface;
using Hexa.NET.ImGui;
using System;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone {
    public enum Language { Both, Chinese, English }

    /// <summary>
    /// What the two interfaces share: which one is on, which language labels are in, and the ImGui calls that show text.
    /// Text is written "中文¦English"; a widget keeps its identity whatever language it is shown in.
    /// </summary>
    public static class Gui {
        /// <summary>What an editor with nothing open shows in the docked interface (the application's start page).</summary>
        public static Action StartPage { get; set; }
        /// <summary>The file editor drawn last (docked editors are drawn only while their tab is in front).</summary>
        public static VfxEditor.FileManager.FileManagerBase ShownEditor { get; set; }
        private static int ShownSeen;

        /// <summary>
        /// The editor the preview follows: the one last clicked or brought forward; another that is only on screen (a window
        /// of its own beside the docks) does not take over, unless the one followed is no longer shown.
        /// </summary>
        public static void EditorDrawn( VfxEditor.FileManager.FileManagerBase editor, bool focused ) {
            var now = ImGui.GetFrameCount();
            if( editor == ShownEditor ) ShownSeen = now;
            else if( focused || ShownEditor == null || ShownSeen < now - 1 ) { ShownEditor = editor; ShownSeen = now; }
        }
        /// <summary>The host's "open a local file" (any format, routed by its extension).</summary>
        public static Action OpenLocal { get; set; }

        /// <summary>The docked interface; off = the classic floating windows.</summary>
        public static bool Modern { get; set; }
        public static Language Language { get; set; }
        /// <summary>Shows the original English names for as long as it is set.</summary>
        public static bool Original { get; set; }
        private static Language Now => Original ? Language.English : Language;

        private static int ClipboardFrame = -9;
        /// <summary>Ctrl+C and Ctrl+V belong to the list or curve under the mouse, not to the page.</summary>
        public static bool TakesClipboard {
            get => ImGui.GetFrameCount() - ClipboardFrame <= 1;
            set => ClipboardFrame = value ? ImGui.GetFrameCount() : -9;
        }

        public static bool Chinese => Now == Language.Chinese;

        private static readonly Regex Joined = new( "(?<=[　-鿿＀-￯]) (?=[　-鿿＀-￯])" );
        private static readonly Regex Kind = new( @" ?\((\w+)\)$" );
        private static bool IsChinese( string text ) => text.Any( c => c is >= '㐀' and <= '鿿' );

        public static string T( string text ) {
            if( text == null || text.IndexOf( '¦' ) is var at && at < 0 ) return text;
            string id = "", chinese = text[..at], english = text[( at + 1 )..];
            if( english.IndexOf( "##", StringComparison.Ordinal ) is var mark and >= 0 ) (english, id) = (english[..mark], english[mark..]);
            if( Now == Language.Both ) (chinese, english) = Once( chinese, english );
            return ( english.Length == 0 ? chinese : Pick( chinese, english, english.Length > 24 ? " / " : " " ) ) + id;
        }

        /// <summary>Numbers and names that both halves end in are shown once; sentences with numbers inside keep one half.</summary>
        private static (string, string) Once( string chinese, string english ) {
            var same = 0;
            var whole = chinese;
            while( same < Math.Min( chinese.Length, english.Length ) && chinese[^( same + 1 )] == english[^( same + 1 )] ) same++;
            if( chinese.IndexOfAny( [':', '('], chinese.Length - same ) is var tail and >= 0 ) chinese = chinese[..tail].TrimEnd();
            else if( chinese[^same..].Any( char.IsLetterOrDigit ) ) chinese = chinese[..^same].TrimEnd();
            return Regex.Matches( english, @"\d+" ).Any( m => chinese.Contains( m.Value ) ) ? (whole, "") : (chinese, english);
        }

        /// <summary>ImGui fills in a format's number once, so it is in one language.</summary>
        private static string Format( string text ) => text.IndexOf( '¦' ) is var at and >= 0 ? Now == Language.English ? text[( at + 1 )..] : text[..at] : text;

        /// <summary>The Chinese name of a choice in a list, or null to show it as it is.</summary>
        public static string Choice( object value ) => Chinese && value is Enum choice ? UiPhrases.Option( choice ) : null;

        private static string Pick( string chinese, string english, string between ) => Now switch { Language.Chinese => chinese, Language.English => english, _ => chinese + between + english };

        /// <summary>Upstream's labels, translated word by word.</summary>
        public static string Upstream( string translated, string english ) => Now == Language.Both ? $"{translated} / {english}" : Pick( Same( UiPhrases.Find( english ) ?? Kind.Replace( Joined.Replace( translated, "" ), m => UiPhrases.Kind( m.Groups[1].Value ) is { } kind ? kind : m.Value ) ), english, "" );

        /// <summary>One name for one thing.</summary>
        private static string Same( string text ) => text.Replace( "纹理", "贴图" ).Replace( "效应器", "效果器" ).Replace( "绑定器", "绑定点" ).Replace( "时间线", "时间轴" );

        /// <summary>A widget's label.</summary>
        public static string Label( string text ) {
            if( text == null || text.IndexOf( '¦' ) < 0 ) return text;
            var shown = T( text );
            var id = shown.IndexOf( "##", StringComparison.Ordinal );
            return $"{( id < 0 ? shown : shown[..id] )}###{( text.IndexOf( "###", StringComparison.Ordinal ) is var mark and >= 0 ? text[( mark + 3 )..] : text )}";
        }

        /// <summary>Messages from the editor's core, written "中文 / English" for AI clients too.</summary>
        public static string Message( string text ) {
            if( text == null || text.Contains( '¦' ) || Now == Language.Both ) return T( text );
            for( var at = text.IndexOf( " / ", StringComparison.Ordinal ); at >= 0; at = text.IndexOf( " / ", at + 3, StringComparison.Ordinal ) )
                if( IsChinese( text[..at] ) && !IsChinese( text[( at + 3 )..] ) && text.Length - at > 6 ) return Pick( text[..at], text[( at + 3 )..], "" );
            return text;
        }

        /// <summary>Names such as "贴图 1 Texture".</summary>
        public static string Name( string text ) {
            if( text == null || text.Contains( '¦' ) || Now == Language.Both ) return T( text );
            var last = text.Length;
            while( last > 0 && text[last - 1] < 128 && !char.IsDigit( text[last - 1] ) ) last--;
            return last > 0 && last < text.Length && IsChinese( text[..last] ) ? Same( Pick( text[..last].TrimEnd(), text[last..].Trim(), "" ) ) : text;
        }

        /// <summary>A window's title. Each interface has windows of its own, so their layouts do not disturb each other.</summary>
        public static string Window( string title ) {
            var label = Label( title );
            if( !Modern ) return label;
            // Upstream windows are named "纹理 / Textures" once and for all.
            if( !title.Contains( '¦' ) && label.IndexOf( "###", StringComparison.Ordinal ) is var at and > 0 ) label = Same( Message( label[..at] ) ) + label[at..];
            return label.Contains( "###" ) ? label + "@docked" : $"{label}###{title}@docked";
        }

        // ===== ImGui, with text in the chosen language =====

        /// <summary>Free windows are windows of their own on the desktop, with a place on the task bar.</summary>
        public static bool Separate { get; set; }

        private static bool Viewports => Separate && ( ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable ) != 0;

        /// <summary>Before a free window begins: the first time, in the middle. Returns the flags it needs.</summary>
        public static ImGuiWindowFlags Apart( ImGuiWindowFlags flags ) {
            if( !Viewports ) return Modern ? flags & ~ImGuiWindowFlags.NoDocking : flags;
            var main = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos( main.WorkPos + main.WorkSize / 2, ImGuiCond.FirstUseEver, new Vector2( 0.5f ) );
            return flags & ~ImGuiWindowFlags.NoDocking;
        }

        // ===== Moving windows between places =====

        /// <summary>The places of the main window, by name.</summary>
        public static Func<(string Name, uint Dock)[]> Docks { get; set; } = () => [];
        private static readonly System.Collections.Generic.Dictionary<string, uint> Moves = [];
        private static readonly System.Collections.Generic.Dictionary<string, int> Front = []; // and the frame from which

        private static string IdOf( string title ) => title[( title.LastIndexOf( "###" ) + 1 )..]; // the words before it change

        /// <summary>Shows a window's tab. Only one window a frame can have the focus that does it, so several take turns.</summary>
        public static void ToFront( string title ) {
            title = IdOf( title );
            Front.Remove( title );
            var from = ImGui.GetFrameCount();
            foreach( var other in Front.Values ) from = Math.Max( from, other + 4 );
            Front[title] = from;
        }

        /// <summary>A mouse button is held, or let go in this frame.</summary>
        public static bool Clicking => ImGui.IsAnyMouseDown() || ImGui.IsMouseReleased( ImGuiMouseButton.Left );
        private static int Waited; // the frame in which what is to come to the front was last put off

        /// <summary>Before a window begins: puts it where its menu said. Outside the docks it is a window of the desktop.</summary>
        public static void BeforeWindow( string title ) {
            if( Viewports ) {
                var own = new ImGuiWindowClass {
                    ParentViewportId = ImGui.GetMainViewport().ID, DockingAllowUnclassed = 1,
                    ViewportFlagsOverrideSet = ImGuiViewportFlags.NoAutoMerge | ImGuiViewportFlags.NoDecoration, ViewportFlagsOverrideClear = ImGuiViewportFlags.NoTaskBarIcon,
                };
                ImGui.SetNextWindowClass( ref own );
            }
            if( Moves.Remove( title, out var dock ) ) {
                ImGui.SetNextWindowDockID( dock, ImGuiCond.Always );
                ToFront( title ); // a new tab joins its dock a frame late
            }
            // Not while a button is being pressed: changing the focus in the middle of a click would undo it
            if( Front.Count > 0 && Waited != ImGui.GetFrameCount() && Clicking ) {
                Waited = ImGui.GetFrameCount();
                foreach( var waiting in Front.Keys.ToList() ) Front[waiting]++;
            }
            if( !Clicking && Front.TryGetValue( IdOf( title ), out var from ) && ImGui.GetFrameCount() is var now && now >= from ) {
                if( now < from + 4 ) ImGui.SetNextWindowFocus();
                else Front.Remove( IdOf( title ) );
            }
        }

        /// <summary>Right after a window begins: a right click on its title or tab offers places for it.</summary>
        public static void AfterWindow( string title ) {
            if( !Modern ) return;
            if( !TabRows( title ) ) PlaceMenu( title );
        }

        private static void PlaceMenu( string title ) {
            var docked = ImGui.IsWindowDocked();
            if( !ImGui.BeginPopupContextItem( "##place" ) ) return;
            TextDisabled( "把窗口放到¦Put this window" );
            foreach( var (name, dock) in Docks() ) if( MenuItem( name ) ) Moves[title] = dock;
            ImGui.Separator();
            if( MenuItem( "独立窗口¦In a window of its own", "", false, docked ) ) Moves[title] = 0;
            ImGui.EndPopup();
        }

        /// <summary>Set by a window that can be closed, while it begins; the tab rows then offer ×.</summary>
        public static bool CanClose;
        /// <summary>The window whose × was clicked on the tab rows, for it to close itself.</summary>
        public static string ClosedTab;

        private const ImGuiDockNodeFlags NoTabBar = ( ImGuiDockNodeFlags )( 1 << 12 );
        private static readonly System.Collections.Generic.Dictionary<uint, System.Collections.Generic.List<string>> TabOrder = [];

        /// <summary>
        /// Tabs that do not fit on one line wrap onto more rows, rather than scrolling behind arrows: the dock's own tab bar is hidden
        /// and the window in front draws them. A hidden tab bar shows the dock's first window, so picking a tab moves it first.
        /// </summary>
        private static unsafe bool TabRows( string title ) {
            if( !ImGui.IsWindowDocked() ) return false;
            var window = ImGuiP.GetCurrentWindow();
            var node = window.DockNode;
            if( node.Handle == null || node.Windows.Size < 2 || ( ( int )node.MergedFlags & 1 << 10 ) != 0 ) return false;

            // Every tab, in a steady order: ImGui's own (saved with the layout), which moving one to the front does not change; newcomers last
            var docked = new System.Collections.Generic.List<(string Name, int Order)>();
            for( var i = 0; i < node.Windows.Size; i++ ) docked.Add( (System.Runtime.InteropServices.Marshal.PtrToStringUTF8( ( nint )node.Windows.Data[i].Name ) ?? "", node.Windows.Data[i].DockOrder < 0 ? int.MaxValue : node.Windows.Data[i].DockOrder) );
            var names = docked.OrderBy( d => d.Order ).Select( d => d.Name ).ToList();
            if( !TabOrder.TryGetValue( node.ID, out var order ) ) TabOrder[node.ID] = order = [];
            order.RemoveAll( n => !names.Contains( n ) );
            foreach( var n in names ) if( !order.Contains( n ) ) order.Add( n );

            var style = ImGui.GetStyle();
            static string Label( string name ) => name.Contains( "###" ) ? name[..name.IndexOf( "###" )] : name;
            var pad = style.FramePadding.X * 2 + style.ItemInnerSpacing.X;
            var widths = order.Select( n => ImGui.CalcTextSize( Label( n ) ).X + pad + ( CanClose ? ImGui.GetFontSize() : 0 ) ).ToList();
            var avail = ImGui.GetContentRegionAvail().X;
            if( widths.Sum() + style.ItemSpacing.X * order.Count <= avail + 40 ) { // fits on the dock's own tab bar
                node.LocalFlags &= ~NoTabBar;
                return false;
            }
            var me = System.Runtime.InteropServices.Marshal.PtrToStringUTF8( ( nint )window.Name );
            if( ( node.LocalFlags & NoTabBar ) == 0 ) { // just hidden: the tab that was in front stays there
                node.LocalFlags |= NoTabBar;
                if( window.TabId == node.SelectedTabId ) ShowTab( node, me );
                return true;
            }
            // Brought forward from elsewhere (a menu, a jump): it comes to the front
            if( node.Windows.Data[0].Handle != window.Handle && ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) ) { ShowTab( node, me ); return true; }
            if( node.VisibleWindow.Handle != window.Handle ) return true; // drawn by the window in front

            var start = ImGui.GetCursorScreenPos();
            var x = 0f;
            var draw = ImGui.GetWindowDrawList();
            var height = ImGui.GetFrameHeight();
            ImGui.PushStyleVar( ImGuiStyleVar.ItemSpacing, new Vector2( 2, 2 ) );
            for( var i = 0; i < order.Count; i++ ) {
                var name = order[i];
                var front = name == me;
                var width = widths[i] - ( CanClose && !front ? ImGui.GetFontSize() : 0 );
                if( x > 0 && x + width > avail ) { x = 0; } else if( x > 0 ) ImGui.SameLine();
                using var id = new IdScope( name );
                var at = ImGui.GetCursorScreenPos();
                var clicked = ImGui.InvisibleButton( "##tab", new Vector2( width, height ) );
                var hovered = ImGui.IsItemHovered();
                // Dragged off its row, as with ImGui's own tabs: out of the dock, following the mouse, and able to dock again anywhere
                if( ImGui.IsItemActive() && ImGui.IsMouseDragging( ImGuiMouseButton.Left, ImGui.GetFontSize() * 0.8f ) && WindowOf( node, name ) is { } dragged ) {
                    var context = ImGui.GetCurrentContext();
                    ImGuiP.DockContextQueueUndockWindow( context, dragged );
                    // As ImGui's own tabs do: the window itself moves (the docks it was in cannot), its corner just by the mouse
                    context.MovingWindow = dragged;
                    ImGuiP.SetActiveID( dragged.MoveId, dragged );
                    context.ActiveIdClickOffset = new Vector2( ImGui.GetFontSize() * 2, ImGui.GetFrameHeight() / 2 );
                    context.ActiveIdNoClearOnFocusLoss = true;
                    ImGui.SetWindowFocus( name );
                    break;
                }
                var color = ImGui.GetColorU32( front ? ImGuiCol.TabSelected : hovered ? ImGuiCol.TabHovered : ImGuiCol.Tab );
                draw.AddRectFilled( at, at + new Vector2( width, height ), color, style.TabRounding, ImDrawFlags.RoundCornersTop );
                if( front ) draw.AddLine( at + new Vector2( 0, height - 1 ), at + new Vector2( width, height - 1 ), ImGui.GetColorU32( ImGuiCol.TabSelectedOverline ), 2 );
                draw.AddText( at + new Vector2( style.FramePadding.X, ( height - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( front ? ImGuiCol.Text : ImGuiCol.TextDisabled ), Label( name ) );
                if( front ) {
                    PlaceMenu( title );
                    if( CanClose ) {
                        var cross = at + new Vector2( width - ImGui.GetFontSize() * 0.9f, height / 2 );
                        var r = ImGui.GetFontSize() * 0.22f;
                        var overCross = hovered && Vector2.Distance( ImGui.GetIO().MousePos, cross ) < r * 2.2f;
                        if( overCross ) draw.AddCircleFilled( cross, r * 2, ImGui.GetColorU32( ImGuiCol.ButtonHovered ) );
                        var line = ImGui.GetColorU32( ImGuiCol.Text );
                        draw.AddLine( cross - new Vector2( r ), cross + new Vector2( r ), line, 1.5f );
                        draw.AddLine( cross + new Vector2( -r, r ), cross + new Vector2( r, -r ), line, 1.5f );
                        if( clicked && overCross ) ClosedTab = title;
                    }
                }
                else if( clicked ) ShowTab( node, name );
                x += width + 2;
            }
            ImGui.PopStyleVar();
            var bottom = ImGui.GetCursorScreenPos().Y;
            ImGui.GetWindowDrawList().AddLine( new Vector2( start.X, bottom - 1 ), new Vector2( start.X + avail, bottom - 1 ), ImGui.GetColorU32( ImGuiCol.TabSelected ), 1 );
            return true;
        }

        private static unsafe ImGuiWindowPtr? WindowOf( ImGuiDockNodePtr node, string name ) {
            for( var i = 0; i < node.Windows.Size; i++ )
                if( System.Runtime.InteropServices.Marshal.PtrToStringUTF8( ( nint )node.Windows.Data[i].Name ) == name ) return node.Windows.Data[i];
            return null;
        }

        /// <summary>Puts a tab in front: first among the dock's windows, which is the one a hidden tab bar shows.</summary>
        private static unsafe void ShowTab( ImGuiDockNodePtr node, string name, bool focus = true ) {
            for( var i = 1; i < node.Windows.Size; i++ ) {
                if( System.Runtime.InteropServices.Marshal.PtrToStringUTF8( ( nint )node.Windows.Data[i].Name ) != name ) continue;
                var chosen = node.Windows.Data[i];
                for( var j = i; j > 0; j-- ) node.Windows.Data[j] = node.Windows.Data[j - 1];
                node.Windows.Data[0] = chosen;
                if( node.TabBar.Handle != null ) node.TabBar.NextSelectedTabId = chosen.TabId;
                if( focus ) ImGui.SetWindowFocus( name );
                return;
            }
        }

        /// <summary>
        /// Shows a docked window's tab without taking the keyboard from where the user is (the outliner's or preview's keys go on
        /// working). A window not drawn yet, or not docked, comes forward the usual way.
        /// </summary>
        public static unsafe void Raise( string title ) {
            var window = ImGuiP.FindWindowByName( Window( title ) );
            if( window.Handle == null || window.DockNode.Handle == null ) { ToFront( title ); return; }
            var node = window.DockNode;
            if( node.VisibleWindow.Handle == window.Handle ) return;
            if( ( node.LocalFlags & NoTabBar ) != 0 ) ShowTab( node, Window( title ), focus: false );
            else if( node.TabBar.Handle != null ) node.TabBar.NextSelectedTabId = window.TabId;
        }

        private readonly struct IdScope : IDisposable {
            public IdScope( string id ) => ImGui.PushID( id );
            public void Dispose() => ImGui.PopID();
        }

        /// <summary>The dock a window starts in, or 0 for a free one.</summary>
        public static Func<string, uint> DockOf { get; set; } = _ => 0;

        /// <summary>Windows to put back in their dock the next time they are drawn, wherever they were.</summary>
        public static readonly System.Collections.Generic.HashSet<string> Redock = [];

        public static bool Begin( string title, ImGuiWindowFlags flags = 0 ) {
            if( Modern && DockOf( title ) is > 0 and var dock ) ImGui.SetNextWindowDockID( dock, ImGuiCond.FirstUseEver );
            BeforeWindow( title );
            var visible = ImGui.Begin( Window( title ), flags );
            AfterWindow( title );
            return visible;
        }

        public static bool Begin( string title, ref bool open, ImGuiWindowFlags flags = 0 ) {
            if( Modern && DockOf( title ) is > 0 and var dock ) ImGui.SetNextWindowDockID( dock, Redock.Remove( title ) ? ImGuiCond.Always : ImGuiCond.FirstUseEver );
            BeforeWindow( title );
            var visible = ImGui.Begin( Window( title ), ref open, flags );
            AfterWindow( title );
            return visible;
        }

        public static bool Button( string text ) => ImGui.Button( Label( text ) );
        public static bool SmallButton( string text ) => ImGui.SmallButton( Label( text ) );
        public static bool Checkbox( string text, ref bool value ) => ImGui.Checkbox( Label( text ), ref value );
        public static bool RadioButton( string text, bool active ) => ImGui.RadioButton( Label( text ), active );
        public static bool MenuItem( string text, string keys = "", bool selected = false, bool enabled = true ) => ImGui.MenuItem( Label( text ), keys, selected, enabled );
        public static bool BeginMenu( string text ) => ImGui.BeginMenu( Label( text ) );
        public static bool BeginTabItem( string text, ImGuiTabItemFlags flags = 0 ) => ImGui.BeginTabItem( Label( text ), flags );
        public static bool BeginCombo( string text, string preview ) => ImGui.BeginCombo( Label( text ), T( preview ) );
        public static bool Selectable( string text, bool selected = false, ImGuiSelectableFlags flags = 0 ) => ImGui.Selectable( Label( text ), selected, flags );
        public static bool CollapsingHeader( string text, ImGuiTreeNodeFlags flags = 0 ) {
            if( !Modern ) return ImGui.CollapsingHeader( Label( text ), flags );
            ImGui.PushStyleColor( ImGuiCol.Header, new Vector4( 0.24f, 0.24f, 0.25f, 1 ) ); // the accent is for what is selected
            var open = ImGui.CollapsingHeader( Label( text ), flags );
            ImGui.PopStyleColor();
            return open;
        }
        public static void OpenPopup( string text ) => ImGui.OpenPopup( Label( text ) );
        public static bool BeginPopupModal( string text, ref bool open ) => ImGui.BeginPopupModal( Label( text ), ref open );
        public static void SeparatorText( string text ) => ImGui.SeparatorText( Label( text ) );
        public static void TableSetupColumn( string text, ImGuiTableColumnFlags flags, float width ) => ImGui.TableSetupColumn( Label( text ), flags, width );
        public static void TextUnformatted( string text ) => ImGui.TextUnformatted( Message( text ) ?? "" );
        public static void TextDisabled( string text ) => ImGui.TextDisabled( ( Message( text ) ?? "" ).Replace( "%", "%%" ) );
        public static void TextWrapped( string text ) => ImGui.TextWrapped( ( Message( text ) ?? "" ).Replace( "%", "%%" ) );
        public static void TextColored( Vector4 color, string text ) => ImGui.TextColored( color, ( Message( text ) ?? "" ).Replace( "%", "%%" ) );
        /// <summary>A tooltip, always in the text font: often asked for with the icon font still pushed, which has no Chinese ("??").</summary>
        public static void SetTooltip( string text ) {
            ImGui.BeginTooltip();
            // The font is taken off inside the tooltip, before it ends
            using( global::Dalamud.Interface.Utility.Raii.ImRaii.PushFont( global::Dalamud.Interface.UiBuilder.DefaultFont ) ) ImGui.TextUnformatted( Message( text ) ?? "" );
            ImGui.EndTooltip();
        }
        /// <summary>With EnterReturnsTrue the text still follows what is typed; ImGui's own would keep it back until Enter, and lose it to a click.</summary>
        public static bool InputTextWithHint( string label, string hint, ref string value, int size, ImGuiInputTextFlags flags = 0 ) {
            var hit = ImGui.InputTextWithHint( Label( label ), T( hint ), ref value, ( nuint )size, flags & ~ImGuiInputTextFlags.EnterReturnsTrue );
            return ( flags & ImGuiInputTextFlags.EnterReturnsTrue ) == 0 ? hit : ImGui.IsItemDeactivated() && ( ImGui.IsKeyPressed( ImGuiKey.Enter, false ) || ImGui.IsKeyPressed( ImGuiKey.KeypadEnter, false ) );
        }
        public static bool SliderFloat( string label, ref float value, float min, float max, string format = "%.3f" ) => ImGui.SliderFloat( Label( label ), ref value, min, max, Format( format ) );
        public static bool DragFloat( string label, ref float value, float speed = 0.01f, float min = 0, float max = 0, string format = "%.3f" ) => ImGui.DragFloat( Label( label ), ref value, speed, min, max, Format( format ) );
        public static bool DragFloat3( string label, ref Vector3 value, float speed = 0.01f, string format = "%.3f" ) => ImGui.DragFloat3( Label( label ), ref value, speed, 0, 0, Format( format ) );
        public static bool SliderInt( string label, ref int value, int min, int max, string format = "%d" ) => ImGui.SliderInt( Label( label ), ref value, min, max, Format( format ) );
        public static bool InputInt( string label, ref int value ) => ImGui.InputInt( Label( label ), ref value );
        public static bool ColorEdit4( string label, ref Vector4 value, ImGuiColorEditFlags flags = 0 ) => ImGui.ColorEdit4( Label( label ), ref value, flags );
        public static bool ColorEdit3( string label, ref Vector3 value, ImGuiColorEditFlags flags = 0 ) => ImGui.ColorEdit3( Label( label ), ref value, flags );
        public static Vector2 CalcTextSize( string text ) => ImGui.CalcTextSize( T( text ) );

        /// <summary>A tool: an icon with its name as a tooltip in the docked interface, a worded button in the classic one.</summary>
        public static bool Tool( FontAwesomeIcon icon, string text, bool on = false, string help = null ) {
            if( !Modern ) {
                var pressed = Button( text );
                if( help != null && ImGui.IsItemHovered() ) SetTooltip( help );
                return pressed;
            }
            if( on ) ImGui.PushStyleColor( ImGuiCol.Button, Accent );
            var hit = ImGui.Button( $"{icon.ToIconString()}###{text}", new Vector2( ImGui.GetFrameHeight() * 1.15f, 0 ) );
            if( on ) ImGui.PopStyleColor();
            if( ImGui.IsItemHovered() ) ImGui.SetTooltip( T( text ) + ( help == null ? "" : "\n" + T( help ) ) );
            return hit;
        }

        /// <summary>The same for something that is on or off.</summary>
        public static void Toggle( FontAwesomeIcon icon, string text, ref bool value ) {
            if( !Modern ) Checkbox( text, ref value );
            else if( Tool( icon, text, value ) ) value = !value;
        }

        // After Effects Spectrum Dark design tokens (shared across VfxEditor and VfxEditor.App)
        public static readonly Vector4 Accent = new( 0.078f, 0.451f, 0.902f, 1 );       // #1473E6 AE Spectrum Blue
        public static readonly Vector4 AeBlueActive = new( 0.149f, 0.502f, 0.922f, 1 ); // #2680EB Active tab / CTI blue
        public static readonly Vector4 AeScrubBlue = new( 0.294f, 0.612f, 0.961f, 1 );  // #4B9CF5 AE scrubbable value blue
        public static readonly Vector4 AeCyan = new( 0.310f, 0.659f, 0.910f, 1 );       // #4FA8E8 Particle / Joint IK / Wind
        public static readonly Vector4 AeGreen = new( 0.220f, 0.702f, 0.494f, 1 );      // #38B37E Rigid body / Play / Audio
        public static readonly Vector4 AeAmber = new( 0.878f, 0.624f, 0.353f, 1 );      // #E09F5A Emitter / Right bone / Warn
        public static readonly Vector4 AeRed = new( 0.890f, 0.282f, 0.314f, 1 );        // #E34850 Auto-key / Pin / Record
        public static readonly Vector4 AeLavender = new( 0.561f, 0.549f, 0.910f, 1 );   // #8F8CE8 Timeline / Scheduler / SKLB
        public static readonly Vector4 AeOrchid = new( 0.780f, 0.420f, 0.808f, 1 );     // #C76BCE Effector / Shader / ULD
        public static readonly Vector4 AeViewportBg = new( 0.086f, 0.086f, 0.086f, 1 ); // #161616 Pure deep charcoal
        public static readonly Vector4 AeTopbarBg = new( 0.114f, 0.114f, 0.114f, 1 );   // #1D1D1D Topbar / tab well
        public static readonly Vector4 AePanelBg = new( 0.137f, 0.137f, 0.137f, 1 );    // #232323 Standard AE panel graphite
        public static readonly Vector4 AeCardBg = new( 0.169f, 0.169f, 0.169f, 1 );     // #2B2B2B Section card
        public static readonly Vector4 AeInputBg = new( 0.200f, 0.200f, 0.200f, 1 );    // #333333 Neutral button
        public static readonly Vector4 AeSelectedBg = new( 0.122f, 0.231f, 0.361f, 1 ); // #1F3B5C Selected row
        public static readonly Vector4 AeGutter = new( 0.078f, 0.078f, 0.078f, 1 );     // #141414 Panel seam
        public static readonly Vector4 AeBorder = new( 0.231f, 0.231f, 0.231f, 1 );     // #3B3B3B Control border
    }
}
