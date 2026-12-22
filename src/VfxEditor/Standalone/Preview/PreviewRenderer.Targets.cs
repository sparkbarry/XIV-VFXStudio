using SharpDX.Direct3D11;
using System;

namespace VfxEditor.Standalone.Preview {
    public sealed partial class PreviewRenderer {
        /// <summary>
        /// The textures of one picture. A split view has one for each of its pictures, so each keeps its size and stays on the
        /// screen while others are drawn; shaders, meshes and settings are shared.
        /// </summary>
        public sealed class Targets : IDisposable {
            internal Texture2D Hdr, Behind, Color, Depth, Over;
            internal RenderTargetView HdrView, ColorView, OverView;
            internal ShaderResourceView HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv;
            internal DepthStencilView DepthView, DepthReadView;
            internal int Width, Height;

            public void Dispose() {
                foreach( IDisposable part in new IDisposable[] { HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv, HdrView, ColorView, OverView, DepthView, DepthReadView, Hdr, Behind, Color, Depth, Over } ) part?.Dispose();
                (Hdr, Behind, Color, Depth, Over) = (null, null, null, null, null);
                (HdrView, ColorView, OverView) = (null, null, null);
                (HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv) = (null, null, null, null, null);
                (DepthView, DepthReadView, Width, Height) = (null, null, 0, 0);
            }
        }

        private Targets Using = new();

        /// <summary>From here on draws into, picks from and outputs this picture.</summary>
        public void Use( Targets to ) {
            if( to == Using ) return;
            var from = Using;
            (from.Hdr, from.Behind, from.Color, from.Depth, from.Over) = (HdrTexture, BehindTexture, ColorTexture, DepthTexture, OverTexture);
            (from.HdrView, from.ColorView, from.OverView) = (HdrView, ColorView, OverView);
            (from.HdrSrv, from.BehindSrv, from.ColorSrv, from.DepthSrv, from.OverSrv) = (HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv);
            (from.DepthView, from.DepthReadView, from.Width, from.Height) = (DepthView, DepthReadView, Width, Height);

            (HdrTexture, BehindTexture, ColorTexture, DepthTexture, OverTexture) = (to.Hdr, to.Behind, to.Color, to.Depth, to.Over);
            (HdrView, ColorView, OverView) = (to.HdrView, to.ColorView, to.OverView);
            (HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv) = (to.HdrSrv, to.BehindSrv, to.ColorSrv, to.DepthSrv, to.OverSrv);
            (DepthView, DepthReadView, Width, Height) = (to.DepthView, to.DepthReadView, to.Width, to.Height);
            Using = to;
        }

        /// <summary>Gives back the memory of a picture that is no longer shown. The one in use stays.</summary>
        public void Free( Targets targets ) {
            if( targets != Using ) targets.Dispose();
        }
    }
}
