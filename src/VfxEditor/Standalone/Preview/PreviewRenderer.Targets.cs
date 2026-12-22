using SharpDX.Direct3D11;
using System;

namespace VfxEditor.Standalone.Preview {
    public sealed partial class PreviewRenderer {
        /// <summary>
        /// The textures of one picture. A split view has one for each of its pictures, so each keeps its size and stays on the
        /// screen while others are drawn; shaders, meshes and settings are shared.
        /// </summary>
        public sealed class Targets : IDisposable {
            internal Texture2D Hdr, Behind, Color, Depth, Over, Mark;
            internal RenderTargetView HdrView, ColorView, OverView, MarkView;
            internal ShaderResourceView HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv, MarkSrv;
            internal DepthStencilView DepthView, DepthReadView;
            internal int Width, Height;

            public void Dispose() {
                foreach( IDisposable part in new IDisposable[] { HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv, MarkSrv, HdrView, ColorView, OverView, MarkView, DepthView, DepthReadView, Hdr, Behind, Color, Depth, Over, Mark } ) part?.Dispose();
                (Hdr, Behind, Color, Depth, Over, Mark) = (null, null, null, null, null, null);
                (HdrView, ColorView, OverView, MarkView) = (null, null, null, null);
                (HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv, MarkSrv) = (null, null, null, null, null, null);
                (DepthView, DepthReadView, Width, Height) = (null, null, 0, 0);
            }
        }

        private Targets Using = new();

        /// <summary>From here on draws into, picks from and outputs this picture.</summary>
        public void Use( Targets to ) {
            if( to == Using ) return;
            var from = Using;
            (from.Hdr, from.Behind, from.Color, from.Depth, from.Over, from.Mark) = (HdrTexture, BehindTexture, ColorTexture, DepthTexture, OverTexture, MarkTexture);
            (from.HdrView, from.ColorView, from.OverView, from.MarkView) = (HdrView, ColorView, OverView, MarkView);
            (from.HdrSrv, from.BehindSrv, from.ColorSrv, from.DepthSrv, from.OverSrv, from.MarkSrv) = (HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv, MarkSrv);
            (from.DepthView, from.DepthReadView, from.Width, from.Height) = (DepthView, DepthReadView, Width, Height);

            (HdrTexture, BehindTexture, ColorTexture, DepthTexture, OverTexture, MarkTexture) = (to.Hdr, to.Behind, to.Color, to.Depth, to.Over, to.Mark);
            (HdrView, ColorView, OverView, MarkView) = (to.HdrView, to.ColorView, to.OverView, to.MarkView);
            (HdrSrv, BehindSrv, ColorSrv, DepthSrv, OverSrv, MarkSrv) = (to.HdrSrv, to.BehindSrv, to.ColorSrv, to.DepthSrv, to.OverSrv, to.MarkSrv);
            (DepthView, DepthReadView, Width, Height) = (to.DepthView, to.DepthReadView, to.Width, to.Height);
            Using = to;
        }

        /// <summary>Gives back the memory of a picture that is no longer shown. The one in use stays.</summary>
        public void Free( Targets targets ) {
            if( targets != Using ) targets.Dispose();
        }
    }
}
