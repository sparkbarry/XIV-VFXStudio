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

        protected override void DrawLeftColumn() {
            Settle();
            if( Selected == null && Items.Count > 0 ) Selected = Items[0];
            for( var idx = 0; idx < Items.Count; idx++ ) {
                using var _ = ImRaii.PushId( idx );
                // standalone: the whole row is blue with a bar on its left, and comes into view when it is chosen elsewhere
                var chosen = Selected == Items[idx];
                var at = ImGui.GetCursorScreenPos();
                var end = at + new Vector2( ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight() );
                if( chosen ) {
                    var draw = ImGui.GetWindowDrawList();
                    draw.AddRectFilled( at, end, ImGui.GetColorU32( Standalone.Gui.AeBlueActive with { W = 0.35f } ), 2 );
                    draw.AddRectFilled( at - new Vector2( 4, 0 ), new Vector2( at.X - 1, end.Y ), ImGui.GetColorU32( Standalone.Gui.AeBlueActive ) );
                    if( Shown != Selected && !ImGui.IsRectVisible( at, end ) ) ImGui.SetScrollHereY( 0.5f );
                    Shown = Selected;
                }
                if( Items[idx].DrawLeftItem( idx, chosen ) ) Selected = Items[idx];
                if( ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect( at, end ) ) (HoveredNow, HoveredAt) = (idx, ImGui.GetFrameCount());
            }
        }
    }
}
