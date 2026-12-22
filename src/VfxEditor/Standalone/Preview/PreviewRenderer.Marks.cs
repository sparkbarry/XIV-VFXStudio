using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using NMatrix = System.Numerics.Matrix4x4;
using NVector2 = System.Numerics.Vector2;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Marks where a material, or a row of its colour table, is on the models: those places get an outline and a little blue, the
    /// rest of the models goes darker. Also says which material and texture coordinates are at a place in the picture.
    /// </summary>
    public sealed partial class PreviewRenderer {
        // Drawn over the finished picture: first how much of what is marked is at each pixel (red) and whether a model is there at
        // all (green), then what that does to the picture.
        private const string MarkShader = @"
cbuffer C : register(b0) { row_major float4x4 ViewProj; float4 Flags; }; // x: 0 not marked, 1 all of it, 2 as the amounts say; y: least opacity (0: solid); z: the part's number
Texture2D Base : register(t1); Texture2D<float> Amount : register(t2); SamplerState Wrap : register(s0);
struct PSIn { float4 pos : SV_POSITION; float shade : COLOR0; float3 place : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD2; };
void Holes(float2 uv) { if (Flags.y > 0) clip(Base.Sample(Wrap, uv).a - Flags.y); }
float4 Mark(PSIn i) : SV_TARGET { Holes(i.uv); return float4(Flags.x < 0.5 ? 0 : Flags.x < 1.5 ? 1 : Amount.Sample(Wrap, i.uv), 1, 0, 1); }
float4 Where(PSIn i) : SV_TARGET { Holes(i.uv); return float4(i.uv, Flags.z, 1); }
Texture2D Marks : register(t0);
float4 Show(float4 pos : SV_POSITION) : SV_TARGET {
    int3 at = int3(pos.xy, 0);
    float2 here = Marks.Load(at).rg;
    float least = here.r, most = here.r;
    static const int2 Around[12] = { int2(2,0), int2(-2,0), int2(0,2), int2(0,-2), int2(1,1), int2(1,-1), int2(-1,1), int2(-1,-1), int2(1,0), int2(-1,0), int2(0,1), int2(0,-1) };
    for (int k = 0; k < 12; k++) { float r = Marks.Load(at + int3(Around[k], 0)).r; least = min(least, r); most = max(most, r); }
    float4 c = float4(0, 0, 0, 0.5 * here.g * (1 - here.r));                // the rest: darker
    float tint = 0.2 * here.r;
    c = c * (1 - tint) + float4(0.25, 0.6, 1, 1) * tint;                    // what is marked: a little blue
    float edge = smoothstep(0.3, 0.7, most - least);                        // an outline where it ends, none where rows blend slowly
    return c * (1 - edge) + float4(0.3, 0.75, 1, 1) * edge;
}";

        /// <summary>What is marked on the models; null for nothing. Never set where pictures are made for keeping.</summary>
        public MaterialMark Marked;

        private List<(CharacterModel Model, NMatrix[] Bones, NMatrix World)> Placed = [];
        private NMatrix PlacedView;
        private PixelShader MarkPs, WherePs, ShowPs;
        private Texture2D MarkTexture;
        private RenderTargetView MarkView;
        private ShaderResourceView MarkSrv;
        private readonly Dictionary<(RowMap Map, int Row), (Texture2D Texture, ShaderResourceView View)> RowAmounts = [];

        private void ReadyMarks() {
            if( MarkPs != null ) return;
            PixelShader Made( string entry ) { using var code = ShaderBytecode.Compile( MarkShader, entry, "ps_5_0" ); return new PixelShader( Device, code ); }
            (MarkPs, WherePs, ShowPs) = (Made( "Mark" ), Made( "Where" ), Made( "Show" ));
        }

        private ShaderResourceView AmountSrv( RowMap map, int row ) {
            if( RowAmounts.TryGetValue( (map, row), out var known ) ) return known.View;
            if( RowAmounts.Count >= 40 ) ForgetAmounts();
            var (width, height, amounts) = map.Amounts( row );
            var texture = new Texture2D( Device, new Texture2DDescription {
                Width = width, Height = height, MipLevels = 0, ArraySize = 1, Format = Format.R8_UNorm, SampleDescription = new SampleDescription( 1, 0 ),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            } );
            Ctx.UpdateSubresource( amounts, texture, 0, width );
            var view = new ShaderResourceView( Device, texture );
            Ctx.GenerateMips( view );
            RowAmounts[(map, row)] = (texture, view);
            return view;
        }

        private void ForgetAmounts() {
            foreach( var (texture, view) in RowAmounts.Values ) { view.Dispose(); texture.Dispose(); }
            RowAmounts.Clear();
        }

        /// <summary>Draws every model again, as it was placed last, by a shader that gives something other than its colours.</summary>
        private void DrawPlaced( PixelShader shader, Func<int, int, System.Numerics.Vector4> flags ) {
            Ctx.InputAssembler.InputLayout = CharacterLayout;
            Ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            Ctx.VertexShader.Set( CharacterVs );
            Ctx.VertexShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.VertexShader.SetConstantBuffer( 1, LightBuffer );
            Ctx.PixelShader.Set( shader );
            Ctx.PixelShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.PixelShader.SetSampler( 0, Samplers[0] );
            Ctx.OutputMerger.SetBlendState( Opaque );
            Ctx.Rasterizer.State = Raster;
            for( var m = 0; m < Placed.Count; m++ ) {
                var (model, bones, world) = Placed[m];
                var buffer = MeshBuffer( model );
                UploadBones( bones );
                Ctx.InputAssembler.SetVertexBuffers( 0, new VertexBufferBinding( buffer, Utilities.SizeOf<SkinVertex>(), 0 ) );
                Ctx.VertexShader.SetShaderResource( 0, BoneView );
                var constants = new Constants { ViewProjection = world * PlacedView };
                var parts = model.Parts.Count > 0 ? model.Parts : [(0, model.Triangles.Count, null, null)];
                for( var p = 0; p < parts.Count; p++ ) {
                    var (start, count, texture, _) = parts[p];
                    var paint = PartPaint.Read( texture );
                    if( paint.Kind is "none" or "shade" ) continue; // nothing of its own to see
                    var holes = paint.Kind is "cut" or "hair" ? 0.5f : paint.Kind is "veil" or "tattoo" ? 0.1f : 0;
                    var picture = holes > 0 ? TextureSrv( paint.Of ) : null;
                    constants.Flags = flags( m, p ) with { Y = picture == null ? 0 : holes };
                    Ctx.UpdateSubresource( ref constants, ConstantBuffer );
                    Ctx.PixelShader.SetShaderResource( 1, picture );
                    Ctx.Draw( count, start );
                }
            }
            Ctx.PixelShader.SetShaderResource( 1, null );
        }

        /// <summary>Puts the marks on the finished picture.</summary>
        private void DrawMarks() {
            if( Marked is not { Materials.Count: > 0 } mark || Placed.Count == 0 ) return;
            ReadyMarks();
            if( MarkTexture == null || MarkTexture.Description.Width != Width || MarkTexture.Description.Height != Height ) {
                MarkSrv?.Dispose(); MarkView?.Dispose(); MarkTexture?.Dispose();
                MarkTexture = new Texture2D( Device, ColorTexture.Description );
                MarkView = new RenderTargetView( Device, MarkTexture );
                MarkSrv = new ShaderResourceView( Device, MarkTexture );
            }
            var amounts = mark.Map != null && mark.Row >= 0 ? AmountSrv( mark.Map, mark.Row ) : null;
            Ctx.OutputMerger.SetRenderTargets( DepthReadView, MarkView );
            Ctx.ClearRenderTargetView( MarkView, new SharpDX.Mathematics.Interop.RawColor4( 0, 0, 0, 0 ) );
            Ctx.OutputMerger.SetDepthStencilState( DepthRead );
            Ctx.PixelShader.SetShaderResource( 2, amounts );
            DrawPlaced( MarkPs, ( m, p ) => {
                var material = p < Placed[m].Model.Parts.Count ? Placed[m].Model.Parts[p].Material : null;
                return new( material == null || !mark.Materials.Contains( material, StringComparer.OrdinalIgnoreCase ) ? 0 : amounts == null ? 1 : 2, 0, 0, 0 );
            } );
            Ctx.PixelShader.SetShaderResource( 2, null );

            Ctx.OutputMerger.SetRenderTargets( ColorView );
            Ctx.OutputMerger.SetBlendState( Premultiplied );
            Ctx.InputAssembler.InputLayout = null;
            Ctx.VertexShader.Set( ResolveVs );
            Ctx.PixelShader.Set( ShowPs );
            Ctx.PixelShader.SetShaderResource( 0, MarkSrv );
            Ctx.Draw( 3, 0 );
            Ctx.PixelShader.SetShaderResource( 0, null );
            Ctx.OutputMerger.SetRenderTargets( ( RenderTargetView )null );
        }

        /// <summary>The model and material seen at a place in the picture (0..1 across and down) and the texture coordinates there; null when no model is.</summary>
        public (CharacterModel Model, string Material, NVector2 Uv)? MaterialAt( NVector2 place ) {
            if( Placed.Count == 0 || Width == 0 || place.X is < 0 or >= 1 || place.Y is < 0 or >= 1 ) return null;
            ReadyMarks();
            // One pixel, with the picture moved so that the place falls on it
            var one = new Texture2DDescription { Width = 1, Height = 1, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription( 1, 0 ), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget };
            using var target = new Texture2D( Device, one );
            using var view = new RenderTargetView( Device, target );
            using var depth = new Texture2D( Device, one with { Format = Format.D24_UNorm_S8_UInt, BindFlags = BindFlags.DepthStencil } );
            using var depthView = new DepthStencilView( Device, depth );
            using var read = new Texture2D( Device, one with { Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CpuAccessFlags = CpuAccessFlags.Read } );
            Ctx.OutputMerger.SetRenderTargets( depthView, view );
            Ctx.ClearRenderTargetView( view, new SharpDX.Mathematics.Interop.RawColor4( 0, 0, 0, 0 ) );
            Ctx.ClearDepthStencilView( depthView, DepthStencilClearFlags.Depth, 1, 0 );
            Ctx.OutputMerger.SetDepthStencilState( DepthReadWrite );
            Ctx.Rasterizer.SetViewport( -( int )( place.X * Width ), -( int )( place.Y * Height ), Width, Height );
            var numbered = new List<(int Model, int Part)>();
            DrawPlaced( WherePs, ( m, p ) => { numbered.Add( (m, p) ); return new( 0, 0, numbered.Count, 0 ); } );
            Ctx.OutputMerger.SetRenderTargets( ( RenderTargetView )null );
            Ctx.CopyResource( target, read );
            var box = Ctx.MapSubresource( read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None );
            var seen = Utilities.Read<System.Numerics.Vector4>( box.DataPointer );
            Ctx.UnmapSubresource( read, 0 );
            var number = ( int )MathF.Round( seen.Z ) - 1;
            if( number < 0 || number >= numbered.Count ) return null;
            var (model, part) = (Placed[numbered[number].Model].Model, numbered[number].Part);
            return (model, part < model.Parts.Count ? model.Parts[part].Material : null, new( seen.X, seen.Y ));
        }

        private void DisposeMarks() {
            ForgetAmounts();
            MarkPs?.Dispose(); WherePs?.Dispose(); ShowPs?.Dispose();
            MarkSrv?.Dispose(); MarkView?.Dispose(); MarkTexture?.Dispose();
        }
    }
}
