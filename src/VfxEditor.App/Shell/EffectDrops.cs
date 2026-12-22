using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;

namespace VfxEditor.App;

/// <summary>
/// What can be dragged onto an effect. The outline and the preview take every kind listed here, so something new to drag
/// (a preset of the user's own) only has to add itself.
/// </summary>
internal static class EffectDrops {
    /// <param name="NeedsNodes">It goes onto parts of the open effect, rather than being an effect of its own.</param>
    /// <param name="Drop">The effect that is open, and the parts it was dropped on.</param>
    public sealed record Kind( string Payload, bool NeedsNodes, Action<AvfxFile?, List<AvfxNode>> Drop );
    public static readonly List<Kind> Kinds = [];

    /// <summary>Between BeginDragDropTarget and EndDragDropTarget.</summary>
    public static unsafe void Accept( EffectSelection selection, Func<List<AvfxNode>> where ) {
        foreach( var kind in Kinds ) {
            if( kind.NeedsNodes && selection.File == null || ImGui.AcceptDragDropPayload( kind.Payload ).Handle == null ) continue;
            kind.Drop( selection.File, kind.NeedsNodes ? where() : [] );
            return;
        }
    }
}
