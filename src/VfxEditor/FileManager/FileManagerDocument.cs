using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using VfxEditor.FileManager.Interfaces;
using VfxEditor.Select;
using VfxEditor.Ui.Export;
using VfxEditor.Utils;

namespace VfxEditor.FileManager {
    public abstract class FileManagerDocument<R, S> : IFileDocument, VfxEditor.Automation.IAutomationEditableDocument where R : FileManagerFile {
        public object AutomationFile => File;
        public string AutomationId { get; } = Guid.NewGuid().ToString("N");

        public System.Text.Json.Nodes.JsonObject AutomationSummary() => new() {
            ["displayName"] = DisplayName,
            ["source"] = Source?.Path,
            ["sourceType"] = Source?.Type.ToString(),
            ["replace"] = Replace?.Path,
            ["disabled"] = Disabled,
            ["loaded"] = File != null,
            ["unsaved"] = Unsaved,
            ["verified"] = Verified.ToString(),
            ["fileType"] = File?.GetType().Name
        };

        public System.Text.Json.Nodes.JsonObject AutomationApply() {
            if(File == null) throw new InvalidOperationException("No loaded file / 未加载文件");
            if(Plugin.Configuration.WriteLocationError) throw new InvalidOperationException("Invalid temp directory / 临时目录不可用");
            try { Update(true); }
            catch { File.OnChange(); throw; }
            return new() {
                ["writeLocation"] = WriteLocation, ["replace"] = ReplacePath,
                ["replacementConfigured"] = !string.IsNullOrEmpty(ReplacePath), ["unsaved"] = Unsaved,
                ["note"] = "Updated editor temp file. In-game replacement needs an enabled replacement path; original source unchanged / 已更新编辑器临时文件；游戏内替换需要启用替换路径；原始来源文件未改写"
            };
        }

        public R File { get; protected set; }
        protected VerifiedStatus Verified => File == null ? VerifiedStatus.UNKNOWN : File.Verified;
        public bool Unsaved => File != null && File.Unsaved;
        public bool LocalSource => Source != null && Source.Type == SelectResultType.Local;

        public string DisplayName => string.IsNullOrEmpty( Name ) ? ReplaceDisplay : Name;
        protected string Name = "";

        protected SelectResult Source;
        protected SelectResult Replace;
        public string SourceDisplay => Source == null ? "[NONE]" : Source.DisplayString;
        public string ReplaceDisplay => Replace == null ? "[NONE]" : Replace.DisplayString;
        public string ReplacePath => ( Disabled || Replace == null ) ? "" : Replace.Path;
        protected bool Disabled = false;

        private string SourceTextInput = "";
        private string ReplaceTextInput = "";

        public string WriteLocation { get; protected set; }

        public abstract string Id { get; }
        public abstract string Extension { get; }

        protected readonly FileManagerBase Manager;

        protected DateTime LastUpdate = DateTime.Now;

        public FileManagerDocument( FileManagerBase manager, string writeLocation ) {
            Manager = manager;
            WriteLocation = writeLocation;
        }

        public bool GetReplacePath( string path, out string replacePath ) {
            replacePath = null;
            if( File == null ) return false;

            replacePath = ReplacePath.ToLower().Equals( path.ToLower() ) ? WriteLocation : null;
            return !string.IsNullOrEmpty( replacePath );
        }

        protected abstract R FileFromReader( BinaryReader reader, bool verify );

        protected void LoadLocal( string path, bool verify ) {
            if( !System.IO.File.Exists( path ) ) {
                Dalamud.Error( $"Local file: [{path}] does not exist" );
                return;
            }

            if( !path.EndsWith( $".{Extension}" ) ) {
                Dalamud.Error( $"{path} is the wrong file type" );
                return;
            }

            try {
                using var reader = new BinaryReader( System.IO.File.Open( path, FileMode.Open ) );
                File?.Dispose();
                File = FileFromReader( reader, verify );
            }
            catch( Exception e ) {
                Dalamud.Error( e, $"Error reading file: {path}" );
                Dalamud.ErrorNotification( "Error reading file" );
            }
        }

        /// <summary>
        /// standalone: new contents in place of the file's (made in Blender), keeping where it comes from and where it goes.
        /// False when they could not be read; the file stays as it was then.
        /// </summary>
        public bool Load( byte[] data ) {
            R fresh;
            try {
                using var reader = new BinaryReader( new MemoryStream( data ) );
                fresh = FileFromReader( reader, false );
            }
            catch( Exception e ) {
                Dalamud.Error( e, "Error reading new contents" );
                return false;
            }
            if( fresh == null ) return false;
            File?.Dispose();
            File = fresh;
            ReplaceWhereFrom();
            Update( true );
            VfxEditor.CommandManager.AllChanges++;
            return true;
        }

        protected void LoadGame( string path, bool verify ) {
            if( !Dalamud.DataManager.FileExists( path ) ) {
                Dalamud.Error( $"Game file: [{path}] does not exist" );
                return;
            }

            if( !path.EndsWith( $".{Extension}" ) ) {
                Dalamud.Error( $"{path} is the wrong file type" );
                return;
            }

            try {
                var file = Dalamud.DataManager.GetFile( path );
                using var ms = new MemoryStream( file.Data );
                using var reader = new BinaryReader( ms );
                File?.Dispose();
                File = FileFromReader( reader, verify );
            }
            catch( Exception e ) {
                Dalamud.Error( e, $"Error Reading File at {path}");
                Dalamud.ErrorNotification( $"Error Reading File at {path}");
            }
        }

        // =================

        public void SetSource( SelectResult result ) {
            if( result == null ) return;
            Source = result;
            SourceTextInput = "";

            if( result.Type == SelectResultType.Local ) LoadLocal( result.Path, true );
            else LoadGame( result.Path, true );

            if( File != null ) {
                WriteFile( WriteLocation );
            }
        }

        protected void RemoveSource() {
            File?.Dispose();
            File = null;
            Source = null;
            SourceTextInput = "";
        }

        public void SetReplace( SelectResult result ) {
            Replace = result;
            ReplaceTextInput = "";
            Plugin.AddCustomBackupLocation( Replace, WriteLocation );
        }

        /// <summary>standalone: a game file being changed replaces itself, unless a replace path was chosen.</summary>
        public void ReplaceWhereFrom() {
            if( Replace == null && Source != null && Source.Type != SelectResultType.Local ) SetReplace( Source ); // any game file, however it was found
        }

        protected void RemoveReplace() {
            Replace = null;
            ReplaceTextInput = "";
        }

        // =====================

        protected void WriteFile( string path ) {
            if( File == null ) return;
            if( Plugin.Configuration?.LogDebug == true ) Dalamud.Log( $"Wrote {Id} file to {path}" );
            System.IO.File.WriteAllBytes( path, File.ToBytes() );
        }

        protected void ExportRawDialog() => ExportStandalone();

        /// <summary>standalone: saves this document's current bytes as a standalone raw file.</summary>
        public void ExportStandalone() {
            if( File == null ) return;
            var raw = DisplayName;
            foreach( var prefix in new[] { "[LOCAL] ", "[GAME] ", "[NEW] ", "[NONE]" } ) {
                if( raw.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) raw = raw[prefix.Length..];
            }
            raw = Path.GetFileNameWithoutExtension( raw.Trim() );
            foreach( var bad in Path.GetInvalidFileNameChars() ) raw = raw.Replace( bad, '_' );
            if( string.IsNullOrWhiteSpace( raw ) ) raw = $"exported_{Extension}";
            var bytes = File.ToBytes();
            FileBrowser.FileBrowserManager.SaveFileDialog( "Select a Save Location", $".{Extension}", raw, Extension, ( ok, res ) => {
                if( !ok ) return;
                if( !Standalone.Core.SlotFxMod.TryWrite( res, bytes ) ) return;
                Dalamud.OkNotification( $"已导出 {Path.GetFileName( res )} / Exported {Path.GetFileName( res )}" );
            } );
        }

        /// <summary>standalone: loads a newly synthesized blank file into this document.</summary>
        public bool CreateBlank() {
            try {
                var (data, name) = Standalone.Core.BlankFiles.Create( Extension );
                using var ms = new MemoryStream( data );
                using var reader = new BinaryReader( ms );
                var fresh = FileFromReader( reader, false );
                if( fresh == null ) return false;
                File?.Dispose();
                File = fresh;
                Source = new SelectResult( SelectResultType.GameMisc, name, $"[NEW] {name}", name );
                SourceTextInput = "";
                WriteFile( WriteLocation );
                Dalamud.OkNotification( Standalone.Core.BlankFiles.IsTemplate( Extension ) ? $"已从游戏模板新建 {name} / Created {name} from a game template" : $"已新建空白文件 {name} / Created blank {name}" );
                return true;
            }
            catch( Exception e ) {
                Dalamud.Error( e, $"Could not create blank .{Extension}" );
                Dalamud.ErrorNotification( e.Message );
                return false;
            }
        }

        public void Update() => Update(false);

        private void Update(bool force) {
            if( !force && ( DateTime.Now - LastUpdate ).TotalSeconds <= 0.2 ) return;
            LastUpdate = DateTime.Now;

            File?.Update();

            var newWriteLocation = Manager.NewWriteLocation;
            WriteFile( newWriteLocation );
            WriteLocation = newWriteLocation;
            Plugin.AddCustomBackupLocation( Replace, WriteLocation );

            if( File != null && !ReplacePath.Contains( ".sklb" ) ) {
                Plugin.ResourceLoader.ReloadPath( ReplacePath, WriteLocation, File.GetPapIds(), File.GetPapTypes() );
            }

            Plugin.ResourceLoader.ReRender();
        }

        // =======================

        protected void LoadWorkspace( string localPath, string relativeLocation, string name, SelectResult source, SelectResult replace, bool disabled ) {
            Name = name ?? "";
            Source = source;
            Replace = replace;
            Disabled = disabled;

            SourceTextInput = "";
            ReplaceTextInput = "";

            LoadLocal( WorkspaceUtils.ResolveWorkspacePath( relativeLocation, localPath ), false );
            File?.Verified = VerifiedStatus.WORKSPACE;
            WriteFile( WriteLocation );
        }

        public string GetExportSource() => SourceDisplay;

        public string GetExportReplace() => DisplayName;

        public bool CanExport() => File != null && !string.IsNullOrEmpty( ReplacePath );

        public void PenumbraExport( string modFolder, string groupOption, Dictionary<string, string> filesOut ) {
            var path = ReplacePath;
            if( string.IsNullOrEmpty( path ) || File == null ) return;
            var data = File.ToBytes();

            PenumbraUtils.WriteBytes( data, modFolder, groupOption, path, filesOut );
        }

        public void TextoolsExport( BinaryWriter writer, List<TTMPL_Simple> simplePartsOut, ref int modOffset ) {
            var path = ReplacePath;
            if( string.IsNullOrEmpty( path ) || File == null ) return;

            var modData = TexToolsUtils.CreateType2Data( File.ToBytes() );
            simplePartsOut.Add( TexToolsUtils.CreateModResource( path, modOffset, modData.Length ) );
            writer.Write( modData );
            modOffset += modData.Length;
        }

        public abstract S GetWorkspaceMeta( string newPath, int windowIdx );

        public void WorkspaceExport( List<S> meta, string rootPath, string newPath, int windowIdx ) {
            if( File == null ) return;

            var newFullPath = Path.Combine( rootPath, newPath );
            System.IO.File.WriteAllBytes( newFullPath, File.ToBytes() );
            meta.Add( GetWorkspaceMeta( newPath, windowIdx ) );
        }

        // ====== DRAWING ==========

        public virtual void CheckKeybinds() {
            if( Plugin.Configuration.UpdateKeybind.KeyPressed() ) Update();
        }

        public void Draw() {
            if( Plugin.Configuration.WriteLocationError ) {
                ImGui.TextWrapped( UiText.Text( $"VFXEditor does not have access to {Plugin.Configuration.WriteLocation}. Please go to [File > Settings] and change it, then restart your game" ) );
                return;
            }

            if( File != null && Standalone.Editor.Pages.New ) { // standalone: one line says where it came from; the rest opens when needed
                DrawSourceLine();
                if( !Standalone.Editor.Pages.SourceOpen ) { DrawBody(); return; }
            }

            var searchWidth = ImGui.GetContentRegionAvail().X - 160 - 125;

            using( var style = ImRaii.PushStyle( ImGuiStyleVar.WindowPadding, new Vector2( 0 ) ) )
            using( var _ = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 0 ) ) ) {
                ImGui.Columns( 3, "Columns", false );
                ImGui.SetColumnWidth( 0, 160 );
            }
            DrawInputTextColumn();

            using( var _ = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 0 ) ) ) {
                ImGui.NextColumn();
                ImGui.SetColumnWidth( 1, searchWidth );
            }
            DrawSearchBarsColumn();

            using( var _ = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 0 ) ) ) {
                ImGui.NextColumn();
                ImGui.SetColumnWidth( 2, 126 );
            }
            DrawExtraColumn();

            ImGui.Columns( 1 );

            DrawBody();
        }

        /// <summary>standalone: what is open and what it replaces, in one line.</summary>
        private void DrawSourceLine() {
            var open = Standalone.Editor.Pages.SourceOpen;
            var replace = Replace == null ? Standalone.Gui.T( "未设置替换目标¦Replaces nothing yet" ) : Standalone.Gui.T( $"替换 {ReplaceDisplay}¦Replaces {ReplaceDisplay}" );
            if( Disabled ) replace += Standalone.Gui.T( "（已停用）¦ (off)" );
            var at = ImGui.GetCursorScreenPos();
            var size = new Vector2( ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight() );
            if( ImGui.InvisibleButton( "##source", size ) ) Standalone.Editor.Pages.SourceOpen = !open;
            var hovered = ImGui.IsItemHovered();
            if( hovered ) ImGui.SetTooltip( $"{SourceDisplay}\n{replace}\n{Standalone.Gui.T( "点击展开，可换文件或设置替换目标¦Click to open: choose another file, or what it replaces" )}" );
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled( at, at + size, ImGui.GetColorU32( hovered ? Standalone.Gui.AeInputBg : Standalone.Gui.AeCardBg ), 3 );
            var y = at.Y + ( size.Y - ImGui.GetFontSize() ) / 2;
            var x = at.X + 8;
            void Put( string text, uint color, float width ) { text = Standalone.Editor.Pages.Fit( text, width ); draw.AddText( new Vector2( x, y ), color, text ); x += ImGui.CalcTextSize( text ).X + 10; }
            Put( ( open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight ).ToIconString(), 0xFF9A9A9A, 40 );
            var room = at.X + size.X - x - 16;
            var right = MathF.Min( ImGui.CalcTextSize( replace ).X, room * 0.45f );
            var source = SourceDisplay ?? "";
            var name = source[( source.LastIndexOfAny( ['/', '\\'] ) + 1 )..];
            Put( name, 0xFFE6E6E6, room - right );
            x = MathF.Max( x, at.X + size.X - 8 - right );
            Put( replace, Replace == null ? 0xFF8A8A8A : 0xFFB8D8FF, right + 1 );
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 2 );
        }

        protected virtual void DrawInputTextColumn() {
            var pos = ImGui.GetCursorScreenPos() + new Vector2( 5, 0 );
            var height = ImGui.GetFrameHeight();
            var spacing = ImGui.GetStyle().ItemSpacing.Y;

            var radius = 5f;
            var width = 15f;
            var segmentResolution = 10;
            var thickness = 2;

            var arrowHeight = 8;
            var arrowWidth = 8;

            var drawList = ImGui.GetWindowDrawList();
            var topLeft = pos + new Vector2( 0, height * 0.5f );
            var topRight = topLeft + new Vector2( width, 0 );
            var bottomRight = pos + new Vector2( width, height * 1.5f + spacing - 1 );
            var bottomLeft = new Vector2( topLeft.X, bottomRight.Y );

            var hovered = ImGui.IsWindowFocused( ImGuiFocusedFlags.RootWindow ) && ImGui.IsMouseHoveringRect( topLeft - new Vector2( 5, 5 ), bottomRight + new Vector2( 5, 5 ) );

            var color = hovered ?
                ImGui.ColorConvertFloat4ToU32( UiUtils.DALAMUD_ORANGE ) :
                ( Disabled ?
                    ImGui.ColorConvertFloat4ToU32( UiUtils.RED_COLOR ) :
                    ImGui.GetColorU32( ImGuiCol.TextDisabled )
               );

            if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) Disabled = !Disabled;

            var topLeftCurveCenter = new Vector2( topLeft.X + radius, topLeft.Y + radius );
            var bottomLeftCurveCenter = new Vector2( bottomLeft.X + radius, bottomLeft.Y - radius );

            drawList.PathArcTo( topLeftCurveCenter, radius, DegreesToRadians( 180 ), DegreesToRadians( 270 ), segmentResolution );
            drawList.PathStroke( color, ImDrawFlags.None, thickness );

            drawList.PathArcTo( bottomLeftCurveCenter, radius, DegreesToRadians( 90 ), DegreesToRadians( 180 ), segmentResolution );
            drawList.PathStroke( color, ImDrawFlags.None, thickness );

            drawList.AddLine( topLeft + new Vector2( -0.5f, radius - 0.5f ), bottomLeft + new Vector2( -0.5f, -radius + 0.5f ), color, thickness );
            drawList.AddLine( topLeft + new Vector2( radius - 0.5f, -0.5f ), topRight + new Vector2( 0, -0.5f ), color, thickness );
            drawList.AddLine( bottomLeft + new Vector2( radius - 0.5f, -0.5f ), bottomRight + new Vector2( -4, -0.5f ), color, thickness );

            if( Disabled ) {
                var crossCenter = bottomRight + new Vector2( -4, 0 );
                var crossHeight = arrowHeight / 2;

                drawList.AddLine( crossCenter + new Vector2( crossHeight, crossHeight ), crossCenter + new Vector2( -crossHeight, -crossHeight ), color, thickness );
                drawList.AddLine( crossCenter + new Vector2( -crossHeight, crossHeight ), crossCenter + new Vector2( crossHeight, -crossHeight ), color, thickness );
            }
            else {
                drawList.AddTriangleFilled( bottomRight, bottomRight + new Vector2( -arrowWidth, arrowHeight / 2 ), bottomRight + new Vector2( -arrowWidth, -arrowHeight / 2 ), color );
            }

            if( hovered ) UiUtils.Tooltip( "Toggle replacement", true );

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 2 );
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + 25 );
            ImGui.Text( UiText.Text( $"Loaded {Id}" ) );

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 5 );
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + 25 );
            ImGui.Text( UiText.Text( $"{Id} Being Replaced" ) );
        }

        private static float DegreesToRadians( float degrees ) => MathF.PI / 180 * degrees;

        protected void DrawSearchBarsColumn() {
            var timesWidth = UiUtils.GetPaddedIconSize( FontAwesomeIcon.Times );
            var searchWidth = UiUtils.GetPaddedIconSize( FontAwesomeIcon.Search );
            // 3 * 2 for spacing, 25 for some more padding
            var inputWidth = ImGui.GetColumnWidth() - timesWidth - searchWidth - ( 3 * 2 ) - 20;

            DisplaySourceBar( inputWidth );
            DisplayReplaceBar( inputWidth );
        }

        protected virtual void DrawExtraColumn() { }

        // ====== TEXT INPUTS ============

        protected void DisplaySourceBar( float inputSize ) {
            using var _ = ImRaii.PushId( "Source" );
            using var style = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 3, 4 ) );

            var reloadWidth = UiUtils.GetIconSize( FontAwesomeIcon.Sync ).X;
            var replaceWidth = UiUtils.GetIconSize( FontAwesomeIcon.Upload ).Y;

            inputSize -= ( reloadWidth + replaceWidth + ( ImGui.GetStyle().FramePadding.X * 4 ) + 6 );

            // Remove
            using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                if( UiUtils.TransparentButton( FontAwesomeIcon.Times.ToIconString(), Standalone.Gui.Modern ? new Vector4( 0.6f, 0.6f, 0.6f, 1 ) : UiUtils.RED_COLOR ) ) RemoveSource();
                if( Standalone.Gui.Modern && ImGui.IsItemHovered() ) Standalone.Gui.SetTooltip( "清空¦Clear" );
            }

            if( DrawBar( inputSize, SourceDisplay, ref SourceTextInput, Source, Manager.SourceSelect.Focused, out var result ) ) SetSource( result );

            // Local files
            using( var disabled = ImRaii.Disabled( !LocalSource ) )
            using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                ImGui.SameLine();
                if( ImGui.Button( UiText.Label( FontAwesomeIcon.Sync.ToIconString() ) ) ) {
                    Manager.SetSource( Source );
                    Dalamud.OkNotification( "Reloaded " + Source.Path );
                }
                ImGui.SameLine();
                if( ImGui.Button( UiText.Label( FontAwesomeIcon.Upload.ToIconString() ) ) ) {
                    if( Standalone.Core.SlotFxMod.TryWrite( Source.Path, File.ToBytes() ) ) Dalamud.OkNotification( "Exported to " + Source.Path );
                }
            }

            // Search
            ImGui.SameLine();
            using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                if( ImGui.Button( UiText.Label( FontAwesomeIcon.Search.ToIconString() ) ) ) Manager.ShowSource();
            }
        }

        protected void DisplayReplaceBar( float inputSize ) {
            using var _ = ImRaii.PushId( "Replace" );
            using var style = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 3, 4 ) );

            // Remove
            using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                if( UiUtils.TransparentButton( FontAwesomeIcon.Times.ToIconString(), Standalone.Gui.Modern ? new Vector4( 0.6f, 0.6f, 0.6f, 1 ) : UiUtils.RED_COLOR ) ) RemoveReplace();
                if( Standalone.Gui.Modern && ImGui.IsItemHovered() ) Standalone.Gui.SetTooltip( "清空¦Clear" );
            }

            if( DrawBar( inputSize, ReplaceDisplay, ref ReplaceTextInput, Replace, Manager.ReplaceSelect.Focused, out var result ) ) SetReplace( result );

            // Search
            ImGui.SameLine();
            using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                if( ImGui.Button( UiText.Label( FontAwesomeIcon.Search.ToIconString() ) ) ) Manager.ShowReplace();
            }
        }

        private bool DrawBar( float inputSize, string display, ref string inputText, SelectResult selectResult, bool highlight, out SelectResult result ) {
            using var border = ImRaii.PushStyle( ImGuiStyleVar.FrameBorderSize, 2f, highlight );
            using var borderColor = ImRaii.PushColor( ImGuiCol.Border, UiUtils.DALAMUD_YELLOW, highlight );

            var edited = false;
            result = null;

            ImGui.SameLine();
            ImGui.SetNextItemWidth( inputSize );
            using( var color = ImRaii.PushColor( ImGuiCol.TextDisabled, UiUtils.DALAMUD_YELLOW, selectResult != null ) ) {
                if( ImGui.InputTextWithHint( UiText.Label( "" ), display, ref inputText, 255, ImGuiInputTextFlags.EnterReturnsTrue ) ) {
                    var cleanedPath = inputText.Trim().Replace( "\\", "/" );
                    result = new SelectResult( SelectResultType.GamePath, cleanedPath, $"[GAME] {cleanedPath}", cleanedPath );
                    edited = true;
                    Plugin.Configuration.AddRecent( Manager.Configuration.RecentItems, result );
                }
            }
            DrawCopy( selectResult );
            return edited;
        }

        private static void DrawCopy( SelectResult result ) {
            if( result == null ) return;
            if( ImGui.IsItemClicked( ImGuiMouseButton.Right ) ) ImGui.OpenPopup( UiText.Label( "CopyPopup" ) );

            using var popup = ImRaii.Popup( UiText.Label( "CopyPopup" ) );
            if( !popup ) return;
            ImGui.TextDisabled( UiText.Text( result.Path ) );
            ImGui.SameLine();
            ImGui.SetCursorPos( ImGui.GetCursorPos() + new Vector2( 4, -2 ) );
            SelectUiUtils.Copy( result.Path );
        }

        // ==========================

        protected virtual void DisplayFileControls() {
            using( var blueBtn = ImRaii.PushColor( ImGuiCol.Button, Standalone.Gui.Accent ) )
            using( var blueHov = ImRaii.PushColor( ImGuiCol.ButtonHovered, Standalone.Gui.AeBlueActive ) ) {
                if( ImGui.Button( Standalone.Gui.T( $"读取游戏 .{Extension}¦Load game .{Extension}" ) + "##DocLoadGame" ) ) Manager.ShowSource();
            }
            UiUtils.Tooltip( Standalone.Gui.T( $"从 FFXIV 游戏数据、Penumbra 模组或本地加载 .{Extension} 文件¦Browse and load a .{Extension} file from game data, Penumbra or local disk" ) );

            if( Standalone.Core.BlankFiles.CanCreate( Extension ) && Standalone.Core.BlankFiles.Available( Extension ) ) {
                ImGui.SameLine( 0, 4 );
                if( ImGui.Button( Standalone.Gui.T( Standalone.Core.BlankFiles.NewShortLabel( Extension ) ) + "##DocBlank" ) ) CreateBlank();
                UiUtils.Tooltip( Standalone.Gui.T( Standalone.Core.BlankFiles.NewTooltip( Extension ) ) );
            }

            ImGui.SameLine( 0, 4 );
            if( UiUtils.OkButton( "UPDATE" ) ) Update();

            using( var spacing = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, ImGui.GetStyle().ItemInnerSpacing ) ) {
                ImGui.SameLine();
            }
            if( ImGui.Button( Standalone.Gui.T( $"导出 .{Extension}¦Export .{Extension}" ) + "##ExportRaw" ) ) ExportStandalone();
            UiUtils.Tooltip( Standalone.Gui.T( $"单独导出为 .{Extension} 文件（不依赖工程文件）¦Export as a standalone .{Extension} file" ) );

            if( File != null ) {
                ImGui.SameLine();
                using( ImRaii.Disabled( !File.Command.CanUndo ) )
                using( ImRaii.PushFont( UiBuilder.IconFont ) ) {
                    if( ImGui.Button( UiText.Label( FontAwesomeIcon.Undo.ToIconString() ) + "##DocUndo" ) ) {
                        if( File.Command.TryUndo() ) Standalone.Playback.Say( "已撤销¦Undid" );
                    }
                }
                if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Standalone.Gui.SetTooltip( "撤销（Ctrl+Z）¦Undo (Ctrl+Z)" );

                ImGui.SameLine();
                using( ImRaii.Disabled( !File.Command.CanRedo ) )
                using( ImRaii.PushFont( UiBuilder.IconFont ) ) {
                    if( ImGui.Button( UiText.Label( FontAwesomeIcon.Redo.ToIconString() ) + "##DocRedo" ) ) {
                        if( File.Command.TryRedo() ) Standalone.Playback.Say( "已重做¦Redid" );
                    }
                }
                if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Standalone.Gui.SetTooltip( "重做（Ctrl+Y）¦Redo (Ctrl+Y)" );
            }

            ImGui.SameLine();
            UiUtils.ShowVerifiedStatus( Verified );

            var warnings = GetWarningText();
            if( !string.IsNullOrEmpty( warnings ) ) {
                using var _ = ImRaii.PushColor( ImGuiCol.Text, UiUtils.RED_COLOR );
                ImGui.SameLine();
                using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                    ImGui.Text( UiText.Text( FontAwesomeIcon.ExclamationCircle.ToIconString() ) );
                }
                UiUtils.Tooltip( warnings );
            }
        }

        protected virtual string GetWarningText() => "";

        protected virtual void DrawBody() {
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 2 );
            ImGui.Separator();
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 5 );

            if( File == null ) {
                if( Standalone.Gui.Modern ) DrawStart(); // standalone
                else DisplayBeginHelpText();
                return;
            }

            DisplayFileControls();
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 5 );

            using var _ = ImRaii.PushId( "Body" );
            File.Draw();
        }

        public void DrawRename() {
            Name ??= "";
            using var _ = ImRaii.PushId( "Rename" );
            ImGui.InputTextWithHint( UiText.Label( "" ), ReplaceDisplay, ref Name, 64, ImGuiInputTextFlags.AutoSelectAll );
        }

        public virtual void Dispose() {
            File?.Dispose();
            File = null;
        }

        // ========================

        /// <summary>standalone: what an editor with nothing open offers: the effect editor its start page, the others the ways to open their kind of file.</summary>
        private void DrawStart() {
            if( this is VfxEditor.AvfxFormat.AvfxDocument && Standalone.Gui.StartPage != null ) { Standalone.Gui.StartPage(); return; }
            var width = Math.Min( ImGui.GetContentRegionAvail().X - 20, 520 * global::Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale );
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + Math.Max( 0, ( ImGui.GetContentRegionAvail().X - width ) / 2 ) );
            using var child = ImRaii.Child( "##start", new Vector2( width, 0 ) );
            ImGui.Dummy( new Vector2( 0, 10 ) );
            ImGui.TextUnformatted( Standalone.Gui.T( $"打开一个“{UiText.Text( Manager.Title )}”（.{Manager.Extension}）文件¦Open a {Manager.FormatName} (.{Manager.Extension}) file" ) );
            ImGui.Separator();
            ImGui.Spacing();
            var canBlank = Standalone.Core.BlankFiles.CanCreate( Extension );
            if( canBlank ) {
                using( ImRaii.Disabled( !Standalone.Core.BlankFiles.Available( Extension ) ) )
                    if( ImGui.Button( Standalone.Gui.T( Standalone.Core.BlankFiles.NewLabel( Extension ) ), new Vector2( width, ImGui.GetFrameHeight() * 1.6f ) ) ) CreateBlank();
                if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Standalone.Gui.SetTooltip( Standalone.Core.BlankFiles.NewTooltip( Extension ) );
                ImGui.Spacing();
            }
            var half = ( width - ImGui.GetStyle().ItemSpacing.X ) / 2;
            var tall = new Vector2( half, ImGui.GetFrameHeight() * 1.6f );
            if( ImGui.Button( Standalone.Gui.T( "从游戏里选…¦Pick from the game…" ), tall ) ) Manager.ShowSource();
            ImGui.SameLine();
            if( ImGui.Button( Standalone.Gui.T( "打开本地文件…（Ctrl+O）¦Open a local file… (Ctrl+O)" ), tall ) ) Standalone.Gui.OpenLocal?.Invoke();
            ImGui.Spacing();
            ImGui.TextDisabled( Standalone.Gui.T( "最近打开¦Opened recently" ) );
            var recent = Manager.Configuration.RecentItems;
            if( recent.Count == 0 ) ImGui.TextDisabled( Standalone.Gui.T( "  还没有¦  None yet" ) );
            for( var i = recent.Count - 1; i >= 0 && i >= recent.Count - 8; i-- ) {
                var item = recent[i];
                if( ImGui.Selectable( $"  {item.DisplayString ?? item.Path}##{i}" ) ) { SetSource( item ); break; }
                if( ImGui.IsItemHovered() ) Standalone.Gui.SetTooltip( item.Path );
            }
            ImGui.Spacing();
            ImGui.TextDisabled( Standalone.Gui.T( $"也可以把 .{Manager.Extension} 文件直接拖进窗口¦Or drop a .{Manager.Extension} file on the window" ) );
        }

        protected static void DisplayBeginHelpText() {
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 15 );

            var availWidth = ImGui.GetContentRegionMax().X;
            var width = availWidth > 500 ? 500 : availWidth; // cap out at 300
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + ( availWidth - width ) / 2 );
            using var child = ImRaii.Child( "HelpTextChild", new Vector2( width, -1 ) );

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 30 );

            var buttonWidth = ImGui.GetContentRegionMax().X - ImGui.GetStyle().FramePadding.X * 2;

            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.41764705882f, 0.41764705882f, 0.41764705882f, 1 ) );
            if( ImGui.Button( UiText.Label( "Wiki + Guides" ), new Vector2( buttonWidth, 0 ) ) ) {
                UiUtils.OpenUrl( "https://github.com/0ceal0t/Dalamud-VFXEditor/wiki" );
            }
            ImGui.PopStyleColor();

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 2 );

            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.21764705882f, 0.21764705882f, 0.21764705882f, 1 ) );
            if( ImGui.Button( UiText.Label( "Github" ), new Vector2( buttonWidth, 0 ) ) ) {
                UiUtils.OpenUrl( "https://github.com/0ceal0t/Dalamud-VFXEditor" );
            }
            ImGui.PopStyleColor();

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 2 );

            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.21764705882f, 0.21764705882f, 0.21764705882f, 1 ) );
            if( ImGui.Button( UiText.Label( "Report an Issue" ), new Vector2( buttonWidth, 0 ) ) ) {
                UiUtils.OpenUrl( "https://github.com/0ceal0t/Dalamud-VFXEditor/issues" );
            }
            ImGui.PopStyleColor();

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 2 );

            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.33725490196f, 0.38431372549f, 0.96470588235f, 1 ) );
            if( ImGui.Button( UiText.Label( "XIVLauncher Discord" ), new Vector2( buttonWidth, 0 ) ) ) {
                UiUtils.OpenUrl( "https://discord.gg/3NMcUV5" );
            }
            ImGui.PopStyleColor();
        }

        private static readonly string WarningText = "请勿修改位移类技能（突进、后跳等）；编辑 .tmb 或 .pap 文件前请先阅读教程说明¦DO NOT modify movement abilities (dashes, backflips). Please read a guide before attempting to modify a .tmb or .pap file";

        protected static void DrawAnimationWarning() {
            using var color = ImRaii.PushColor( ImGuiCol.Border, new Vector4( 1, 0, 0, 0.3f ) );
            color.Push( ImGuiCol.ChildBg, new Vector4( 1, 0, 0, 0.1f ) );

            var style = ImGui.GetStyle();
            var iconSize = UiUtils.GetIconSize( FontAwesomeIcon.Globe ) + 2 * style.FramePadding;
            var textWidth = ImGui.GetContentRegionAvail().X - ( 2 * style.WindowPadding.X ) - ( 2 * style.ItemSpacing.X ) - iconSize.X;
            var warning = VfxEditor.Standalone.Gui.T( WarningText );
            var textSize = ImGui.CalcTextSize( warning, wrapWidth: textWidth );

            using var child = ImRaii.Child( "Warning", new Vector2( -1, Math.Max( textSize.Y, iconSize.Y ) + ( 2 * style.WindowPadding.Y ) ), true, ImGuiWindowFlags.NoScrollbar );
            using( var _ = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 0 ) ) ) {
                ImGui.Columns( 2, "##WarningColumns", false );
                ImGui.SetColumnWidth( 0, textWidth );
            }

            using( var textColor = ImRaii.PushColor( ImGuiCol.Text, 0xFF4A67FF ) ) {
                ImGui.TextWrapped( warning );
            }

            ImGui.NextColumn();
            ImGui.SetColumnWidth( 1, iconSize.X + ( 2 * style.ItemSpacing.X ) );

            using var font = ImRaii.PushFont( UiBuilder.IconFont );
            if( ImGui.Button( UiText.Label( FontAwesomeIcon.Globe.ToIconString() ) ) ) UiUtils.OpenUrl( "https://github.com/0ceal0t/Dalamud-VFXEditor/wiki" );

            ImGui.Columns( 1 );
        }
    }
}
