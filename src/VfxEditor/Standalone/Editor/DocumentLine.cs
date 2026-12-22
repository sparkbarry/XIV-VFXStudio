using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Linq;
using System.Numerics;
using VfxEditor.Data.Command;
using VfxEditor.Data.Copy;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Utils;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.FileManager {
    /// <summary>
    /// standalone: the one line over an editor's settings: the file, what it replaces, undo and redo, and the rest under "⋯".
    /// It takes the place of the upstream menu bar, tabs, source rows and buttons, which the old pages still have.
    /// </summary>
    public abstract partial class FileManager<D, F, S> {
        private bool OneLine => Gui.Modern && !Pages.IsOld( FormatName );

        private int BodyDrawn = -1;

        /// <summary>The same line over another window that changes this file, with that window's own undo and redo.</summary>
        public override void DrawLineIn( bool canUndo, Action undo, bool canRedo, Action redo ) {
            using var copy = new CopyRaii( Copy );
            using var command = new CommandRaii( ActiveFile?.Command );
            using var id = ImRaii.PushId( $"{FormatName}-{WindowId}" );
            // The pickers this line opens are drawn by the editor, unless its tab is behind
            if( BodyDrawn != ImGui.GetFrameCount() ) WindowSystem.Draw();
            DrawLine( (canUndo, undo, canRedo, redo) );
        }

        private void DrawLine( (bool CanUndo, Action Undo, bool CanRedo, Action Redo)? steps = null ) {
            if( steps == null ) BodyDrawn = ImGui.GetFrameCount();
            if( !ImGui.BeginMenuBar() ) return;
            var s = ImGuiHelpers.GlobalScale;
            using var id = ImRaii.PushId( "Line" );
            using var padding = ImRaii.PushStyle( ImGuiStyleVar.FramePadding, new Vector2( 7, 3 ) * s );
            using var spacing = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 3, 4 ) * s );
            using var flat = ImRaii.PushColor( ImGuiCol.Button, new Vector4( 1, 1, 1, 0.05f ) );
            var down = FontAwesomeIcon.CaretDown.ToIconString();
            var icons = new[] { FontAwesomeIcon.Undo, FontAwesomeIcon.Redo, FontAwesomeIcon.EllipsisH }.Sum( i => ImGui.CalcTextSize( i.ToIconString() ).X + 17 * s );
            var room = ImGui.GetWindowSize().X - ImGui.GetCursorPosX() - icons - 8 * s;

            // The file, and the others that are open
            var name = ActiveDocument?.ShortName() ?? Gui.T( "没有打开文件¦No file" );
            if( ActiveDocument?.Unsaved == true ) name += " *";
            var target = ActiveDocument?.ShortTarget();
            var wanted = ImGui.CalcTextSize( $"{name} {down}" ).X + 16 * s;
            var nameWidth = target == null ? room : MathF.Min( wanted, MathF.Max( room * 0.5f, room - ImGui.CalcTextSize( $"{target} {down}" ).X - 20 * s ) );
            Drop( name, "##file", MathF.Min( nameWidth, wanted ), ActiveDocument?.SourceDisplay, DrawFiles );
            if( ActiveDocument != null ) {
                ImGui.SameLine();
                using var dim = ImRaii.PushColor( ImGuiCol.Text, ActiveDocument.HasTarget ? new Vector4( 0.72f, 0.85f, 1, 1 ) : new Vector4( 0.62f, 0.63f, 0.65f, 1 ) );
                Drop( target, "##target", MathF.Min( ImGui.CalcTextSize( $"{target} {down}" ).X + 16 * s, room - ImGui.GetItemRectSize().X - 3 * s ), ActiveDocument.ReplaceDisplay, () => { using var plain = ImRaii.PushColor( ImGuiCol.Text, ImGui.GetColorU32( ImGuiCol.Text ) ); ActiveDocument?.DrawTarget(); } );
            }

            ImGui.SameLine( ImGui.GetWindowSize().X - icons - 6 * s );
            if( steps is { } own ) {
                Step( FontAwesomeIcon.Undo, "撤销（Ctrl+Z）¦Undo (Ctrl+Z)", own.CanUndo, own.Undo );
                Step( FontAwesomeIcon.Redo, "重做（Ctrl+Y）¦Redo (Ctrl+Y)", own.CanRedo, own.Redo );
            }
            else StepsOfFile();
            var warning = ActiveDocument?.Problem() ?? "";
            using( ImRaii.PushColor( ImGuiCol.Text, UiUtils.RED_COLOR, warning.Length > 0 ) )
                if( ImGui.Button( FontAwesomeIcon.EllipsisH.ToIconString() + "##more" ) ) ImGui.OpenPopup( "##moreMenu" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( warning.Length > 0 ? warning : "更多¦More" );
            padding.Pop();
            spacing.Pop();
            using( var popup = ImRaii.Popup( "##moreMenu" ) ) if( popup ) DrawMore();
            ImGui.EndMenuBar();
        }

        private void StepsOfFile() {
            var commands = ActiveFile?.Command;
            Step( FontAwesomeIcon.Undo, "撤销（Ctrl+Z）¦Undo (Ctrl+Z)", commands?.CanUndo == true, () => { if( commands!.TryUndo() ) Playback.Say( "已撤销¦Undid" ); } );
            Step( FontAwesomeIcon.Redo, "重做（Ctrl+Y）¦Redo (Ctrl+Y)", commands?.CanRedo == true, () => { if( commands!.TryRedo() ) Playback.Say( "已重做¦Redid" ); } );
        }

        private static void Drop( string text, string id, float width, string tip, Action contents ) {
            var s = ImGuiHelpers.GlobalScale;
            var down = FontAwesomeIcon.CaretDown.ToIconString();
            if( ImGui.Button( $"{Pages.Fit( text, width - 16 * s - ImGui.CalcTextSize( " " + down ).X )} {down}{id}", new Vector2( MathF.Max( width, 30 * s ), 0 ) ) ) ImGui.OpenPopup( id + "Menu" );
            if( ImGui.IsItemHovered() && !string.IsNullOrEmpty( tip ) ) ImGui.SetTooltip( tip );
            ImGui.SetNextWindowPos( new Vector2( ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + 4 * s ) );
            using var padding = ImRaii.PushStyle( ImGuiStyleVar.FramePadding, new Vector2( 6, 4 ) * s );
            using var popup = ImRaii.Popup( id + "Menu" );
            if( popup ) contents();
        }

        private static void Step( FontAwesomeIcon icon, string tip, bool can, Action action ) {
            using( ImRaii.Disabled( !can ) ) if( ImGui.Button( icon.ToIconString() + "##" + icon ) ) action();
            if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( tip );
            ImGui.SameLine();
        }

        private void DrawFiles() {
            var s = ImGuiHelpers.GlobalScale;
            foreach( var (document, index) in Documents.WithIndex() ) {
                using var id = ImRaii.PushId( index );
                if( ImGui.Selectable( $"{document.ShortName()}{( document.Unsaved ? " *" : "" )}", document == ActiveDocument, ImGuiSelectableFlags.None, new Vector2( 300 * s, 0 ) ) ) SelectDocument( document );
                if( ImGui.IsItemHovered() ) ImGui.SetTooltip( document.SourceDisplay );
                ImGui.SameLine();
                if( ImGui.SmallButton( FontAwesomeIcon.Times.ToIconString() + "##close" ) ) { RemoveDocument( document ); break; }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "关闭¦Close" );
            }
            if( Documents.Count > 0 ) ImGui.Separator();
            if( ImGui.MenuItem( Gui.T( $"从游戏里选 .{Extension}…¦Pick a .{Extension} from the game…" ) ) ) { AddDocument(); ShowSource(); }
            if( ImGui.MenuItem( Gui.T( "打开本地文件…¦Open a local file…" ), "Ctrl+O" ) ) Gui.OpenLocal?.Invoke();
            if( VfxEditor.Standalone.Core.BlankFiles.CanCreate( Extension ) && ImGui.MenuItem( Gui.T( VfxEditor.Standalone.Core.BlankFiles.NewLabel( Extension ) ), "", false, VfxEditor.Standalone.Core.BlankFiles.Available( Extension ) ) ) AddBlankDocument();
            if( ActiveDocument is not { } active ) return;
            ImGui.Separator();
            active.DrawSourceItems();
            ImGui.TextDisabled( Gui.T( "名称¦Name" ) );
            ImGui.SetNextItemWidth( 320 * s );
            active.DrawRename();
        }

        private void DrawMore() {
            var warning = ActiveDocument?.Problem() ?? "";
            if( warning.Length > 0 ) {
                ImGui.TextColored( UiUtils.RED_COLOR, warning );
                ActiveDocument?.ProblemItems();
                ImGui.Separator();
            }
            CopyManager.Draw();
            ImGui.Separator();
            if( ActiveFile != null && ImGui.MenuItem( Gui.T( "写入临时文件（更新）¦Write the temporary file (update)" ) ) ) ActiveDocument.Update();
            DrawEditMenuItems();
            ImGui.Separator();
            if( ActiveDocument != null && ImGui.MenuItem( Gui.T( "移到新窗口¦Move to a new window" ) ) ) Group.ToNewWindow( this, ActiveDocument );
            if( ImGui.MenuItem( Gui.T( "新开一个窗口¦Another window" ) ) ) Group.NewWindow();
            Group.DrawCloseWindow( this );
            if( ImGui.MenuItem( Gui.T( "文件列表窗口¦List of open files" ) ) ) DocumentWindow.Show();
            if( ImGui.BeginMenu( Gui.T( "窗口颜色¦Window colour" ) ) ) {
                ImGui.Checkbox( Gui.T( "使用自己的颜色¦Use its own colour" ), ref UseWindowColor );
                ImGui.ColorPicker4( "##Color", ref WindowColor, ImGuiColorEditFlags.NoSidePreview | ImGuiColorEditFlags.AlphaBar );
                ImGui.EndMenu();
            }
            ImGui.Separator();
            if( ActiveFile != null && ImGui.MenuItem( Gui.T( "完整的来源和替换栏¦Full source and replace rows" ), "", Pages.SourceOpen ) ) Pages.SourceOpen = !Pages.SourceOpen;
            if( ImGui.MenuItem( Gui.T( "旧版页签¦Old pages" ) ) ) Pages.SetOld( FormatName, true );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "原来的多级页签，内容相同，改动互通¦The original nested tabs: the same contents, and changes show in both" );
            if( ActiveFile == null ) return;
            ImGui.Separator();
            ActiveDocument.DrawStatus();
        }

        // ===== For going back to a file =====

        public object ShownDocument() => ActiveFile == null ? null : ActiveDocument;
        public bool ShowDocument( object document ) {
            if( document is not D d || !Documents.Contains( d ) ) return false;
            SelectDocument( d );
            return true;
        }
    }

    public abstract partial class FileManagerDocument<R, S> {
        /// <summary>The file's name without its folder, or the mark of where it is from ("[LOCAL] ").</summary>
        private static string FileOf( string path ) {
            path = path[( path.LastIndexOfAny( ['/', '\\'] ) + 1 )..];
            return path.StartsWith( '[' ) && path.IndexOf( "] ", StringComparison.Ordinal ) is > 0 and var end ? path[( end + 2 )..] : path;
        }
        internal bool HasTarget => Replace != null && !Disabled;
        /// <summary>Its own name, else the file's.</summary>
        internal string ShortName() => !string.IsNullOrEmpty( Name ) ? Name : Source == null ? Gui.T( "空文件¦Empty" ) : FileOf( SourceDisplay );
        internal string ShortTarget() => Replace == null ? Gui.T( "还没选替换哪个文件¦Replaces nothing yet" )
            : Gui.T( $"{( Disabled ? "已停用" : "替换到" )}：{FileOf( ReplaceDisplay )}¦{( Disabled ? "Off" : "Replaces" )}: {FileOf( ReplaceDisplay )}" );

        internal void DrawTarget() {
            var s = ImGuiHelpers.GlobalScale;
            ImGui.TextDisabled( Gui.T( "改好的文件放到游戏里的哪个路径¦The path in the game that the changed file goes to" ) );
            if( Replace != null ) ImGui.TextUnformatted( Replace.Path );
            DisplayReplaceBar( 330 * s );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "从游戏文件里选¦Pick from the game's files" );
            if( Source != null && Source.Type != Select.SelectResultType.Local && Replace?.Path != Source.Path && ImGui.Button( Gui.T( "就替换它自己¦Replace the file itself" ) ) ) SetReplace( Source );
            if( Replace == null ) return;
            var on = !Disabled;
            if( ImGui.Checkbox( Gui.T( "启用替换¦Replace it" ), ref on ) ) Disabled = !on;
        }

        internal void DrawSourceItems() {
            ImGui.TextDisabled( Gui.T( "来源（可以改成别的文件）¦Source (choose another file here)" ) );
            DisplaySourceBar( 300 * ImGuiHelpers.GlobalScale );
        }

        internal string Problem() => File == null ? "" : UiText.Text( GetWarningText() ) is { Length: > 0 } text ? text : MissingText();
        /// <summary>Something else that is wrong, and what can be done about it.</summary>
        protected virtual string MissingText() => "";
        internal virtual void ProblemItems() { }
        internal void DrawStatus() => UiUtils.ShowVerifiedStatus( Verified );
    }
}
