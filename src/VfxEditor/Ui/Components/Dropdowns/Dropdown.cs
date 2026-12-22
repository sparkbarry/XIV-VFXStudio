using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Numerics;
using VfxEditor.Ui.Components.Base;
using VfxEditor.Utils;

namespace VfxEditor.Ui.Components {
    public abstract class Dropdown<T> : SelectView<T> where T : class {
        public Dropdown( string id, List<T> items ) : base( id, items ) { }

        protected abstract void DrawSelected();

        protected virtual void DrawSelectItem( T item, int idx ) {
            var isColored = DoColor( item, out var col );

            using var color = ImRaii.PushColor( ImGuiCol.Text, col, isColored );
            using var _ = ImRaii.PushId( idx );

            if( ImGui.Selectable( UiText.Label( GetText( item, idx ) ), item == Selected ) ) { Selected = item; VfxEditor.Standalone.Reveal.Click( item ); } // standalone: the preview marks it
        }

        protected virtual bool DoColor( T item, out Vector4 color ) {
            color = new( 1 );
            return false;
        }

        protected virtual void DrawControls() { }

        /// <summary>standalone: the item that something picked in the preview is part of.</summary>
        protected virtual T Holding( object target ) => null;

        public void Draw() {
            using var _ = ImRaii.PushId( Id );

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 3 );
            if( Selected != null && !Items.Contains( Selected ) ) Selected = null;
            if( VfxEditor.Standalone.Reveal.Active && VfxEditor.Standalone.Reveal.Target is T shown && Items.Contains( shown ) ) Selected = shown; // standalone: picked in the preview
            else if( VfxEditor.Standalone.Reveal.Active && Holding( VfxEditor.Standalone.Reveal.Target ) is { } holder ) Selected = holder; // standalone: or the item it is in
            if( Selected == null && Items.Count > 0 && VfxEditor.Standalone.Gui.Modern ) Selected = Items[0]; // standalone: shown at once, not after another click

            if( Standalone.Editor.Pages.New ) { // standalone
                Standalone.Editor.Pages.Picker( Items, Selected, GetText, item => { Selected = item; VfxEditor.Standalone.Reveal.Click( item ); }, DrawControls, () => {
                    for( var idx = 0; idx < Items.Count; idx++ ) if( !Standalone.Editor.Pages.Hides( GetText( Items[idx], idx ) ) ) DrawSelectItem( Items[idx], idx );
                } );
                ImGui.Dummy( new Vector2( 0, 2 ) );
                using var item = ImRaii.PushId( Items.IndexOf( Selected ) );
                if( Selected != null ) DrawSelected();
                else ImGui.TextDisabled( Standalone.Gui.T( "还没有内容¦Nothing here yet" ) );
                return;
            }

            using( var style = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, new Vector2( 2, 4 ) ) ) {
                var leftRightSize = UiUtils.GetPaddedIconSize( FontAwesomeIcon.ChevronLeft ) - 5;
                var inputSize = UiUtils.GetOffsetInputSize( leftRightSize * 2 );

                DrawLeftRight();

                ImGui.SameLine();
                ImGui.SetNextItemWidth( inputSize );
                DrawCombo();
            }

            DrawControls();

            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 3 );
            ImGui.Separator();
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 3 );

            using var __ = ImRaii.PushId( Items.IndexOf( Selected ) );

            if( Selected != null ) DrawSelected();
            else ImGui.Text( UiText.Text( "Select an item..." ) );
        }

        private void DrawLeftRight() {
            using var font = ImRaii.PushFont( UiBuilder.IconFont );
            var index = Selected == null ? -1 : Items.IndexOf( Selected );

            if( UiUtils.DisabledTransparentButton( FontAwesomeIcon.ChevronLeft.ToIconString(), new Vector4( 1 ), Selected != null && index > 0 ) ) {
                Selected = Items[index - 1];
            }

            ImGui.SameLine();
            if( UiUtils.DisabledTransparentButton( FontAwesomeIcon.ChevronRight.ToIconString(), new Vector4( 1 ), Selected != null && index < ( Items.Count - 1 ) ) ) {
                Selected = Items[index + 1];
            }
        }

        private void DrawCombo() {
            Vector4 col = new( 1 );
            var isColored = Selected != null && DoColor( Selected, out col );
            using var color = ImRaii.PushColor( ImGuiCol.Text, col, isColored );
            using var combo = ImRaii.Combo( UiText.Label( "##Combo" ), UiText.Text( Selected == null ? "[NONE]" : GetText( Selected, Items.IndexOf( Selected ) ) ) );
            if( !combo ) return;
            if( isColored ) color.Pop();

            for( var idx = 0; idx < Items.Count; idx++ ) DrawSelectItem( Items[idx], idx );
        }

        // ===========

        protected void DrawNewDeleteControls( Action onNew, Action<T> onDelete ) {
            using var style = ImRaii.PushStyle( ImGuiStyleVar.ItemSpacing, ImGui.GetStyle().ItemInnerSpacing );
            DrawNewControl( onNew );
            DrawDeleteControl( onDelete );
        }

        protected void DrawNewControl( Action onNew) {
            if( onNew != null ) {
                using var font = ImRaii.PushFont( UiBuilder.IconFont );
                ImGui.SameLine();
                if( ImGui.Button( UiText.Label( FontAwesomeIcon.Plus.ToIconString() ) ) ) onNew();
            }
        }

        protected void DrawDeleteControl( Action<T> onDelete ) {
            using var disabled = ImRaii.Disabled( Selected == null );
            if( onDelete != null ) {
                using var font = ImRaii.PushFont( UiBuilder.IconFont );
                ImGui.SameLine();
                if( UiUtils.RemoveButton( FontAwesomeIcon.Trash.ToIconString() ) && Items.Contains( Selected ) ) {
                    onDelete( Selected );
                    Selected = null;
                }
            }
        }
    }
}
