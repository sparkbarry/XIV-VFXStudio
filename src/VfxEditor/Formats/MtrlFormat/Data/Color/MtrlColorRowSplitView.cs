using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using System.Collections.Generic;
using System.Numerics;
using VfxEditor.Ui.Components.SplitViews;

namespace VfxEditor.Formats.MtrlFormat.Data.Color {
    public class MtrlColorRowSplitView<T> : UiSplitView<T> where T : MtrlColorRowBase {
        public MtrlColorRowSplitView( List<T> rows ) : base( "Row", rows, false ) { }

        public override string GetText( T item, int idx ) => $"#{idx}"; // standalone

        // standalone: the row under the mouse, for the preview
        private int HoveredNow = -1, HoveredAt = -10;
        public int Hovered => ImGui.GetFrameCount() - HoveredAt <= 1 ? HoveredNow : -1;
        private T Shown;

        /// <summary>standalone: which rows the material's textures use; null when that is not known. The others fold away.</summary>
        public System.Func<int, bool> Used;

        protected override void DrawLeftColumn() {
            Settle();
            if( Selected == null && Items.Count > 0 ) Selected = Items[0];
            var folded = 0;
            for( var idx = 0; idx < Items.Count; idx++ ) {
                if( Used?.Invoke( idx ) == false ) folded++;
                else DrawRow( idx );
            }
            if( folded == 0 ) return;
            var into = Selected != Shown && Used( Items.IndexOf( Selected ) ) == false;
            if( into ) ImGui.SetNextItemOpen( true );
            if( !ImGui.TreeNodeEx( $"{Standalone.Gui.T( $"没用到的 {folded} 行¦{folded} rows not used" )}###unused", ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth ) ) return;
            for( var idx = 0; idx < Items.Count; idx++ ) if( !Used( idx ) ) DrawRow( idx );
        }

        // The whole row is blue with a bar on its left, and comes into view when it is chosen elsewhere
        private void DrawRow( int idx ) {
            if( Standalone.Editor.Pages.Hides( GetText( Items[idx], idx ) ) ) return;
            using var _ = ImRaii.PushId( idx );
            var chosen = Selected == Items[idx];
            var at = ImGui.GetCursorScreenPos();
            var end = at + new Vector2( ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight() );
            if( chosen ) {
                var draw = ImGui.GetWindowDrawList();
                draw.AddRectFilled( at, end, ImGui.GetColorU32( Standalone.Gui.AeBlueActive with { W = 0.35f } ), 2 );
                draw.AddRectFilled( at, new Vector2( at.X + 3, end.Y ), ImGui.GetColorU32( Standalone.Gui.AeBlueActive ) );
                if( Shown != Selected && !ImGui.IsRectVisible( at, end ) ) ImGui.SetScrollHereY( 0.5f );
                Shown = Selected;
            }
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + 7 );
            if( Items[idx].DrawLeftItem( idx, chosen ) ) Selected = Items[idx];
            if( ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect( at, end ) ) (HoveredNow, HoveredAt) = (idx, ImGui.GetFrameCount());
        }
    }
}
