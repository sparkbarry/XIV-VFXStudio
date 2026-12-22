using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System;
using TeximpNet;
using VfxEditor.FileBrowser;
using VfxEditor.Formats.TextureFormat.Ui;
using Surface = TeximpNet.Surface;

namespace VfxEditor.Formats.TextureFormat.Textures {
    public abstract class TextureDrawable {
        protected string GamePath = "";

        private int[] ResizeInput;

        public TextureDrawable( string gamePath ) {
            GamePath = gamePath.Trim( '\0' );
        }

        protected abstract TexturePreview GetPreview();
        /// <summary>standalone: the picture itself, to draw it any size.</summary>
        public TexturePreview Picture => GetPreview();
        protected abstract TextureDataFile GetRawData();

        protected abstract void OnReplace( string importPath );

        public abstract void DrawFullImage();
        public abstract void DrawImage();
        public abstract void DrawImage( uint u, uint v, uint w, uint h );
        public abstract void DrawImage( float height );

        protected abstract void DrawControls();

        public void Draw() {
            DrawImage();
            DrawControls();
        }

        public void Draw( uint u, uint v, uint w, uint h, bool controls ) {
            DrawImage( u, v, w, h );
            if( controls ) DrawControls();
        }

        protected void DrawExportReplaceButtons() {
            var styleRef = ImGui.GetStyle();
            var padX = styleRef.FramePadding.X * 2f;
            var spX = styleRef.ItemInnerSpacing.X;
            var iconW = ImGui.GetFrameHeight();

            void NextOnLine( float nextWidth ) {
                var endX = ImGui.GetItemRectMax().X;
                var winMaxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
                if( endX + spX + nextWidth <= winMaxX ) ImGui.SameLine( 0, spX );
            }

            using( var style = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, styleRef.ItemInnerSpacing ) ) {
                if( ImGui.Button( UiText.Label( "Export" ) ) ) ImGui.OpenPopup( UiText.Label( "TexExport" ) );

                var replaceLabel = UiText.Label( "Replace" );
                NextOnLine( ImGui.CalcTextSize( replaceLabel ).X + padX );
                if( ImGui.Button( replaceLabel ) ) ImportDialog();

                NextOnLine( iconW );
                using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                    if( ImGui.Button( UiText.Label( FontAwesomeIcon.Edit.ToIconString() ) ) ) ImGui.OpenPopup( UiText.Label( "Edit" ) );
                }
                if( ImGui.IsItemHovered() ) Standalone.Gui.SetTooltip( "编辑图片（缩放/灰度/翻转/旋转）¦Edit image (resize/grayscale/flip/rotate)" );

                NextOnLine( iconW );
                DrawSettingsCog( sameLine: false );
            }

            if( ImGui.BeginPopup( UiText.Label( "TexExport" ) ) ) {
                if( ImGui.Selectable( UiText.Label( ".png" ) ) ) GetRawData()?.SavePngDialog();
                if( ImGui.Selectable( UiText.Label( ".dds" ) ) ) GetRawData()?.SaveDdsDialog();
                if( ImGui.Selectable( UiText.Label( ".atex" ) ) ) GetRawData()?.SaveTexDialog( "atex" );
                if( ImGui.Selectable( UiText.Label( ".tex" ) ) ) GetRawData()?.SaveTexDialog( "tex" );
                ImGui.EndPopup();
            }

            if( ImGui.BeginPopup( UiText.Label( "Edit" ) ) ) {
                if( ResizeInput == null && GetPreview() != null ) ResizeInput = [GetPreview().Width, GetPreview().Height];
                ResizeInput ??= [256, 256];
                var scale = global::Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
                ImGui.SetNextItemWidth( 130f * scale );
                ImGui.InputInt( UiText.Label( "##Resize" ), ResizeInput );
                using( var style = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, ImGui.GetStyle().ItemInnerSpacing ) ) {
                    ImGui.SameLine();
                    if( ImGui.Button( UiText.Label( "Resize" ) ) ) {
                        ApplyEdit( surface => surface.Resize( Math.Max( 1, ResizeInput[0] ), Math.Max( 1, ResizeInput[1] ), ImageFilter.Box ) );
                    }
                }

                if( ImGui.Selectable( UiText.Label( "Grayscale" ) ) ) {
                    ApplyEdit( surface => surface.ConvertTo( ImageConversion.ToGreyscale ) );
                }

                if( ImGui.Selectable( UiText.Label( "Flip Horizontally" ) ) ) {
                    ApplyEdit( surface => surface.FlipHorizontally() );
                }

                if( ImGui.Selectable( UiText.Label( "Flip Vertically" ) ) ) {
                    ApplyEdit( surface => surface.FlipVertically() );
                }

                if( ImGui.Selectable( UiText.Label( "Rotate Left" ) ) ) {
                    ApplyEdit( surface => surface.Rotate( 90 ) );
                }

                if( ImGui.Selectable( UiText.Label( "Rotate Right" ) ) ) {
                    ApplyEdit( surface => surface.Rotate( -90 ) );
                }

                ImGui.EndPopup();
            }

            DrawSettingsPopup();
        }

        private void ApplyEdit( Action<Surface> edit ) {
            try {
                var file = GetRawData();
                if( file == null ) return;
                var surface = file.GetPngData( out var pin );
                if( surface == null ) return;

                edit( surface );

                using( var to = System.IO.File.Create( TextureManager.TempPng ) ) surface.SaveToStream( ImageFormat.PNG, to );
                surface.Dispose();
                MemoryHelper.UnpinObject( pin );

                OnReplace( TextureManager.TempPng );
            }
            catch( Exception ex ) {
                Dalamud.Error( ex, "Could not edit image" );
            }
        }

        protected static void DrawSettingsCog( bool sameLine = true ) {
            if( sameLine ) ImGui.SameLine();
            using( var font = ImRaii.PushFont( UiBuilder.IconFont ) ) {
                if( ImGui.Button( UiText.Label( FontAwesomeIcon.Cog.ToIconString() ) ) ) ImGui.OpenPopup( UiText.Label( "Settings" ) );
            }
            if( ImGui.IsItemHovered() ) Standalone.Gui.SetTooltip( "PNG 导入设置¦.png import settings" );
        }

        protected static void DrawSettingsPopup() {
            using var popup = ImRaii.Popup( UiText.Label( "Settings" ) );
            if( !popup ) return;

            ImGui.TextDisabled( UiText.Text( ".png Import Settings" ) );

            TextureView.DrawPngSettings();
        }

        protected void ImportDialog() {
            FileBrowserManager.OpenFileDialog( "Select a File", "Image files{.png,.atex,.tex,.dds},.*", ( ok, res ) => {
                if( !ok ) return;
                try {
                    OnReplace( res );
                }
                catch( Exception e ) {
                    Dalamud.Error( e, "Could not import data" );
                }
            } );
        }
    }
}
