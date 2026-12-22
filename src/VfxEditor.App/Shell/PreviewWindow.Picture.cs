using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

internal sealed partial class PreviewWindow {
    /// <summary>The effect as the preview shows it now, from the same side and in the same colours, without the characters and the grid. Null while there is none.</summary>
    public byte[]? Picture( int width, int height ) {
        if( Runtime is not { Particles.Count: > 0 } ) return null;
        // With a renderer of its own: the preview's picture may already be on this frame's list of things to draw
        using var renderer = new PreviewRenderer( Renderer.Device ) { Look = Renderer.Look, ShowGrid = false, ShowGround = false, ShowCharacters = false, ShowCamera = false };
        renderer.Resize( width, height );
        renderer.Render( Runtime, Camera );
        return FrameCapture.CapturePng( renderer.Device, renderer.OutputTexture );
    }
}
