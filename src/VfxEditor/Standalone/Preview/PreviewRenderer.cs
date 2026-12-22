using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using VfxEditor.Formats.TextureFormat.Textures;
using static VfxEditor.AvfxFormat.Enums;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;
using NVector2 = System.Numerics.Vector2;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;
using NMatrix = System.Numerics.Matrix4x4;

namespace VfxEditor.Standalone.Preview {
    /// <summary>Orbit camera, Y up, right-handed (System.Numerics conventions).</summary>
    public sealed partial class OrbitCamera {
        // Default: side view framing both the caster (origin) and the target (6 m ahead).
        public NVector3 Target = new( 0, 1, 2.5f );
        public float Yaw = 1.1f;
        public float Pitch = 0.3f;
        public float Distance = 10f;
        /// <summary>Which way is up in the view: rolled over only by a camera animation.</summary>
        public NVector3 Up = NVector3.UnitY;
        /// <summary>Counts the times the view was turned, moved or sent somewhere by hand: a camera animation lets go then.</summary>
        public int ByHand { get; private set; }

        /// <summary>Looks as a camera animation does at a moment. The turn, tilt and distance stay true, so the view carries on from there by hand.</summary>
        public void Show( CameraTrack.Shot shot ) {
            Moving = null;
            Distance = MathF.Max( 0.05f, MathF.Abs( shot.Distance ) );
            Target = shot.Eye + shot.Forward * Distance;
            Pitch = MathF.Asin( Math.Clamp( -shot.Forward.Y, -1f, 1f ) );
            Yaw = MathF.Atan2( -shot.Forward.X, -shot.Forward.Z );
            Up = shot.Up;
            Fov = shot.Fov * MathF.PI / 180;
            (Orthographic, FlatByView) = (shot.Flat, false);
        }

        private void TakenOver() {
            ByHand++;
            Up = NVector3.UnitY;
            Pitch = Math.Clamp( Pitch, -1.5f, 1.5f ); // straight up or down, there is no way round
        }

        public void Reset() {
            TakenOver();
            Target = new( 0, 1, 2.5f );
            Yaw = 1.1f;
            Pitch = 0.3f;
            Distance = 10f;
        }
        public float Fov = MathF.PI / 4;

        public NVector3 Eye => Target + new NVector3( MathF.Cos( Pitch ) * MathF.Sin( Yaw ), MathF.Sin( Pitch ), MathF.Cos( Pitch ) * MathF.Cos( Yaw ) ) * Distance;
        public NMatrix View => NMatrix.CreateLookAt( Eye, Target, Up );
        /// <summary>Flat (orthographic) view, as Blender's numpad 5: sizes do not shrink with distance.</summary>
        public bool Orthographic;
        /// <summary>Set flat by a front / side / top view; turning the view by hand makes it deep again (Blender's auto perspective).</summary>
        public bool FlatByView;

        /// <summary>How tall the flat view is: what the deep one shows at the target.</summary>
        public float FlatHeight => 2 * Distance * MathF.Tan( Fov / 2 );

        public NMatrix Projection( float aspect ) => Orthographic
            ? NMatrix.CreateOrthographic( FlatHeight * aspect, FlatHeight, -500f, 1000f )
            : NMatrix.CreatePerspectiveFieldOfView( Fov, aspect, 0.05f, 1000f );

        /// <summary>How far one pixel of a view <paramref name="pixelsHigh"/> tall reaches, at <paramref name="at"/>.</summary>
        public float PerPixel( NVector3 at, float pixelsHigh ) =>
            ( Orthographic ? FlatHeight : 2 * MathF.Max( 0.05f, NVector3.Distance( Eye, at ) ) * MathF.Tan( Fov / 2 ) ) / pixelsHigh;

        /// <summary>The ray under a point of the view (x, y in -1..1, up positive) for a view-projection.</summary>
        public (NVector3 From, NVector3 Direction) Ray( System.Numerics.Vector2 flat, NMatrix viewProjection ) {
            if( !NMatrix.Invert( viewProjection, out var back ) ) return (Eye, NVector3.Normalize( Target - Eye ));
            NVector3 At( float z ) { var p = System.Numerics.Vector4.Transform( new System.Numerics.Vector4( flat, z, 1 ), back ); return new NVector3( p.X, p.Y, p.Z ) / p.W; }
            if( !Orthographic ) return (Eye, NVector3.Normalize( At( 0.9f ) - Eye ));
            var near = At( 0 );
            return (near, NVector3.Normalize( At( 1 ) - near ));
        }

        /// <summary>A saved view to come back to.</summary>
        public sealed record Bookmark( string Name, NVector3 Target, float Yaw, float Pitch, float Distance, bool Orthographic );

        public Bookmark Mark( string name ) => new( name, Target, Yaw, Pitch, Distance, Orthographic );

        private (Bookmark From, Bookmark To, float Time)? Moving;

        /// <summary>Goes to a saved view, smoothly over a third of a second.</summary>
        public void GoTo( Bookmark to ) {
            TakenOver();
            Moving = (Mark( "" ), to, 0);
            Orthographic = to.Orthographic;
            FlatByView = false;
        }

        /// <summary>Moves on towards the view it is going to.</summary>
        public void Update( float seconds ) {
            if( Moving is not { } move ) return;
            var t = Math.Min( 1, move.Time + seconds / 0.33f );
            var e = t * t * ( 3 - 2 * t );
            var turn = move.To.Yaw - move.From.Yaw;
            turn = MathF.IEEERemainder( turn, MathF.Tau ); // the short way round
            Target = NVector3.Lerp( move.From.Target, move.To.Target, e );
            Yaw = move.From.Yaw + turn * e;
            Pitch = move.From.Pitch + ( move.To.Pitch - move.From.Pitch ) * e;
            Distance = move.From.Distance + ( move.To.Distance - move.From.Distance ) * e;
            Moving = t >= 1 ? null : move with { Time = t };
        }

        /// <summary>Stays where it is when it was on its way to a saved view.</summary>
        public void Stop() => Moving = null;

        public void Orbit( float dx, float dy ) {
            TakenOver();
            Moving = null;
            if( FlatByView ) Orthographic = FlatByView = false;
            Yaw -= dx * 0.008f;
            Pitch = Math.Clamp( Pitch + dy * 0.008f, -1.5f, 1.5f );
        }

        public void Pan( float dx, float dy ) {
            TakenOver();
            var view = View;
            var right = new NVector3( view.M11, view.M21, view.M31 );
            var up = new NVector3( view.M12, view.M22, view.M32 );
            var scale = Distance * 0.0015f;
            Target += ( -right * dx + up * dy ) * scale;
        }

        public void Zoom( float wheel ) {
            TakenOver();
            Distance = Math.Clamp( Distance * MathF.Pow( 0.88f, wheel ), 0.2f, 300f );
        }
    }

    /// <summary>
    /// Offscreen D3D11 renderer for the AVFX preview: ground grid plus camera-facing particle quads, batched by
    /// texture and draw mode. Output is a shader resource view usable as an ImGui texture id.
    /// </summary>
    public sealed partial class PreviewRenderer : IDisposable {
        /// <summary>Texture coordinates for the four layers and the distortion, and how strong that is.</summary>
        [StructLayout( LayoutKind.Sequential )]
        private struct Uvs {
            public NVector2 A, B, C, D, Distortion;
            public float Power;
            public NVector2 this[int i] { set { if( i == 0 ) A = value; else if( i == 1 ) B = value; else if( i == 2 ) C = value; else if( i == 3 ) D = value; else Distortion = value; } }
        }

        [StructLayout( LayoutKind.Sequential )]
        private struct Vertex {
            public NVector3 Position;
            public Uvs Uv;
            public NVector4 Color;
            public NVector3 Normal, Tangent; // world space, for particles with normal or reflection textures
            public NVector2 NormalUv;
            public float Lift; // metres nearer to the camera it counts as, for what hides it
            public Vertex( NVector3 p, Uvs uv, NVector4 c ) { Position = p; Uv = uv; Color = c; }
        }

        [StructLayout( LayoutKind.Sequential )]
        private struct Constants {
            public NMatrix ViewProjection;
            public NVector4 Flags; // x: soft round sprite, y: premultiply alpha (screen), z: fade to white by alpha (multiply)
            public NVector4 Layer1, Layer2, Layer3, Layer4; // x: on, y: colour mode, z: alpha mode, w: colour to alpha
            public NVector4 Distorted; // which layers the distortion texture bends
            public NVector4 Soft;      // x: fade range in metres, yz: viewport size
            public NMatrix Unproject;
            // One particle's own (Special)
            public NVector4 Pixel1, Pixel2; // which of the layers, the distortion and the normal map take their coordinates from the screen
            public NVector4 Move1, Move2, Move3, Move4, Move5, Move6; // their scale and scroll
            public NVector4 Turn1, Turn2, Turn3, Turn4, Turn5, Turn6; // cosine, sine
            public NVector4 Surface;        // normal power (0 = none), reflection rate, reflection mode (-1 = none), palette offset
            public NVector4 Eye;            // w: 1 = look up the palette
            public NVector4 Fresnel;        // axis, w: power
            public NVector4 FresnelBegin, FresnelEnd;
            public NVector4 FresnelOn;      // x: 1 by the view direction, 2 by the axis; y: in the light, 1 Lambert, 2 softer
            public NVector4 Bias;           // x: how much depth changes by the metre
        }

        // Layer arithmetic as in the game's apricot pixel shaders. The first layer only has switches: colour / alpha mode 0
        // leaves that part of the texture out, anything else multiplies it in. The others combine with the layers before.
        // "Colour to alpha" turns the texture's brightness into alpha and drops its colour. Colours may exceed 1.
        private const string Shader = @"
cbuffer C : register(b0) { row_major float4x4 ViewProj; float4 Flags; float4 L[4]; float4 Distorted; float4 Soft; row_major float4x4 Unproject;
    float4 Pixel[2]; float4 Move[6]; float4 Turn[6]; float4 Surface; float4 Eye; float4 Fresnel; float4 FresnelBegin; float4 FresnelEnd; float4 FresnelOn; float4 Bias; };
cbuffer Lights : register(b1) { row_major float4x4 Around_; float4 At[8]; float4 Glow[8]; int Count; };
struct VSIn { float3 pos : POSITION; float4 uv : TEXCOORD0; float4 uv2 : TEXCOORD1; float3 bend : TEXCOORD2; float4 col : COLOR0; float3 normal : NORMAL; float3 tangent : TANGENT; float2 nuv : TEXCOORD3; float lift : TEXCOORD4; };
struct PSIn { float4 pos : SV_POSITION; float4 uv : TEXCOORD0; float4 uv2 : TEXCOORD1; float3 bend : TEXCOORD2; float4 col : COLOR0; float3 normal : NORMAL; float3 tangent : TANGENT; float2 nuv : TEXCOORD3; };
Texture2D Bend : register(t4); SamplerState BendS : register(s4); Texture2D<float> Depth : register(t5);
Texture2D Bumps : register(t6); SamplerState BumpsS : register(s6); TextureCube Around : register(t7); SamplerState AroundS : register(s7);
Texture2D Palette : register(t8); SamplerState PaletteS : register(s8); Texture2D Behind : register(t9); SamplerState BehindS : register(s9);
float2 OnScreen(float2 pixel, int k) {
    float2 p = pixel / Soft.yz - 0.5;
    return Move[k].xy * float2(Turn[k].x * p.x - Turn[k].y * p.y, Turn[k].y * p.x + Turn[k].x * p.y) + Move[k].zw + 0.5;
}
float3 World(float2 pixel, float z) { float2 c = pixel / Soft.yz * float2(2, -2) + float2(-1, 1); float4 p = mul(float4(c, z, 1), Unproject); return p.xyz / p.w; }
Texture2D T0 : register(t0); Texture2D T1 : register(t1); Texture2D T2 : register(t2); Texture2D T3 : register(t3);
SamplerState S0 : register(s0); SamplerState S1 : register(s1); SamplerState S2 : register(s2); SamplerState S3 : register(s3);
// The depth offset moves only the depth, by offset / w, and never past the near plane: as the game's vertex shaders do.
PSIn VS(VSIn i) { PSIn o; o.pos = mul(float4(i.pos, 1), ViewProj); if (i.lift != 0 && o.pos.w > 0) o.pos.z = max(o.pos.z + Bias.x * i.lift / o.pos.w, min(o.pos.z, 0)); o.uv = i.uv; o.uv2 = i.uv2; o.bend = i.bend; o.col = i.col; o.normal = i.normal; o.tangent = i.tangent; o.nuv = i.nuv; return o; }
float4 Layer(Texture2D t, SamplerState s, float2 uv, float4 l) { return l.x > 1.5 ? float4(Behind.Sample(BehindS, uv).rgb, 1) : t.Sample(s, uv); }
float Lum(float3 c) { return dot(c, float3(0.298912, 0.586611, 0.114478)); }
float4 Combine(float4 a, float4 t, float4 l) {
    int cc = (int)l.y; int ac = (int)l.z;
    if (l.w > 0.5) { t.a = Lum(t.rgb); cc = 5; }
    float3 rgb = cc == 0 ? a.rgb * t.rgb : cc == 1 ? a.rgb + t.rgb : cc == 2 ? a.rgb - t.rgb : cc == 3 ? max(a.rgb, t.rgb) : cc == 4 ? min(a.rgb, t.rgb) : a.rgb;
    float alpha = ac == 0 ? a.a * t.a : ac == 1 ? max(a.a, t.a) : ac == 2 ? min(a.a, t.a) : a.a;
    return float4(rgb, alpha);
}
float4 PS(PSIn i) : SV_TARGET {
    float4 a = 1;
    if (Pixel[0].x > 0.5) i.uv.xy = OnScreen(i.pos.xy, 0);
    if (Pixel[0].y > 0.5) i.uv.zw = OnScreen(i.pos.xy, 1);
    if (Pixel[0].z > 0.5) i.uv2.xy = OnScreen(i.pos.xy, 2);
    if (Pixel[0].w > 0.5) i.uv2.zw = OnScreen(i.pos.xy, 3);
    if (Pixel[1].x > 0.5) i.bend.xy = OnScreen(i.pos.xy, 4);
    if (Pixel[1].y > 0.5) i.nuv = OnScreen(i.pos.xy, 5);
    // The screen copy is read where the pixel is on the screen, as the game does, moved by the UV set's scroll (and below by
    // the distortion): strips of a model each showing what is behind them, shifted, make the glitch and heat haze effects.
    float2 screen = i.pos.xy / Soft.yz;
    if (L[0].x > 1.5 && Pixel[0].x < 0.5) i.uv.xy = screen + Move[0].zw;
    if (L[1].x > 1.5 && Pixel[0].y < 0.5) i.uv.zw = screen + Move[1].zw;
    if (L[2].x > 1.5 && Pixel[0].z < 0.5) i.uv2.xy = screen + Move[2].zw;
    if (L[3].x > 1.5 && Pixel[0].w < 0.5) i.uv2.zw = screen + Move[3].zw;
    if (any(Distorted > 0.5)) {
        float2 by = (Bend.Sample(BendS, i.bend.xy).xy - 0.5) * i.bend.z; // as the game's shaders do
        i.uv += by.xyxy * Distorted.xxyy;
        i.uv2 += by.xyxy * Distorted.zzww;
    }
    if (L[0].x > 0.5) {
        a = Layer(T0, S0, i.uv.xy, L[0]);
        if (L[0].w > 0.5) a = float4(1, 1, 1, Lum(a.rgb));
        if (L[0].y < 0.5) a.rgb = 1;
        if (L[0].z < 0.5) a.a = 1;
    }
    if (Eye.w > 0.5) {
        float4 at = a + Surface.w;
        a = float4(Palette.Sample(PaletteS, at.xx).x, Palette.Sample(PaletteS, at.yy).y, Palette.Sample(PaletteS, at.zz).z, Palette.Sample(PaletteS, at.ww).w);
    }
    if (L[1].x > 0.5) a = Combine(a, Layer(T1, S1, i.uv.zw, L[1]), L[1]);
    if (L[2].x > 0.5) a = Combine(a, Layer(T2, S2, i.uv2.xy, L[2]), L[2]);
    if (L[3].x > 0.5) a = Combine(a, Layer(T3, S3, i.uv2.zw, L[3]), L[3]);
    if (FresnelOn.x > 0 || FresnelOn.y > 0 || Surface.z >= 0 && Surface.y != 0) {
        float3 n = normalize(i.normal + 1e-6), place = World(i.pos.xy, i.pos.z);
        if (Surface.x != 0) {
            float3 b = (Bumps.Sample(BumpsS, i.nuv).xyz - 0.5) * float3(Surface.xx, 1), t = normalize(i.tangent + 1e-6);
            n = normalize(b.x * t + b.y * cross(n, t) + b.z * n + 1e-6);
        }
        if (FresnelOn.y > 0) {
            float d = dot(n, normalize(float3(0.4, 0.8, 0.45)));
            float3 light = 0.4 + 0.6 * (FresnelOn.y > 1.5 ? (d * 0.5 + 0.5) * (d * 0.5 + 0.5) : saturate(d));
            for (int k = 0; k < Count; k++) {
                float3 to = At[k].xyz - (At[k].w > 0 ? place : 0);
                float near = At[k].w > 0 ? saturate(1 - length(to) / At[k].w) : 1;
                light += Glow[k].rgb * pow(near, Glow[k].w) * saturate(dot(n, normalize(to + 1e-5)));
            }
            a.rgb *= light;
        }
        if (Surface.z >= 0) {
            float3 r = Around.Sample(AroundS, reflect(normalize(place - Eye.xyz), n)).rgb;
            if (Surface.z < 0.5) a.rgb *= lerp(1, r, Surface.y);
            else a.rgb = Combine(a, float4(r * Surface.y, 1), float4(1, Surface.z, 3, 0)).rgb;
        }
        if (FresnelOn.x > 0) {
            float facing = abs(dot(normalize(FresnelOn.x < 1.5 ? Eye.xyz - place : Fresnel.xyz), n));
            a *= lerp(FresnelBegin, FresnelEnd, pow(max(facing, 1e-5), Fresnel.w));
        }
    }
    float4 c = max(a * i.col, 0);
    c.a = min(c.a, 1);
    if (Flags.x > 0.5) { float2 d = i.uv.xy * 2 - 1; c.a *= saturate(1 - dot(d, d)); }
    if (Soft.x > 0) {
        float behind = min(distance(World(i.pos.xy, Depth.Load(int3(i.pos.xy, 0))), World(i.pos.xy, i.pos.z)) / Soft.x, 1);
        c.a *= behind * behind;
    }
    if (c.a < 1.0 / 255) discard;
    if (Flags.y > 0.5) c.rgb *= c.a;
    if (Flags.z > 0.5) c.rgb = lerp(float3(1, 1, 1), c.rgb, c.a);
    return c;
}";

        // Characters: the mesh follows its bones on the GPU, lit by a fixed light in actor space.
        private const string CharacterShader = @"
cbuffer C : register(b0) { row_major float4x4 ViewProj; float4 Flags; float4 Second; }; // x: textured
Texture2D Base : register(t1); SamplerState Wrap : register(s0);
struct Bone { row_major float4x4 m; };
StructuredBuffer<Bone> Bones : register(t0);
struct VSIn { float3 pos : POSITION; float3 normal : NORMAL; uint4 b0 : BLENDINDICES0; uint4 b1 : BLENDINDICES1; float4 w0 : BLENDWEIGHT0; float4 w1 : BLENDWEIGHT1; float2 uv : TEXCOORD0; };
cbuffer Lights : register(b1) { row_major float4x4 World; float4 At[8]; float4 Glow[8]; int Count; };
struct PSIn { float4 pos : SV_POSITION; float shade : COLOR0; float3 place : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD2; };
PSIn VS(VSIn i) {
    float4x4 m = 0;
    [unroll] for (int k = 0; k < 4; k++) m += Bones[i.b0[k]].m * i.w0[k] + Bones[i.b1[k]].m * i.w1[k];
    float4 p = mul(float4(i.pos, 1), m);
    float3 n = normalize(mul(i.normal, (float3x3)m) + 1e-6);
    PSIn o;
    o.pos = mul(float4(p.xyz, 1), ViewProj);
    o.shade = 0.35 + 0.65 * max(0, dot(n, normalize(float3(0.4, 0.8, 0.45))));
    o.place = mul(float4(p.xyz, 1), World).xyz;
    o.normal = mul(n, (float3x3)World);
    o.uv = i.uv;
    return o;
}
float4 PS(PSIn i) : SV_TARGET {
    float3 light = i.shade, n = normalize(i.normal);
    for (int k = 0; k < Count; k++) {
        float3 to = At[k].xyz - (At[k].w > 0 ? i.place : 0);
        float near = At[k].w > 0 ? saturate(1 - length(to) / At[k].w) : 1;
        light += Glow[k].rgb * pow(near, Glow[k].w) * saturate(dot(n, normalize(to + 1e-5)));
    }
    float3 albedo = Flags.x > 0 ? Base.Sample(Wrap, i.uv).rgb : Flags.x < 0 ? Flags.yzw : float3(0.74, 0.76, 0.80); // -1: the material's flat colour
    float a = 1;
    if (Flags.x == 2) { // the picture is a shape: its alpha is what is there, its blue where the second colour goes
        float4 s = Base.Sample(Wrap, i.uv);
        albedo = lerp(Flags.yzw, Second.rgb, s.b); a = s.a;
        if (Second.w > 0) { clip(a - 0.5); a = 1; }
    }
    if (Flags.x == 3) { a = Base.Sample(Wrap, i.uv).a * Flags.w; albedo = 0; }
    if (Flags.x == 5) { // cloth with its own opacity
        float4 s = Base.Sample(Wrap, i.uv);
        albedo = s.rgb; a = s.a;
        if (Second.w > 0) { clip(a - 0.5); a = 1; }
    }
    if (Flags.x == 4) { albedo = Base.Sample(Wrap, i.uv).rgb; a = Flags.w; }
    return float4(albedo * light, a);
}";

        private const int MaxLights = 8;

        [StructLayout( LayoutKind.Sequential )]
        private unsafe struct LightConstants {
            public NMatrix World;
            public fixed float At[MaxLights * 4], Glow[MaxLights * 4];
            public int Count, A, B, C;
        }

        [StructLayout( LayoutKind.Sequential )]
        private unsafe struct SkinVertex {
            public NVector3 Position, Normal;
            public fixed ushort Bones[8];
            public fixed byte Weights[8];
            public NVector2 Uv;
        }

        // Final pass. With a game look, effects' colours turn into what the game shows. Without one, colours up to 0.7 stay as
        // they are, brighter ones are compressed towards 1 so overlapping glows keep their hue.
        // Before: what is behind the effects is put into the colours that the final pass turns back, so only effects change.
        private const string ResolveShader = GameLook.Hlsl + @"
Texture2D Scene : register(t0); SamplerState Edge : register(s0);
cbuffer B : register(b0) { float4 Blur; float4 Size; }; // centre in uv, length, strength; inner and outer radius, image size
float3 Compressed(float3 c) { float3 over = max(c - 0.7, 0) / 0.3; return min(c, 0.7) + 0.3 * over / (1 + over); }
float4 VS(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1); }
float4 PS(float4 pos : SV_POSITION) : SV_TARGET {
    float3 c = max(Scene.Load(int3(pos.xy, 0)).rgb, 0);
    if (Blur.w > 0) {
        float2 uv = pos.xy / Size.zw, out_ = uv - Blur.xy;
        float there = smoothstep(Size.x, max(Size.y, Size.x + 0.01), length(out_ * float2(Size.z / Size.w, 1)) * 2);
        float3 sum = 0;
        for (int k = 0; k < 16; k++) sum += max(Scene.SampleLevel(Edge, uv - out_ * Blur.z * there * k / 15.0, 0).rgb, 0);
        c = lerp(c, sum / 16, saturate(Blur.w));
    }
    return float4(Rest.w > 0.5 ? ToGame(c) : Compressed(c), 1);
}
float4 Before(float4 pos : SV_POSITION) : SV_TARGET { return float4(FromGame(Compressed(max(Scene.Load(int3(pos.xy, 0)).rgb, 0))), 1); }";

        // Puts what mods' own shaders drew over the picture. They give light as the game adds it up, before it is made fit for the screen
        private const string OverShader = @"
Texture2D Scene : register(t0); Texture2D Over : register(t1);
float4 PS(float4 pos : SV_POSITION) : SV_TARGET {
    float3 c = max(Scene.Load(int3(pos.xy, 0)).rgb, 0);
    float4 o = Over.Load(int3(pos.xy, 0));
    return float4(sqrt(max(c * c * (1 - saturate(o.a)) + max(o.rgb, 0), 0)), 1);
}";

        public readonly Device Device;
        private readonly DeviceContext Ctx;
        private readonly VertexShader Vs;
        private readonly PixelShader Ps;
        private readonly InputLayout Layout;
        private readonly Buffer ConstantBuffer, LightBuffer, BlurBuffer, LookBuffer;
        private Buffer VertexBuffer;
        private int VertexCapacity;
        private readonly SamplerState[] Samplers = new SamplerState[9]; // by U, V border type: wrap, clamp, mirror
        private readonly VertexShader CharacterVs;
        private readonly PixelShader CharacterPs;
        private readonly InputLayout CharacterLayout;
        private readonly PixelShader OverPs;
        private readonly BlendState Premultiplied;
        private readonly Buffer ShaderCamera, ShaderCommon;
        private Texture2D OverTexture;
        private RenderTargetView OverView;
        private ShaderResourceView OverSrv;
        private readonly Dictionary<string, ModShader> ModShaders = new( StringComparer.OrdinalIgnoreCase );
        private int ModShadersAt;
        /// <summary>The time mods' shaders move by, in seconds; the clock on the wall when not set.</summary>
        public float? Seconds;
        private Buffer BoneBuffer;
        private ShaderResourceView BoneView;
        private readonly VertexShader ResolveVs;
        private readonly PixelShader ResolvePs, BeforePs;
        private readonly RasterizerState Raster, FrontOnly, BackOnly;
        private float DepthPerMetre;
        private readonly DepthStencilState DepthReadWrite, DepthRead, DepthOff;
        private readonly Dictionary<DrawMode, BlendState> Blends = [];
        private readonly BlendState Opaque;

        // Drawn in floating point (glows exceed 1), then resolved into ColorTexture.
        private Texture2D HdrTexture, BehindTexture; // the second: the picture before the effects
        private RenderTargetView HdrView;
        private ShaderResourceView HdrSrv, BehindSrv;
        private readonly CubeTextures Cubes;
        private Texture2D ColorTexture, DepthTexture;
        private RenderTargetView ColorView;
        private ShaderResourceView ColorSrv;
        private DepthStencilView DepthView, DepthReadView;
        private ShaderResourceView DepthSrv;
        public int Width { get; private set; }
        public int Height { get; private set; }
        public nint Output => ColorSrv?.NativePointer ?? 0;
        public Texture2D OutputTexture => ColorTexture;
        public System.Numerics.Vector4 Background = new( 0.11f, 0.115f, 0.13f, 1f );
        /// <summary>Effects in the colours the game shows them in; null: as they are in the file.</summary>
        public GameLook Look = GameLook.Default;
        public bool ShowGrid = true;
        public bool ShowGround = true; // the preview shows its ground from the start
        /// <summary>Models drawn with their materials' colour textures.</summary>
        public bool ShowTextures = true;
        public System.Numerics.Vector4 GroundColor = new( 0.32f, 0.3f, 0.27f, 1f );
        /// <summary>
        /// The ground hides what is under it, as the game's terrain does: effects that test depth vanish below it and
        /// soft ones fade where they meet it. Works with the ground shown or not.
        /// </summary>
        public bool GroundOccludes = true;
        /// <summary>How high the ground is, in metres (the character stands at 0).</summary>
        public float GroundHeight;
        /// <summary>Particles drawn last frame that the ground hides (below it, with depth testing), by node.</summary>
        public readonly Dictionary<VfxEditor.AvfxFormat.AvfxNode, int> BelowGround = new( ReferenceEqualityComparer.Instance );
        public bool ShowCharacters = true;
        /// <summary>The one a skill is aimed at.</summary>
        public bool ShowTarget = true;
        private PreviewScene EmptyScene;
        /// <summary>Lets effects shake the camera and blur the picture.</summary>
        public bool ShowCamera = true;
        public bool ShowBindPoints = false;
        public int DrawnParticles { get; private set; }

        private readonly List<Vertex> Vertices = [];

        // ===== Outlines of what is selected =====

        /// <summary>Particles of these nodes get their outline worked out as they are drawn.</summary>
        public readonly HashSet<VfxEditor.AvfxFormat.AvfxNode> Outline = new( ReferenceEqualityComparer.Instance );
        /// <summary>The outline of each such particle drawn last: its node, and the hull around it on the image (0..1, y down).</summary>
        public readonly List<(VfxEditor.AvfxFormat.AvfxNode Node, NVector2[] Hull)> Outlines = [];

        /// <summary>The first texture's alpha mask, when the particle's look comes from it; null to outline the whole shape.</summary>
        private static byte[] MaskOf( ParticleState p, List<VfxEditor.AvfxFormat.AvfxTexture> textures ) {
            var layer = p.Layers[0];
            if( !layer.On || layer.ScreenCopy || layer.Texture < 0 || layer.Texture >= textures.Count ) return null;
            try { return ( Plugin.TextureManager?.GetTexture( textures[layer.Texture].Path.Value ) as TexturePreview )?.AlphaMask; }
            catch( Exception ) { return null; }
        }

        private void Collect( VfxEditor.AvfxFormat.AvfxNode node, int from, NMatrix viewProj, byte[] mask ) {
            if( Outlines.Count >= 400 ) return;
            var count = Vertices.Count - from;
            if( count < 2 ) return;
            var points = new List<NVector2>();
            bool Add( NVector3 position ) {
                var v = NVector4.Transform( new NVector4( position, 1 ), viewProj );
                if( v.W < 0.05f ) return false; // reaches behind the camera: no outline rather than a wrong one
                points.Add( new( ( v.X / v.W + 1 ) / 2, ( 1 - v.Y / v.W ) / 2 ) );
                return true;
            }
            // Where the picture is seen: points across each triangle whose texture is opaque enough there
            if( mask != null && count % 3 == 0 && count <= 3 * 400 ) {
                const int n = 10;
                var size = TexturePreview.MaskSize;
                for( var t = from; t + 2 < Vertices.Count; t += 3 ) {
                    var (a, b, c) = (Vertices[t], Vertices[t + 1], Vertices[t + 2]);
                    for( var i = 0; i <= n; i++ ) for( var j = 0; i + j <= n; j++ ) {
                        float u = i / ( float )n, w = j / ( float )n, r = 1 - u - w;
                        var uv = a.Uv.A * r + b.Uv.A * u + c.Uv.A * w;
                        var x = ( int )( ( uv.X - MathF.Floor( uv.X ) ) * size ) % size;
                        var y = ( int )( ( uv.Y - MathF.Floor( uv.Y ) ) * size ) % size;
                        if( mask[y * size + x] < 40 ) continue;
                        if( !Add( a.Position * r + b.Position * u + c.Position * w ) ) return;
                    }
                }
                if( points.Count >= 3 ) { Outlines.Add( (node, Hull( points )) ); return; }
                points.Clear(); // nothing seen: the shape after all
            }
            var step = Math.Max( 1, count / 1500 ); // big models: a sample of their vertices is plenty
            for( var i = from; i < Vertices.Count; i += step ) if( !Add( Vertices[i].Position ) ) return;
            Outlines.Add( (node, Hull( points )) );
        }

        /// <summary>The convex hull, by Andrew's monotone chain.</summary>
        private static NVector2[] Hull( List<NVector2> points ) {
            points.Sort( ( a, b ) => a.X != b.X ? a.X.CompareTo( b.X ) : a.Y.CompareTo( b.Y ) );
            if( points.Count < 3 ) return [.. points];
            static float Cross( NVector2 o, NVector2 a, NVector2 b ) => ( a.X - o.X ) * ( b.Y - o.Y ) - ( a.Y - o.Y ) * ( b.X - o.X );
            var hull = new NVector2[points.Count * 2];
            var k = 0;
            foreach( var p in points ) { while( k >= 2 && Cross( hull[k - 2], hull[k - 1], p ) <= 0 ) k--; hull[k++] = p; }
            for( int i = points.Count - 2, lower = k + 1; i >= 0; i-- ) { var p = points[i]; while( k >= lower && Cross( hull[k - 2], hull[k - 1], p ) <= 0 ) k--; hull[k++] = p; }
            return hull[..Math.Max( 1, k - 1 )];
        }

        public PreviewRenderer( Device device ) {
            Device = device;
            Ctx = device.ImmediateContext;

            using var vsCode = ShaderBytecode.Compile( Shader, "VS", "vs_5_0" );
            using var psCode = ShaderBytecode.Compile( Shader, "PS", "ps_5_0" );
            Vs = new VertexShader( device, vsCode );
            Ps = new PixelShader( device, psCode );
            Layout = new InputLayout( device, ShaderSignature.GetInputSignature( vsCode ), [
                new InputElement( "POSITION", 0, Format.R32G32B32_Float, 0, 0 ),
                new InputElement( "TEXCOORD", 0, Format.R32G32B32A32_Float, 12, 0 ),
                new InputElement( "TEXCOORD", 1, Format.R32G32B32A32_Float, 28, 0 ),
                new InputElement( "TEXCOORD", 2, Format.R32G32B32_Float, 44, 0 ),
                new InputElement( "COLOR", 0, Format.R32G32B32A32_Float, 56, 0 ),
                new InputElement( "NORMAL", 0, Format.R32G32B32_Float, 72, 0 ),
                new InputElement( "TANGENT", 0, Format.R32G32B32_Float, 84, 0 ),
                new InputElement( "TEXCOORD", 3, Format.R32G32_Float, 96, 0 ),
                new InputElement( "TEXCOORD", 4, Format.R32_Float, 104, 0 ),
            ] );
            Cubes = new( device );
            LightBuffer = new Buffer( device, Utilities.SizeOf<LightConstants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0 );
            BlurBuffer = new Buffer( device, 32, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0 );
            LookBuffer = new Buffer( device, Utilities.SizeOf<GameLook.Constants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0 );
            ConstantBuffer = new Buffer( device, Utilities.SizeOf<Constants>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0 );
            var borders = new[] { TextureAddressMode.Wrap, TextureAddressMode.Clamp, TextureAddressMode.Mirror };
            for( var i = 0; i < Samplers.Length; i++ ) Samplers[i] = new SamplerState( device, new SamplerStateDescription {
                Filter = Filter.MinMagMipLinear,
                AddressU = borders[i / 3],
                AddressV = borders[i % 3],
                AddressW = TextureAddressMode.Wrap,
                MaximumLod = float.MaxValue,
            } );
            using var characterVs = ShaderBytecode.Compile( CharacterShader, "VS", "vs_5_0" );
            using var characterPs = ShaderBytecode.Compile( CharacterShader, "PS", "ps_5_0" );
            CharacterVs = new VertexShader( device, characterVs );
            CharacterPs = new PixelShader( device, characterPs );
            CharacterLayout = new InputLayout( device, ShaderSignature.GetInputSignature( characterVs ), [
                new InputElement( "POSITION", 0, Format.R32G32B32_Float, 0, 0 ),
                new InputElement( "NORMAL", 0, Format.R32G32B32_Float, 12, 0 ),
                new InputElement( "BLENDINDICES", 0, Format.R16G16B16A16_UInt, 24, 0 ),
                new InputElement( "BLENDINDICES", 1, Format.R16G16B16A16_UInt, 32, 0 ),
                new InputElement( "BLENDWEIGHT", 0, Format.R8G8B8A8_UNorm, 40, 0 ),
                new InputElement( "BLENDWEIGHT", 1, Format.R8G8B8A8_UNorm, 44, 0 ),
                new InputElement( "TEXCOORD", 0, Format.R32G32_Float, 48, 0 ),
            ] );
            using var overPs = ShaderBytecode.Compile( OverShader, "PS", "ps_5_0" );
            OverPs = new PixelShader( device, overPs );
            Premultiplied = MakeBlend( BlendOption.One, BlendOption.InverseSourceAlpha, BlendOperation.Add );
            ShaderCamera = new Buffer( device, 59 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0 );
            ShaderCommon = new Buffer( device, 5 * 16, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0 );
            using var resolveVs = ShaderBytecode.Compile( ResolveShader, "VS", "vs_5_0" );
            using var resolvePs = ShaderBytecode.Compile( ResolveShader, "PS", "ps_5_0" );
            ResolveVs = new VertexShader( device, resolveVs );
            ResolvePs = new PixelShader( device, resolvePs );
            using var beforePs = ShaderBytecode.Compile( ResolveShader, "Before", "ps_5_0" );
            BeforePs = new PixelShader( device, beforePs );
            Raster = new RasterizerState( device, new RasterizerStateDescription { CullMode = CullMode.None, FillMode = FillMode.Solid, IsDepthClipEnabled = true } );
            RasterizerState Side( CullMode hidden ) => new( device, new RasterizerStateDescription { CullMode = hidden, IsFrontCounterClockwise = true, FillMode = FillMode.Solid, IsDepthClipEnabled = true } );
            (FrontOnly, BackOnly) = (Side( CullMode.Back ), Side( CullMode.Front ));
            DepthReadWrite = new DepthStencilState( device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.LessEqual } );
            DepthRead = new DepthStencilState( device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.Zero, DepthComparison = Comparison.LessEqual } );
            DepthOff = new DepthStencilState( device, new DepthStencilStateDescription { IsDepthEnabled = false, DepthWriteMask = DepthWriteMask.Zero } );

            Opaque = MakeBlend( BlendOption.One, BlendOption.Zero, BlendOperation.Add );
            var alpha = MakeBlend( BlendOption.SourceAlpha, BlendOption.InverseSourceAlpha, BlendOperation.Add );
            var add = MakeBlend( BlendOption.SourceAlpha, BlendOption.One, BlendOperation.Add );
            var sub = MakeBlend( BlendOption.SourceAlpha, BlendOption.One, BlendOperation.ReverseSubtract );
            var mul = MakeBlend( BlendOption.Zero, BlendOption.SourceColor, BlendOperation.Add );
            Blends[DrawMode.Blend] = alpha;
            Blends[DrawMode.Opacity] = Opaque;
            Blends[DrawMode.Add] = add;
            Blends[DrawMode.Unknown_Add_10] = add;
            Blends[DrawMode.Subtract] = sub;
            Blends[DrawMode.Unknown_Subtract_11] = sub;
            Blends[DrawMode.Multiply] = mul;
            Blends[DrawMode.Unknown_Multiply_9] = mul;
            Blends[DrawMode.Screen] = MakeBlend( BlendOption.One, BlendOption.InverseSourceColor, BlendOperation.Add );
            Blends[DrawMode.Unknown_Screen_12] = Blends[DrawMode.Screen];
            Blends[DrawMode.Reverse] = MakeBlend( BlendOption.InverseDestinationColor, BlendOption.Zero, BlendOperation.Add );
            Blends[DrawMode.Min] = MakeBlend( BlendOption.One, BlendOption.One, BlendOperation.Minimum );
            Blends[DrawMode.Max] = MakeBlend( BlendOption.One, BlendOption.One, BlendOperation.Maximum );
        }

        private BlendState MakeBlend( BlendOption src, BlendOption dst, BlendOperation op ) {
            var desc = new BlendStateDescription();
            desc.RenderTarget[0] = new RenderTargetBlendDescription {
                IsBlendEnabled = true,
                SourceBlend = src,
                DestinationBlend = dst,
                BlendOperation = op,
                SourceAlphaBlend = BlendOption.One,
                DestinationAlphaBlend = BlendOption.InverseSourceAlpha,
                AlphaBlendOperation = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteMaskFlags.All,
            };
            return new BlendState( Device, desc );
        }

        public void Resize( int width, int height ) {
            width = Math.Max( 16, width );
            height = Math.Max( 16, height );
            if( width == Width && height == Height && ColorTexture != null ) return;
            Width = width;
            Height = height;
            BehindSrv?.Dispose(); BehindTexture?.Dispose();
            HdrSrv?.Dispose(); HdrView?.Dispose(); HdrTexture?.Dispose(); ColorSrv?.Dispose(); ColorView?.Dispose(); ColorTexture?.Dispose(); DepthSrv?.Dispose(); DepthReadView?.Dispose(); DepthView?.Dispose(); DepthTexture?.Dispose();
            ColorTexture = new Texture2D( Device, new Texture2DDescription {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm,
                SampleDescription = new SampleDescription( 1, 0 ), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            } );
            HdrTexture = new Texture2D( Device, ColorTexture.Description with { Format = Format.R16G16B16A16_Float } );
            HdrView = new RenderTargetView( Device, HdrTexture );
            HdrSrv = new ShaderResourceView( Device, HdrTexture );
            BehindTexture = new Texture2D( Device, HdrTexture.Description );
            BehindSrv = new ShaderResourceView( Device, BehindTexture );
            ColorView = new RenderTargetView( Device, ColorTexture );
            ColorSrv = new ShaderResourceView( Device, ColorTexture );
            DepthTexture = new Texture2D( Device, new Texture2DDescription {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = Format.R24G8_Typeless,
                SampleDescription = new SampleDescription( 1, 0 ), Usage = ResourceUsage.Default, BindFlags = BindFlags.DepthStencil | BindFlags.ShaderResource,
            } );
            var depth = new DepthStencilViewDescription { Format = Format.D24_UNorm_S8_UInt, Dimension = DepthStencilViewDimension.Texture2D };
            DepthView = new DepthStencilView( Device, DepthTexture, depth );
            // Particles test against depth and read it at once, which is allowed as long as they cannot write it.
            DepthReadView = new DepthStencilView( Device, DepthTexture, depth with { Flags = DepthStencilViewFlags.ReadOnlyDepth | DepthStencilViewFlags.ReadOnlyStencil } );
            DepthSrv = new ShaderResourceView( Device, DepthTexture, new ShaderResourceViewDescription { Format = Format.R24_UNorm_X8_Typeless, Dimension = SharpDX.Direct3D.ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } } );
        }

        public void Render( AvfxRuntime runtime, OrbitCamera camera ) => Render( runtime == null ? [] : [runtime], runtime?.Scene, camera );

        /// <summary>Renders several effects (a whole skill) in one scene.</summary>
        public void Render( IReadOnlyList<AvfxRuntime> runtimes, PreviewScene scene, OrbitCamera camera ) {
            Outlines.Clear();
            if( ColorTexture == null ) Resize( 640, 480 );
            var view = camera.View;
            if( ShowCamera ) foreach( var runtime in runtimes ) view *= runtime.Shake( camera.Eye );
            var viewProj = view * camera.Projection( Width / ( float )Height );

            Ctx.OutputMerger.SetRenderTargets( DepthView, HdrView );
            Ctx.Rasterizer.SetViewport( 0, 0, Width, Height );
            Ctx.ClearRenderTargetView( HdrView, new SharpDX.Mathematics.Interop.RawColor4( Background.X, Background.Y, Background.Z, Background.W ) );
            Ctx.ClearDepthStencilView( DepthView, DepthStencilClearFlags.Depth, 1, 0 );
            Ctx.InputAssembler.InputLayout = Layout;
            Ctx.VertexShader.Set( Vs );
            Ctx.VertexShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.PixelShader.Set( Ps );
            Ctx.PixelShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.Rasterizer.State = Raster;

            scene?.Refresh();
            if( ShowGround || GroundOccludes ) DrawGround( viewProj );
            if( ShowGrid ) DrawGrid( viewProj );
            BelowGround.Clear();
            var lights = runtimes.SelectMany( r => r.Lights() ).OrderByDescending( l => l.Color.Length() ).Take( MaxLights ).ToList();
            var characters = FrameProfile.Now;
            // Models put in the scene (a model file being looked at) show even with no effect open
            var drawn = scene ?? ( SceneProps.All.Count > 0 ? ( EmptyScene ??= new PreviewScene() ) : null );
            Placed = [];
            if( ShowCharacters && drawn != null ) DrawCharacters( viewProj, drawn, lights );
            FrameProfile.Add( "      characters", characters );
            var around = Pack( lights );
            Ctx.UpdateSubresource( ref around, LightBuffer );
            Ctx.PixelShader.SetConstantBuffer( 1, LightBuffer );
            var look = runtimes.Count > 0 ? Look : null;
            BeginLook( look );
            Skipped.Clear();
            Missing.Clear();
            DrawnParticles = 0;
            Ctx.OutputMerger.SetRenderTargets( DepthReadView, HdrView );
            Ctx.PixelShader.SetShaderResource( 5, DepthSrv );
            var needBehind = false;
            for( var r = 0; r < runtimes.Count && !needBehind; r++ ) {
                var list = runtimes[r].Particles;
                for( var i = 0; i < list.Count; i++ ) if( list[i].HasScreenCopy ) { needBehind = true; break; }
            }
            if( needBehind ) Ctx.CopyResource( HdrTexture, BehindTexture );
            Ctx.PixelShader.SetShaderResource( 9, BehindSrv );
            Ctx.PixelShader.SetSampler( 9, Samplers[4] );
            Ctx.PixelShader.SetSampler( 7, Samplers[4] );
            var particles = FrameProfile.Now;
            foreach( var runtime in runtimes ) DrawnParticles += DrawParticles( runtime, camera, viewProj );
            FrameProfile.Add( "      particles", particles );
            foreach( var slot in new[] { 5, 9 } ) Ctx.PixelShader.SetShaderResource( slot, null );

            Ctx.OutputMerger.SetRenderTargets( ColorView );
            Ctx.OutputMerger.SetBlendState( Opaque );
            Ctx.InputAssembler.InputLayout = null;
            Ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            Ctx.VertexShader.Set( ResolveVs );
            Ctx.PixelShader.Set( ResolvePs );
            Ctx.PixelShader.SetShaderResource( 0, HdrSrv );
            var blur = ShowCamera ? runtimes.SelectMany( r => r.Blurs( camera.Eye ) ).OrderByDescending( b => b.Strength * b.Length ).FirstOrDefault() : default;
            var at = NVector4.Transform( new NVector4( blur.Center, 1 ), viewProj );
            NVector4[] blurred = [at.W > 0 ? new( at.X / at.W / 2 + 0.5f, 0.5f - at.Y / at.W / 2, blur.Length, blur.Strength ) : default, new( blur.Inner, blur.Outer, Width, Height )];
            Ctx.UpdateSubresource( blurred, BlurBuffer );
            Ctx.PixelShader.SetConstantBuffer( 0, BlurBuffer );
            Ctx.PixelShader.SetConstantBuffer( 2, LookBuffer );
            Ctx.PixelShader.SetSampler( 0, Samplers[4] );
            Ctx.Draw( 3, 0 );
            Ctx.PixelShader.SetShaderResource( 0, null );
            Ctx.OutputMerger.SetRenderTargets( ( RenderTargetView )null );
            DrawMarks();
        }

        /// <summary>Readies the picture of the scene for effects to be drawn over it in the colours of their file.</summary>
        private void BeginLook( GameLook look ) {
            var constants = look?.Shader ?? default;
            Ctx.UpdateSubresource( ref constants, LookBuffer );
            if( look == null ) return;
            Ctx.CopyResource( HdrTexture, BehindTexture );
            Ctx.OutputMerger.SetRenderTargets( HdrView );
            Ctx.OutputMerger.SetBlendState( Opaque );
            Ctx.InputAssembler.InputLayout = null;
            Ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            Ctx.VertexShader.Set( ResolveVs );
            Ctx.PixelShader.Set( BeforePs );
            Ctx.PixelShader.SetConstantBuffer( 2, LookBuffer );
            Ctx.PixelShader.SetShaderResource( 0, BehindSrv );
            Ctx.Draw( 3, 0 );
            Ctx.PixelShader.SetShaderResource( 0, null );
            Ctx.InputAssembler.InputLayout = Layout;
            Ctx.VertexShader.Set( Vs );
            Ctx.PixelShader.Set( Ps );
        }

        private AvfxFormat.AvfxNode Only; // draws nothing else

        /// <summary>The particles that can be seen at a place in the picture (0..1 across and down), the one that shows most first.</summary>
        public List<AvfxFormat.AvfxNode> Pick( AvfxRuntime runtime, OrbitCamera camera, NVector2 place ) {
            if( ColorTexture == null || runtime == null ) return [];
            const int size = 5;
            int x = Math.Clamp( ( int )( place.X * Width ) - size / 2, 0, Width - size ), y = Math.Clamp( ( int )( place.Y * Height ) - size / 2, 0, Height - size );
            using var read = new Texture2D( Device, new Texture2DDescription {
                Width = size, Height = size, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription( 1, 0 ), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read,
            } );
            var viewProj = camera.View * camera.Projection( Width / ( float )Height );
            var seen = new List<(AvfxFormat.AvfxNode Node, float Much)>();
            // Grey behind, so that what darkens counts as well.
            const float grey = 0.25f;
            Ctx.InputAssembler.InputLayout = Layout;
            Ctx.VertexShader.Set( Vs );
            Ctx.VertexShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.PixelShader.Set( Ps );
            Ctx.PixelShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.PixelShader.SetConstantBuffer( 1, LightBuffer );
            Ctx.PixelShader.SetSampler( 9, Samplers[4] );
            Ctx.PixelShader.SetSampler( 7, Samplers[4] );
            Ctx.Rasterizer.State = Raster;
            Ctx.Rasterizer.SetViewport( 0, 0, Width, Height );
            try {
                foreach( var node in runtime.Particles.Where( p => p.Color.W > 0.001f ).Select( p => p.Node ).Distinct().ToList() ) {
                    Only = node;
                    Ctx.PixelShader.SetShaderResource( 5, null );
                    Ctx.OutputMerger.SetRenderTargets( DepthView, HdrView );
                    Ctx.ClearRenderTargetView( HdrView, new SharpDX.Mathematics.Interop.RawColor4( grey, grey, grey, 1 ) );
                    Ctx.ClearDepthStencilView( DepthView, DepthStencilClearFlags.Depth, 1, 0 );
                    Ctx.OutputMerger.SetRenderTargets( DepthReadView, HdrView );
                    Ctx.PixelShader.SetShaderResource( 5, DepthSrv );
                    if( DrawParticles( runtime, camera, viewProj ) == 0 ) continue;
                    Ctx.CopySubresourceRegion( HdrTexture, 0, new ResourceRegion( x, y, 0, x + size, y + size, 1 ), read, 0 );
                    var box = Ctx.MapSubresource( read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None );
                    var much = 0f;
                    unsafe {
                        for( var row = 0; row < size; row++ ) for( var i = 0; i < size * 4; i++ ) if( i % 4 != 3 ) {
                            var value = ( float )( ( Half* )( box.DataPointer + row * box.RowPitch ) )[i];
                            if( float.IsFinite( value ) ) much += MathF.Min( 2, MathF.Abs( value - grey ) );
                        }
                    }
                    Ctx.UnmapSubresource( read, 0 );
                    if( much > 0.02f * size * size * 3 ) seen.Add( (node, much) );
                }
            }
            finally {
                Only = null;
                Ctx.PixelShader.SetShaderResource( 5, null );
                Ctx.OutputMerger.SetRenderTargets( ( RenderTargetView )null );
            }
            return [.. seen.OrderByDescending( s => s.Much ).Select( s => s.Node )];
        }

        /// <summary>
        /// A plain floor of one colour, 200 m across, under the grid. Hiding what is under it, it writes depth (even unseen);
        /// it sits 2 mm low so a decal lying at its height still shows, as the game lifts them.
        /// </summary>
        private void DrawGround( NMatrix viewProj ) {
            Vertices.Clear();
            var c = new NVector4( GroundColor.X, GroundColor.Y, GroundColor.Z, ShowGround ? GroundColor.W : 0 );
            var y = GroundHeight - 0.002f;
            NVector3 a = new( -100, y, -100 ), b = new( 100, y, -100 ), d = new( 100, y, 100 ), e = new( -100, y, 100 );
            foreach( var at in new[] { a, b, d, a, d, e } ) Vertices.Add( new( at, default, c ) );
            Draw( viewProj, PrimitiveTopology.TriangleList, Blends[DrawMode.Blend], GroundOccludes ? DepthReadWrite : DepthRead );
        }

        private void DrawGrid( NMatrix viewProj ) {
            Vertices.Clear();
            var minor = new NVector4( 1, 1, 1, 0.07f );
            var major = new NVector4( 1, 1, 1, 0.16f );
            for( var i = -10; i <= 10; i++ ) {
                var c = i % 5 == 0 ? major : minor;
                Vertices.Add( new( new( i, GroundHeight, -10 ), default, c ) ); Vertices.Add( new( new( i, GroundHeight, 10 ), default, c ) );
                Vertices.Add( new( new( -10, GroundHeight, i ), default, c ) ); Vertices.Add( new( new( 10, GroundHeight, i ), default, c ) );
            }
            // Axes: X red, Y green, Z blue (1 m) and a 1.7 m character-height marker.
            void Axis( NVector3 a, NVector3 b, NVector4 col ) { Vertices.Add( new( a, default, col ) ); Vertices.Add( new( b, default, col ) ); }
            Axis( NVector3.Zero, NVector3.UnitX, new( 0.9f, 0.3f, 0.3f, 0.9f ) );
            Axis( NVector3.Zero, NVector3.UnitY, new( 0.3f, 0.9f, 0.3f, 0.9f ) );
            Axis( NVector3.Zero, NVector3.UnitZ, new( 0.35f, 0.5f, 1f, 0.9f ) );
            Axis( new( 0.6f, 0, 0 ), new( 0.6f, 1.7f, 0 ), new( 1, 1, 1, 0.12f ) );
            Draw( viewProj, PrimitiveTopology.LineList, Blends[DrawMode.Blend], DepthRead );
        }

        private readonly List<ParticleState> VisibleParticles = [];
        private ShaderResourceView[] FrameTextures = [];
        private readonly List<NVector3> StripScratch = [];

        private static bool SameLayers( TextureLayer[] a, TextureLayer[] b ) =>
            a[0] == b[0] && a[1] == b[1] && a[2] == b[2] && a[3] == b[3];

        private int DrawParticles( AvfxRuntime runtime, OrbitCamera camera, NMatrix viewProj ) {
            var view = camera.View;
            var right = new NVector3( view.M11, view.M21, view.M31 );
            var up = new NVector3( view.M12, view.M22, view.M32 );
            var eye = camera.Eye;
            var textures = runtime.File.Main.Textures;
            var projection = camera.Projection( Width / ( float )Height );
            DepthPerMetre = camera.Orthographic ? projection.M33 : projection.M43;

            // Painter's order: draw priority, then far to near. Unsupported types are counted, not drawn.
            var models = runtime.File.Main.Models;
            var visible = VisibleParticles;
            visible.Clear();
            var allParticles = runtime.Particles;
            for( var i = 0; i < allParticles.Count; i++ ) {
                var p = allParticles[i];
                if( p.Color.W <= 0.001f || Only != null && p.Node != Only ) continue;
                if( !IsSupported( p ) ) { Skipped[p.Kind] = Skipped.GetValueOrDefault( p.Kind ) + 1; continue; }
                if( GroundOccludes && p.DepthTest && Only == null && p.Position.Y < GroundHeight - 0.01f ) BelowGround[p.Node] = BelowGround.GetValueOrDefault( p.Node ) + 1;
                p.SortDistSq = NVector3.DistanceSquared( p.Position, eye );
                visible.Add( p );
            }
            if( visible.Count == 0 ) return 0;
            visible.Sort( static ( a, b ) => {
                var c = a.Priority.CompareTo( b.Priority );
                return c != 0 ? c : b.SortDistSq.CompareTo( a.SortDistSq );
            } );

            // Resolve every texture in this AVFX once per frame instead of per batch via reflection.
            if( FrameTextures.Length < textures.Count ) FrameTextures = new ShaderResourceView[textures.Count];
            for( var i = 0; i < textures.Count; i++ ) FrameTextures[i] = TextureSrv( textures[i].Path.Value );

            var count = 0;
            var batchStart = 0;
            while( batchStart < visible.Count ) {
                var first = visible[batchStart];
                var firstSpecial = first.Special;
                var batchEnd = batchStart;
                Vertices.Clear();
                while( batchEnd < visible.Count && ( batchEnd == batchStart || !firstSpecial && !visible[batchEnd].Special )
                    && SameLayers( visible[batchEnd].Layers, first.Layers ) && visible[batchEnd].Distortion == first.Distortion
                    && visible[batchEnd].Distorted == first.Distorted && visible[batchEnd].SoftRange == first.SoftRange && visible[batchEnd].Mode == first.Mode
                    && visible[batchEnd].DepthTest == first.DepthTest && visible[batchEnd].DepthWrite == first.DepthWrite && visible[batchEnd].Cull == first.Cull && visible[batchEnd].IsBillboard == first.IsBillboard ) {
                    var before = Vertices.Count;
                    AddGeometry( visible[batchEnd], right, up, eye, models, runtime.Scene );
                    Adjust( visible[batchEnd], before, eye, runtime.Scene );
                    if( Outline.Count > 0 && visible[batchEnd].Node is { } drawn && Outline.Contains( drawn ) ) Collect( drawn, before, viewProj, MaskOf( visible[batchEnd], textures ) );
                    batchEnd++;
                }

                // An enabled layer without a texture samples nothing (0), which hides the particle, as in the game.
                for( var i = 0; i < 4; i++ ) {
                    var layer = first.Layers[i];
                    var srv = layer.On && layer.Texture >= 0 && layer.Texture < textures.Count ? FrameTextures[layer.Texture] : null;
                    Ctx.PixelShader.SetShaderResource( i, srv );
                    Ctx.PixelShader.SetSampler( i, Samplers[Math.Clamp( layer.WrapU, 0, 2 ) * 3 + Math.Clamp( layer.WrapV, 0, 2 )] );
                }
                var bend = first.Distortion.On && first.Distortion.Texture >= 0 && first.Distortion.Texture < textures.Count ? FrameTextures[first.Distortion.Texture] : null;
                Ctx.PixelShader.SetShaderResource( 4, bend );
                Ctx.PixelShader.SetSampler( 4, Samplers[Math.Clamp( first.Distortion.WrapU, 0, 2 ) * 3 + Math.Clamp( first.Distortion.WrapV, 0, 2 )] );
                if( firstSpecial ) {
                    void Bind( int slot, TextureLayer layer ) {
                        var srv = layer.On && layer.Texture >= 0 && layer.Texture < textures.Count ? FrameTextures[layer.Texture] : null;
                        Ctx.PixelShader.SetShaderResource( slot, srv );
                        Ctx.PixelShader.SetSampler( slot, Samplers[Math.Clamp( layer.WrapU, 0, 2 ) * 3 + Math.Clamp( layer.WrapV, 0, 2 )] );
                    }
                    Bind( 6, first.Normal );
                    Bind( 8, first.Palette with { WrapV = first.Palette.WrapU } );
                    var cube = first.Reflection.On && first.Reflection.Texture >= 0 && first.Reflection.Texture < textures.Count ? Cubes.Get( textures[first.Reflection.Texture].Path.Value ) : null;
                    if( cube == null ) first.Reflection = default;
                    Ctx.PixelShader.SetShaderResource( 7, cube );
                }
                // Untextured billboards draw as soft dots so their positions stay readable.
                var untextured = !( first.Layers[0].On || first.Layers[1].On || first.Layers[2].On || first.Layers[3].On );
                var multiply = first.Mode is DrawMode.Multiply or DrawMode.Unknown_Multiply_9;
                var flags = new NVector4( untextured && first.IsBillboard ? 1 : 0, first.Mode is DrawMode.Screen or DrawMode.Unknown_Screen_12 ? 1 : 0, multiply ? 1 : 0, 0 );
                if( !Blends.TryGetValue( first.Mode, out var blend ) ) blend = Blends[DrawMode.Blend];
                var solid = first.DepthWrite && first.DepthTest && first.SoftRange <= 0;
                if( solid ) {
                    // Depth cannot be read and written at once.
                    Ctx.PixelShader.SetShaderResource( 5, null );
                    Ctx.OutputMerger.SetRenderTargets( DepthView, HdrView );
                }
                void Pass( RasterizerState side ) {
                    Ctx.Rasterizer.State = side;
                    Draw( viewProj, PrimitiveTopology.TriangleList, blend, solid ? DepthReadWrite : first.DepthTest ? DepthRead : DepthOff, flags, first.Layers, bend == null ? default : first.Distorted, first.DepthTest ? first.SoftRange : 0, firstSpecial ? first : null, eye );
                }
                // "Double" shows both sides, the far one first, so that what is seen through does not depend on the order of the faces.
                if( first.Cull is CullingType.Back or CullingType.Double ) Pass( BackOnly );
                if( first.Cull is CullingType.Front or CullingType.Double ) Pass( FrontOnly );
                if( first.Cull == CullingType.None ) Pass( Raster );
                if( solid ) {
                    Ctx.OutputMerger.SetRenderTargets( DepthReadView, HdrView );
                    Ctx.PixelShader.SetShaderResource( 5, DepthSrv );
                }
                count += batchEnd - batchStart;
                batchStart = batchEnd;
            }
            Ctx.Rasterizer.State = Raster;
            return count;
        }

        /// <summary>What applies to every type: the depth offset, and fading out near to or far from the camera (or the caster).</summary>
        private void Adjust( ParticleState p, int from, NVector3 eye, PreviewScene scene ) {
            if( p.Lift == 0 && p.Near.Z == 0 && p.Far.Z == 0 ) return;
            static float Past( NVector4 range, float distance ) => Math.Clamp( ( distance - range.X ) / MathF.Max( 1e-4f, range.Y - range.X ), 0, 1 );
            NVector3 Base( NVector4 range ) => range.W > 0 && scene != null ? scene.Caster.Position : eye;
            foreach( ref var v in CollectionsMarshal.AsSpan( Vertices )[from..] ) {
                v.Lift = p.Lift;
                if( p.Near.Z > 0 ) v.Color.W *= Past( p.Near, NVector3.Distance( v.Position, Base( p.Near ) ) );
                if( p.Far.Z > 0 ) v.Color.W *= 1 - Past( p.Far, NVector3.Distance( v.Position, Base( p.Far ) ) );
            }
        }

        /// <summary>Particle types the preview can draw; the rest are listed in the status line.</summary>
        public readonly Dictionary<ParticleType, int> Skipped = [];

        private static bool IsSupported( ParticleState p ) => p.Kind switch {
            ParticleType.Parameter or ParticleType.Powder or ParticleType.Quad or ParticleType.Windmill
                or ParticleType.Decal or ParticleType.DecalRing or ParticleType.Disc => p.Size.X != 0 || p.Scale3.Z != 0,
            ParticleType.Model or ParticleType.LightModel => p.ModelIndex >= 0,
            ParticleType.Line or ParticleType.Laser or ParticleType.Polyline => p.Trail != null || p.Length != 0 || p.ConnectTo != null,
            ParticleType.Polygon => p.Size.X != 0,
            ParticleType.ModelSkin or ParticleType.Dissolve => true,
            _ => false,
        } || p.Simple != null;

        private static Uvs Uv( ParticleState p, float x, float y ) {
            var uv = p.UvRect;
            var point = new NVector2( uv.X + ( uv.Z - uv.X ) * x - 0.5f, uv.Y + ( uv.W - uv.Y ) * y - 0.5f );
            var result = new Uvs { Power = p.DistortPower };
            var sets = p.UvSets;
            var layers = p.Layers;
            if( layers[0].On ) result.A = sets[0].Apply( point );
            else result.A = new NVector2( x, y ); // untextured soft billboard dots still read uv.xy
            if( layers[1].On ) result.B = sets[1].Apply( point );
            if( layers[2].On ) result.C = sets[2].Apply( point );
            if( layers[3].On ) result.D = sets[3].Apply( point );
            if( p.Distortion.On ) result.Distortion = sets[4].Apply( point );
            return result;
        }

        /// <summary>The two in-plane axes (scaled) of a flat particle, from its normal axis.</summary>
        private static (NVector3 A, NVector3 B) PlaneAxes( ParticleState p ) {
            var (a, b) = p.Base switch {
                RotationDirectionBase.X => (NVector3.UnitY, NVector3.UnitZ),
                RotationDirectionBase.Y => (NVector3.UnitX, -NVector3.UnitZ),
                _ => (NVector3.UnitX, NVector3.UnitY),
            };
            return (NVector3.TransformNormal( a, p.World ), NVector3.TransformNormal( b, p.World ));
        }

        /// <summary>The particle's frame with its orientation replaced by one that faces the camera, in the way its type asks.</summary>
        private static NMatrix Face( ParticleState p, NVector3 right, NVector3 up, NVector3 eye ) {
            static NVector3 Unit( NVector3 v, NVector3 fallback ) => v.LengthSquared() > 1e-10f ? NVector3.Normalize( v ) : fallback;
            var back = NVector3.Cross( right, up );
            var toEye = Unit( eye - p.Position, back );
            NVector3 x = right, y = up, z = back;
            switch( p.Base ) {
                case RotationDirectionBase.BillboardAxisY:
                case RotationDirectionBase.CameraBillboardAxisY:
                    z = p.Base == RotationDirectionBase.BillboardAxisY ? back : toEye;
                    z = Unit( z with { Y = 0 }, NVector3.UnitZ );
                    (x, y) = (NVector3.Cross( NVector3.UnitY, z ), NVector3.UnitY);
                    break;
                case RotationDirectionBase.CameraBillboard:
                    z = toEye;
                    x = Unit( NVector3.Cross( up, z ), right );
                    y = NVector3.Cross( z, x );
                    break;
                case RotationDirectionBase.TreeBillboard:
                case RotationDirectionBase.MoveDirectionBillboard:
                    // Keeps its own upright axis (or its movement's) and turns around it.
                    y = Unit( p.Base == RotationDirectionBase.TreeBillboard ? new( p.World.M21, p.World.M22, p.World.M23 ) : p.Velocity, up );
                    x = Unit( NVector3.Cross( y, toEye ), right );
                    z = NVector3.Cross( x, y );
                    break;
            }
            return p.Facing * new NMatrix( x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, p.Position.X, p.Position.Y, p.Position.Z, 1 );
        }

        private void AddGeometry( ParticleState p, NVector3 right, NVector3 up, NVector3 eye, List<AvfxFormat.AvfxModel> models, PreviewScene scene ) {
            if( p.Simple != null ) {
                AddSparks( p, right, up, eye );
                return;
            }
            if( p.IsBillboard ) p.World = Face( p, right, up, eye );
            switch( p.Kind ) {
                case ParticleType.Line:
                case ParticleType.Laser:
                case ParticleType.Polyline:
                    AddRibbon( p, eye );
                    return;
                case ParticleType.Polygon:
                    AddPolygon( p );
                    return;
                case ParticleType.ModelSkin:
                case ParticleType.Dissolve:
                    AddSkin( p, eye, scene );
                    return;
                case ParticleType.LightModel:
                case ParticleType.Model:
                    AddModel( p, models, eye );
                    return;
                case ParticleType.Disc:
                    AddDisc( p );
                    return;
                case ParticleType.DecalRing:
                    AddRing( p );
                    return;
            }

            var (a, b) = PlaneAxes( p );
            NVector3 r = a * 0.5f * PreviewCalibration.PlaneSize, u = b * 0.5f * PreviewCalibration.PlaneSize;
            if( p.Kind == ParticleType.Windmill ) {
                AddWindmill( p, r, u );
                return;
            }
            // The game's decal shader reads its picture with both coordinates from the far side: the top of it is at the front.
            float from = p.Kind == ParticleType.Decal ? 1 : 0, to = 1 - from;
            var tl = new Vertex( p.Position - r + u, Uv( p, from, from ), p.Color );
            var tr = new Vertex( p.Position + r + u, Uv( p, to, from ), p.Color );
            var bl = new Vertex( p.Position - r - u, Uv( p, from, to ), p.Color );
            var br = new Vertex( p.Position + r - u, Uv( p, to, to ), p.Color );
            Vertices.Add( tl ); Vertices.Add( tr ); Vertices.Add( bl );
            Vertices.Add( tr ); Vertices.Add( br ); Vertices.Add( bl );
        }

        /// <summary>The small particles of a "simple animation" burst: camera-facing (or flat) sprites, or short lines.</summary>
        private void AddSparks( ParticleState p, NVector3 right, NVector3 up, NVector3 eye ) {
            var simple = p.Simple;
            var sparks = simple.Sparks;
            var scale = simple.ScaledByParent ? new NVector2( p.Scale3.X, p.Scale3.Y ) : NVector2.One;
            var pivot = simple.Pivot;
            var gravity = simple.Gravity;
            var bound = simple.IsBound;
            var ramp = simple.GetColorRamp();
            var (uvU, uvV) = simple.UvGrid;
            float invU = 1f / uvU, invV = 1f / uvV;
            var isLine = p.Kind == ParticleType.Line;
            var (r, u) = simple.Facing switch { 1 => (NVector3.UnitX, -NVector3.UnitZ), 2 => (NVector3.UnitX, NVector3.UnitY), _ => (right, up) };
            var forward = NVector3.Cross( r, u );
            var world = p.World;
            var pColor = p.Color;

            if( !isLine ) Vertices.EnsureCapacity( Vertices.Count + sparks.Length * 6 );
            for( var i = 0; i < sparks.Length; i++ ) {
                ref readonly var spark = ref sparks[i];
                if( !spark.Live ) continue;
                var localPos = spark.Position + gravity * ( spark.Age * spark.Age * 0.5f );
                var at = bound ? NVector3.Transform( localPos, world ) : localPos;
                var tint = ramp.Eval( spark.Age );
                var color = tint * pColor;
                if( isLine ) {
                    var localVel = spark.Velocity + gravity * spark.Age;
                    var direction = bound ? NVector3.TransformNormal( localVel, world ) : localVel;
                    if( direction.LengthSquared() < 1e-12f ) continue;
                    AddStrip( p, at, at - NVector3.Normalize( direction ) * spark.Length, eye, 0.01f, 0.01f, 0.01f, tint * p.ColorBegin, tint * p.ColorCenter, tint * p.ColorEnd, 2 );
                    continue;
                }
                float sx = spark.Size.X * scale.X, sy = spark.Size.Y * scale.Y;
                NVector3 wx, wy;
                var ang = spark.Angles;
                if( ang.X == 0f && ang.Y == 0f ) {
                    if( ang.Z == 0f ) {
                        wx = r * sx;
                        wy = u * sy;
                    }
                    else {
                        var (sz, cz) = MathF.SinCos( ang.Z );
                        wx = ( r * cz + u * sz ) * sx;
                        wy = ( -r * sz + u * cz ) * sy;
                    }
                }
                else {
                    var turn = NMatrix.CreateRotationZ( ang.Z ) * NMatrix.CreateRotationX( ang.X ) * NMatrix.CreateRotationY( ang.Y );
                    wx = ( r * turn.M11 + u * turn.M12 + forward * turn.M13 ) * sx;
                    wy = ( r * turn.M21 + u * turn.M22 + forward * turn.M23 ) * sy;
                }
                var center = pivot == NVector2.Zero ? at : at + wx * pivot.X + wy * pivot.Y;
                int cx = spark.Cell % uvU, cy = spark.Cell / uvU;
                float u0 = ( cx + ( spark.Reverse ? 1 : 0 ) ) * invU;
                float u1 = ( cx + ( spark.Reverse ? 0 : 1 ) ) * invU;
                float v0 = cy * invV;
                float v1 = ( cy + 1 ) * invV;
                NVector2 uvTl = new( u0, v0 ), uvTr = new( u1, v0 ), uvBl = new( u0, v1 ), uvBr = new( u1, v1 );
                var tl = new Vertex( center - wx + wy, new Uvs { A = uvTl, B = uvTl, C = uvTl, D = uvTl }, color );
                var tr = new Vertex( center + wx + wy, new Uvs { A = uvTr, B = uvTr, C = uvTr, D = uvTr }, color );
                var bl = new Vertex( center - wx - wy, new Uvs { A = uvBl, B = uvBl, C = uvBl, D = uvBl }, color );
                var br = new Vertex( center + wx - wy, new Uvs { A = uvBr, B = uvBr, C = uvBr, D = uvBr }, color );
                Vertices.Add( tl ); Vertices.Add( tr ); Vertices.Add( bl );
                Vertices.Add( tr ); Vertices.Add( br ); Vertices.Add( bl );
            }
        }

        /// <summary>Four quarters around the centre, each showing the whole texture turned (or mirrored) into place.</summary>
        private void AddWindmill( ParticleState p, NVector3 r, NVector3 u ) {
            var mirror = p.Node.GetData() is AvfxFormat.AvfxParticleDataWindmill { WindmillUVType.Value: WindmillUVType.Mirror };
            void Quarter( float x, float y, (float U, float V) a, (float U, float V) b, (float U, float V) c, (float U, float V) d ) {
                Vertex At( float dx, float dy, (float U, float V) uv ) => new( p.Position + r * ( x + dx ) + u * ( y - dy ), Uv( p, uv.U, uv.V ), p.Color );
                Vertex tl = At( 0, 0, a ), tr = At( 1, 0, b ), bl = At( 0, 1, c ), br = At( 1, 1, d );
                Vertices.Add( tl ); Vertices.Add( tr ); Vertices.Add( bl );
                Vertices.Add( tr ); Vertices.Add( br ); Vertices.Add( bl );
            }
            Quarter( -1, 1, (0, 0), (1, 0), (0, 1), (1, 1) );
            if( mirror ) { Quarter( 0, 1, (1, 0), (0, 0), (1, 1), (0, 1) ); Quarter( -1, 0, (0, 1), (1, 1), (0, 0), (1, 0) ); }
            else { Quarter( 0, 1, (0, 1), (0, 0), (1, 1), (1, 0) ); Quarter( -1, 0, (1, 0), (1, 1), (0, 0), (0, 1) ); }
            Quarter( 0, 0, (1, 1), (0, 1), (1, 0), (0, 0) );
        }

        /// <summary>A band around the particle's axis, its two ends and two edges each with their own radius and height; u runs from the inner edge out, v around (only so do the game's full circles join up).</summary>
        private void AddDisc( ParticleState p ) {
            // It lies flat whatever its base axis: the game's own lie on the ground unturned, and those that face the camera are all turned up by 90°.
            NVector3 a = NVector3.TransformNormal( NVector3.UnitX, p.World ), b = NVector3.TransformNormal( -NVector3.UnitZ, p.World ), axis = NVector3.TransformNormal( NVector3.UnitY, p.World );
            var count = Math.Clamp( ( int )MathF.Ceiling( 64 * p.RingArc / MathF.Tau ), 3, 512 );
            NVector4 inner = p.Color * p.ColorBegin, outer = p.Color * p.ColorEnd;
            Vertex At( float t, bool outside ) {
                var (sin, cos) = MathF.SinCos( t * p.RingArc );
                var h = p.RingHeights;
                var radius = outside ? p.RingOuter + ( p.RingOuterEnd - p.RingOuter ) * t : p.RingInner + ( p.RingInnerEnd - p.RingInner ) * t;
                var height = outside ? h.Y + ( h.W - h.Y ) * t : h.X + ( h.Z - h.X ) * t;
                return new( p.Position + ( a * cos + b * sin ) * radius + axis * height, Uv( p, outside ? 1 : 0, t ), outside ? outer : inner );
            }
            Vertex i0 = At( 0, false ), o0 = At( 0, true );
            for( var i = 1; i <= count; i++ ) {
                Vertex i1 = At( i / ( float )count, false ), o1 = At( i / ( float )count, true );
                Vertices.Add( i0 ); Vertices.Add( o0 ); Vertices.Add( i1 );
                Vertices.Add( i1 ); Vertices.Add( o0 ); Vertices.Add( o1 );
                (i0, o0) = (i1, o1);
            }
        }

        /// <summary>A ring on the ground, or a fan of one opening to both sides of its front (+Z); u runs inwards, v around from behind, as in the game's shader.</summary>
        private void AddRing( ParticleState p ) {
            NVector3 side = NVector3.TransformNormal( NVector3.UnitX, p.World ), front = NVector3.TransformNormal( NVector3.UnitZ, p.World );
            var count = Math.Clamp( ( int )MathF.Ceiling( 64 * p.RingArc / MathF.Tau ), 3, 64 );
            Vertex At( float t, bool outside ) {
                var angle = ( t - 0.5f ) * p.RingArc;
                return new( p.Position + ( side * MathF.Sin( angle ) + front * MathF.Cos( angle ) ) * ( outside ? p.RingOuter : p.RingInner ), Uv( p, outside ? 0 : 1, angle / MathF.Tau + 0.5f ), p.Color );
            }
            Vertex i0 = At( 0, false ), o0 = At( 0, true );
            for( var i = 1; i <= count; i++ ) {
                Vertex i1 = At( i / ( float )count, false ), o1 = At( i / ( float )count, true );
                Vertices.Add( i0 ); Vertices.Add( o0 ); Vertices.Add( i1 );
                Vertices.Add( i1 ); Vertices.Add( o0 ); Vertices.Add( o1 );
                (i0, o0) = (i1, o1);
            }
        }

        /// <summary>
        /// Camera-facing strip for Line / Laser / Polyline: from the particle along its axis (or to the target when
        /// connected), with begin/centre/end widths and colours; u runs along the strip.
        /// </summary>
        private void AddRibbon( ParticleState p, NVector3 eye ) {
            if( p.Trail != null ) {
                var scale = ( p.Scale3.X == 0 ? 1 : p.Scale3.X ) * PreviewCalibration.RibbonWidth;
                AddStrip( p, p.Smooth ? Curve( p.Trail ) : p.Trail, eye, p.WidthBegin * scale, p.WidthCenter * scale, p.WidthEnd * scale, p.ColorBegin, p.ColorCenter, p.ColorEnd );
                return;
            }
            var start = p.Position;
            var lengthScale = p.Kind == ParticleType.Laser ? p.Scale3.Z : p.Scale3.Y;
            var end = p.ConnectTo ?? start + p.Axis * p.Length * ( lengthScale == 0 ? 1 : lengthScale );
            var widthScale = ( p.Scale3.X == 0 ? 1 : p.Scale3.X ) * PreviewCalibration.RibbonWidth;
            AddStrip( p, start, end, eye, p.WidthBegin * widthScale, p.WidthCenter * widthScale, p.WidthEnd * widthScale, p.ColorBegin, p.ColorCenter, p.ColorEnd, p.Pieces );
        }

        private void AddStrip( ParticleState p, NVector3 start, NVector3 end, NVector3 eye, float w0, float w1, float w2, NVector4 c0, NVector4 c1, NVector4 c2, int segments ) {
            if( NVector3.DistanceSquared( start, end ) < 1e-10f ) return;
            StripScratch.Clear();
            var delta = end - start;
            var invSeg = 1f / segments;
            for( var i = 0; i <= segments; i++ ) StripScratch.Add( start + delta * ( i * invSeg ) );
            AddStrip( p, StripScratch, eye, w0, w1, w2, c0, c1, c2 );
        }

        /// <summary>A smooth curve through the points, four pieces between each two.</summary>
        private List<NVector3> Curve( List<NVector3> points ) {
            StripScratch.Clear();
            for( var i = 0; i + 1 < points.Count; i++ ) {
                NVector3 a = points[Math.Max( i - 1, 0 )], b = points[i], c = points[i + 1], d = points[Math.Min( i + 2, points.Count - 1 )];
                for( var k = 0; k < 4; k++ ) {
                    var t = k / 4f;
                    StripScratch.Add( 0.5f * ( 2 * b + ( c - a ) * t + ( 2 * a - 5 * b + 4 * c - d ) * t * t + ( 3 * b - a - 3 * c + d ) * t * t * t ) );
                }
            }
            if( points.Count > 0 ) StripScratch.Add( points[^1] );
            return StripScratch;
        }

        private void AddStrip( ParticleState p, List<NVector3> points, NVector3 eye, float w0, float w1, float w2, NVector4 c0, NVector4 c1, NVector4 c2 ) {
            var segments = points.Count - 1;
            Vertex? prevA = null, prevB = null, prevM = null;
            void Band( Vertex a0, Vertex b0, Vertex a1, Vertex b1 ) {
                Vertices.Add( a0 ); Vertices.Add( b0 ); Vertices.Add( a1 );
                Vertices.Add( a1 ); Vertices.Add( b0 ); Vertices.Add( b1 );
            }
            for( var i = 0; i <= segments; i++ ) {
                var t = i / ( float )segments;
                var point = points[i];
                var dir = points[Math.Min( i + 1, segments )] - points[Math.Max( i - 1, 0 )];
                var (first, by) = t < p.CenterAt ? (true, t / p.CenterAt) : (false, ( t - p.CenterAt ) / ( 1 - p.CenterAt ));
                var width = first ? w0 + ( w1 - w0 ) * by : w1 + ( w2 - w1 ) * by;
                var color = ( first ? NVector4.Lerp( c0, c1, by ) : NVector4.Lerp( c1, c2, by ) ) * p.Color;
                var edge = p.Edged ? ( first ? NVector4.Lerp( p.EdgeBegin, p.EdgeCenter, by ) : NVector4.Lerp( p.EdgeCenter, p.EdgeEnd, by ) ) * p.Color : color;
                var side = NVector3.Cross( dir, eye - point );
                side = side.LengthSquared() < 1e-10f ? NVector3.UnitX : NVector3.Normalize( side );
                var a = new Vertex( point - side * width * 0.5f, Uv( p, t, 0 ), edge );
                var b = new Vertex( point + side * width * 0.5f, Uv( p, t, 1 ), edge );
                var m = p.Edged ? new Vertex( point, Uv( p, t, 0.5f ), color ) : default;
                if( prevA is { } pa && prevB is { } pb ) {
                    if( p.Edged ) { Band( pa, prevM.Value, a, m ); Band( prevM.Value, pb, m, b ); }
                    else Band( pa, pb, a, b );
                }
                (prevA, prevB, prevM) = (a, b, m);
            }
        }

        /// <summary>Filled regular polygon in the particle's plane (radius = half the scale).</summary>
        private void AddPolygon( ParticleState p ) {
            var (a, b) = PlaneAxes( p );
            var center = new Vertex( p.Position, Uv( p, 0.5f, 0.5f ), p.Color );
            for( var i = 0; i < p.PolygonSides; i++ ) {
                float a0 = i * MathF.PI * 2 / p.PolygonSides, a1 = ( i + 1 ) * MathF.PI * 2 / p.PolygonSides;
                NVector3 Point( float angle ) => p.Position + ( a * MathF.Cos( angle ) + b * MathF.Sin( angle ) ) * 0.5f;
                Vertices.Add( center );
                Vertices.Add( new Vertex( Point( a0 ), Uv( p, 0.5f + 0.5f * MathF.Cos( a0 ), 0.5f + 0.5f * MathF.Sin( a0 ) ), p.Color ) );
                Vertices.Add( new Vertex( Point( a1 ), Uv( p, 0.5f + 0.5f * MathF.Cos( a1 ), 0.5f + 0.5f * MathF.Sin( a1 ) ), p.Color ) );
            }
        }

        /// <summary>
        /// ModelSkin covers the character's own mesh, posed as it is drawn and a hair's breadth off it. Dissolve, and a character without
        /// a mesh, show as a glow on the caster's bones.
        /// </summary>
        private void AddSkin( ParticleState p, NVector3 eye, PreviewScene scene ) {
            if( scene == null ) return;
            if( p.Kind == ParticleType.ModelSkin && scene.Caster.Model is { Triangles.Count: > 0 } model && scene.Caster.Pose != null && model.Skin.Count == model.Triangles.Count ) {
                var actor = scene.Caster;
                var bones = model.SkinMatrices( actor.Pose, weapons: false );
                var placed = NMatrix.CreateFromQuaternion( actor.Rotation ) * NMatrix.CreateTranslation( actor.Position );
                for( var i = 0; i < bones.Length; i++ ) bones[i] *= placed;
                var start = Vertices.Count;
                CollectionsMarshal.SetCount( Vertices, start + model.Triangles.Count );
                // Each corner is independent of the others.
                System.Threading.Tasks.Parallel.For( 0, model.Triangles.Count, i => {
                    var (position, normal) = model.Triangles[i];
                    NVector3 at = default, outward = default;
                    var total = 0f;
                    foreach( var (bone, weight) in model.Skin[i] ) {
                        at += NVector3.Transform( position, bones[bone] ) * weight;
                        outward += NVector3.TransformNormal( normal, bones[bone] ) * weight;
                        total += weight;
                    }
                    if( total > 0 ) at /= total;
                    outward = outward.LengthSquared() > 1e-10f ? NVector3.Normalize( outward ) : NVector3.UnitY;
                    at += outward * 0.003f;
                    var facing = MathF.Abs( NVector3.Dot( outward, NVector3.Normalize( eye - at ) ) );
                    var colour = NVector4.Lerp( p.ColorBegin, p.ColorEnd, MathF.Pow( MathF.Max( facing, 1e-5f ), p.FresnelPower ) );
                    var uv = model.Uvs.Count == model.Triangles.Count ? model.Uvs[i] - new NVector2( 0.5f ) : default;
                    var uvs = new Uvs();
                    for( var k = 0; k < 4; k++ ) if( p.Layers[k].On ) uvs[k] = p.UvSets[k].Apply( uv );
                    CollectionsMarshal.AsSpan( Vertices )[start + i] = new Vertex( at, uvs, p.Color * colour );
                } );
                return;
            }
            var color = p.ColorBegin;
            foreach( var (from, to) in ActorRig.Segments ) {
                AddStrip( p, scene.Caster.Bone( from ), scene.Caster.Bone( to ), eye, 0.16f, 0.16f, 0.16f, color, color, color, 1 );
            }
        }

        private static unsafe LightConstants Pack( List<EffectLight> lights ) {
            var lit = new LightConstants { Count = lights.Count };
            for( var i = 0; i < lights.Count; i++ ) {
                var l = lights[i];
                (lit.At[i * 4], lit.At[i * 4 + 1], lit.At[i * 4 + 2], lit.At[i * 4 + 3]) = (l.Position.X, l.Position.Y, l.Position.Z, l.Range);
                (lit.Glow[i * 4], lit.Glow[i * 4 + 1], lit.Glow[i * 4 + 2], lit.Glow[i * 4 + 3]) = (l.Color.X, l.Color.Y, l.Color.Z, ( int )l.Falloff + 1);
            }
            return lit;
        }

        /// <summary>Reference figures for the caster and the target, and optionally their bind points.</summary>
        private unsafe void DrawCharacters( NMatrix viewProj, PreviewScene scene, List<EffectLight> lights ) {
            var lit = Pack( lights );
            // Character meshes first: opaque, depth-writing, so effects are hidden behind the body where they should be.
            // The mesh is uploaded once per model (shaded in actor space); each actor only supplies its world matrix.
            var meshes = new[] { scene.Caster, scene.Target }.Where( a => ( ShowTarget || a != scene.Target ) && a.Model != null && !Stage.HideActors ).Select( a => (Actor: a, a.Model, Bones: a.Model.SkinMatrices( a.Pose, weapons: a == scene.Caster )) )
                .Concat( scene.Props.Select( p => (scene.Caster, p.Model, p.Bones) ) );
            if( Stage.Current is { } stage ) meshes = meshes.Append( (scene.Caster, stage.Model, stage.Bones) );
            NMatrix Standing( ActorRig actor ) => NMatrix.CreateFromQuaternion( actor.Rotation ) * NMatrix.CreateTranslation( actor.Position );
            var placed = meshes.Select( m => (m.Model, m.Bones, World: Standing( m.Item1 )) )
                .Concat( SceneProps.All.Where( p => p.Visible ).Select( p => (p.Model, p.Bones, World: p.OnCharacter ? p.World * Standing( scene.Caster ) : p.World) ) ).ToList();
            (Placed, PlacedView) = ([.. placed.Where( p => p.Model.Triangles.Count > 0 )], viewProj);
            var shaded = new List<(ShaderPart Part, NMatrix[] Bones, NMatrix World, string Material)>();
            foreach( var (model, bones, world) in placed ) {
                if( model.Triangles.Count == 0 ) continue;
                var buffer = MeshBuffer( model );
                UploadBones( bones );
                var constants = new Constants { ViewProjection = world * viewProj };
                Ctx.UpdateSubresource( ref constants, ConstantBuffer );
                var textured = ShowTextures && model.Uvs.Count == model.Triangles.Count && model.Parts.Any( p => p.Texture != null );
                lit.World = world;
                Ctx.UpdateSubresource( ref lit, LightBuffer );
                Ctx.VertexShader.SetConstantBuffer( 1, LightBuffer );
                Ctx.PixelShader.SetConstantBuffer( 1, LightBuffer );
                Ctx.InputAssembler.InputLayout = CharacterLayout;
                Ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                Ctx.InputAssembler.SetVertexBuffers( 0, new VertexBufferBinding( buffer, Utilities.SizeOf<SkinVertex>(), 0 ) );
                Ctx.VertexShader.Set( CharacterVs );
                Ctx.VertexShader.SetShaderResource( 0, BoneView );
                Ctx.PixelShader.Set( CharacterPs );
                Ctx.OutputMerger.SetBlendState( Opaque );
                Ctx.OutputMerger.SetDepthStencilState( DepthReadWrite );
                if( !textured ) Ctx.Draw( model.Triangles.Count, 0 );
                else {
                    // Each material with its colour texture; the sampler repeats, as scenery tiles its textures
                    Ctx.PixelShader.SetSampler( 0, Samplers[0] );
                    var over = new List<(int Start, int Count, string Kind, string Of, string Material)>();
                    foreach( var (start, count, texture, material) in model.Parts ) {
                        if( model.ShaderParts.TryGetValue( start, out var own ) ) { shaded.Add( (own, bones, world, PartPaint.Read( texture ).Of) ); continue; }
                        if( PartPaint.Read( texture ) is { Kind.Length: > 0 } paint ) { over.Add( (start, count, paint.Kind, paint.Of, material ?? "") ); continue; }
                        var flat = MdlMaterials.FlatColour( texture );
                        var srv = texture == null || flat != null ? null : TextureSrv( texture );
                        constants.Flags = flat is { } colour ? new( -1, colour.X, colour.Y, colour.Z ) : new( srv != null ? 1 : 0, 0, 0, 0 );
                        Ctx.UpdateSubresource( ref constants, ConstantBuffer );
                        Ctx.PixelShader.SetShaderResource( 1, srv );
                        Ctx.Draw( count, start );
                    }
                    // Then what lies over them: hair first as cut-outs, so it hides what is behind it, then every soft edge, mark and shadow
                    var look = CharacterLook.Current;
                    foreach( var soft in new[] { false, true } ) {
                        Ctx.OutputMerger.SetBlendState( soft ? Blends[DrawMode.Blend] : Opaque );
                        Ctx.OutputMerger.SetDepthStencilState( soft ? DepthRead : DepthReadWrite );
                        foreach( var (start, count, kind, of, material) in over ) {
                            if( kind is "none" or "shader" || ( soft ? kind == "cut" : kind is not ( "hair" or "veil" or "cut" ) ) ) continue;
                            var flat = MdlMaterials.FlatColour( of );
                            var face = material.Contains( "_etc_", StringComparison.OrdinalIgnoreCase );
                            NVector4 Colour( float x, NVector3 c ) => new( x, c.X, c.Y, c.Z );
                            constants.Flags = kind switch {
                                "hair" => Colour( 2, look.Hair ), "tattoo" => Colour( 2, look.Feature ), "shade" => new( 3, 0, 0, 0.5f ),
                                "veil" or "cut" => new( 5, 0, 0, 0 ), _ => flat is { } plain ? Colour( -1, plain ) : new( 4, 0, 0, 0.3f ),
                            };
                            if( kind == "glass" && flat != null ) continue; // clear
                            constants.Layer1 = new( kind == "tattoo" || face ? look.Feature : look.Highlight, soft ? 0 : 1 );
                            Ctx.UpdateSubresource( ref constants, ConstantBuffer );
                            Ctx.PixelShader.SetShaderResource( 1, TextureSrv( of ) );
                            Ctx.Draw( count, start );
                        }
                    }
                    constants.Layer1 = default;
                    Ctx.OutputMerger.SetBlendState( Opaque );
                    Ctx.OutputMerger.SetDepthStencilState( DepthReadWrite );
                    Ctx.PixelShader.SetShaderResource( 1, null );
                }
            }
            if( shaded.Count > 0 ) DrawShaded( shaded, viewProj );
            Ctx.InputAssembler.InputLayout = Layout;
            Ctx.VertexShader.Set( Vs );
            Ctx.PixelShader.Set( Ps );

            Vertices.Clear();
            if( !Stage.HideActors ) foreach( var (actor, color) in new[] { (scene.Caster, new NVector4( 0.55f, 0.8f, 1f, 0.55f )), (scene.Target, new NVector4( 1f, 0.55f, 0.5f, 0.45f )) } ) {
                if( !ShowTarget && actor == scene.Target ) continue;
                foreach( var (from, to) in ActorRig.Segments ) {
                    if( actor.Skeleton != null && ( actor.Skeleton.IndexOf( from ) < 0 || actor.Skeleton.IndexOf( to ) < 0 ) ) continue; // not a person
                    Vertices.Add( new( actor.Bone( from ), default, color ) );
                    Vertices.Add( new( actor.Bone( to ), default, color ) );
                }
                // Facing marker on the ground.
                Vertices.Add( new( actor.ToWorld( new( 0, 0.01f, 0 ) ), default, color ) );
                Vertices.Add( new( actor.ToWorld( new( 0, 0.01f, 0.5f ) ), default, color ) );
                if( !ShowBindPoints ) continue;
                var mark = new NVector4( 1, 0.9f, 0.3f, 0.9f );
                foreach( var id in actor.BindPoints.Keys ) {
                    var pt = actor.BindPoint( id );
                    const float s = 0.025f;
                    Vertices.Add( new( pt - NVector3.UnitX * s, default, mark ) ); Vertices.Add( new( pt + NVector3.UnitX * s, default, mark ) );
                    Vertices.Add( new( pt - NVector3.UnitY * s, default, mark ) ); Vertices.Add( new( pt + NVector3.UnitY * s, default, mark ) );
                    Vertices.Add( new( pt - NVector3.UnitZ * s, default, mark ) ); Vertices.Add( new( pt + NVector3.UnitZ * s, default, mark ) );
                }
            }
            Draw( viewProj, PrimitiveTopology.LineList, Blends[DrawMode.Blend], DepthRead );
        }

        /// <summary>The parts whose material has a shader package of its own, drawn by that package's programs over everything solid.</summary>
        private void DrawShaded( List<(ShaderPart Part, NMatrix[] Bones, NMatrix World, string Material)> parts, NMatrix viewProj ) {
            if( ModShadersAt != MdlMaterials.Version ) {
                foreach( var old in ModShaders.Values ) old?.Dispose();
                ModShaders.Clear();
                ModShadersAt = MdlMaterials.Version;
            }
            if( OverTexture == null || OverTexture.Description.Width != Width || OverTexture.Description.Height != Height ) {
                OverSrv?.Dispose(); OverView?.Dispose(); OverTexture?.Dispose();
                OverTexture = new Texture2D( Device, HdrTexture.Description );
                OverView = new RenderTargetView( Device, OverTexture );
                OverSrv = new ShaderResourceView( Device, OverTexture );
            }
            var camera = new float[59 * 4];
            for( var r = 0; r < 4; r++ ) for( var c = 0; c < 4; c++ ) camera[( 22 + r ) * 4 + c] = viewProj[c, r];
            Ctx.UpdateSubresource( camera, ShaderCamera );
            var common = new float[20];
            common[0] = common[1] = Seconds ?? Environment.TickCount64 % 3600000 / 1000f;
            Ctx.UpdateSubresource( common, ShaderCommon );

            Ctx.OutputMerger.SetRenderTargets( DepthView, OverView );
            Ctx.ClearRenderTargetView( OverView, new SharpDX.Mathematics.Interop.RawColor4( 0, 0, 0, 0 ) );
            Ctx.OutputMerger.SetBlendState( Premultiplied );
            Ctx.OutputMerger.SetDepthStencilState( DepthRead );
            Ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            foreach( var (part, bones, world, material) in parts ) {
                if( !ModShaders.TryGetValue( material, out var shader ) ) {
                    var (mtrl, package) = MdlMaterials.WithPackage( material );
                    ModShaders[material] = shader = mtrl == null ? null : ModShader.Load( Device, mtrl, package );
                }
                if( shader == null || shader.Problem.Length > 0 || part.Vertices.Count == 0 || part.Bones.Length == 0 ) continue;
                // The images of the three axes, then the place: how the game keeps a joint
                var joints = new float[part.Bones.Length * 12];
                for( var i = 0; i < part.Bones.Length; i++ ) {
                    var m = ( part.Bones[i] < bones.Length ? bones[part.Bones[i]] : NMatrix.Identity ) * world;
                    for( var r = 0; r < 4; r++ ) for( var c = 0; c < 3; c++ ) joints[i * 12 + r * 3 + c] = m[r, c];
                }
                using var jointBuffer = Buffer.Create( Device, joints, new BufferDescription( joints.Length * 4, ResourceUsage.Default, BindFlags.ShaderResource, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 48 ) );
                using var jointView = new ShaderResourceView( Device, jointBuffer );
                if( !ShaderMeshes.TryGetValue( part, out var vertices ) ) {
                    if( ShaderMeshes.Count >= 24 ) { foreach( var old in ShaderMeshes.Values ) old.Dispose(); ShaderMeshes.Clear(); }
                    ShaderMeshes[part] = vertices = Buffer.Create( Device, BindFlags.VertexBuffer, part.Vertices.ToArray() );
                }
                shader.Draw( Ctx, vertices, part.Vertices.Count, jointView, ShaderCamera, ShaderCommon, Samplers[0], path => path == null ? WhiteSrv( "" ) : TextureSrv( path ) );
            }

            Ctx.CopyResource( HdrTexture, BehindTexture );
            Ctx.OutputMerger.SetRenderTargets( HdrView );
            Ctx.OutputMerger.SetBlendState( Opaque );
            Ctx.InputAssembler.InputLayout = null;
            Ctx.VertexShader.Set( ResolveVs );
            Ctx.PixelShader.Set( OverPs );
            Ctx.PixelShader.SetShaderResource( 0, BehindSrv );
            Ctx.PixelShader.SetShaderResource( 1, OverSrv );
            Ctx.Draw( 3, 0 );
            Ctx.PixelShader.SetShaderResource( 0, null );
            Ctx.PixelShader.SetShaderResource( 1, null );
            Ctx.OutputMerger.SetRenderTargets( DepthView, HdrView );
            Ctx.VertexShader.SetConstantBuffer( 0, ConstantBuffer );
            Ctx.PixelShader.SetConstantBuffer( 0, ConstantBuffer );
        }
        private readonly Dictionary<ShaderPart, Buffer> ShaderMeshes = [];
        /// <summary>Why a mod's shader cannot be shown, for those that cannot.</summary>
        public IEnumerable<string> ShaderProblems => ModShaders.Where( s => s.Value?.Problem.Length > 0 ).Select( s => $"{System.IO.Path.GetFileName( s.Key )}: {s.Value.Problem}" );

        /// <summary>The AVFX-embedded mesh: position, UV1 and vertex colour, scaled/rotated/translated by the particle.</summary>
        private void AddModel( ParticleState p, List<AvfxFormat.AvfxModel> models, NVector3 eye ) {
            if( p.ModelIndex < 0 || p.ModelIndex >= models.Count ) return;
            var model = models[p.ModelIndex];
            var vertices = model.Vertexes.Vertexes;
            var indexes = model.Indexes.Indexes;
            if( vertices.Count == 0 || indexes.Count == 0 ) return;

            // Morphing: every vertex on its way to the same vertex of the next shape
            var shape = p.MorphIndex >= 0 && p.MorphIndex < models.Count && p.MorphBy > 0 ? models[p.MorphIndex].Vertexes.Vertexes : null;
            if( shape?.Count != vertices.Count ) shape = null;
            var by = p.MorphBy;

            var world = p.World;
            var tint = p.Color;
            var special = p.Special;
            var doFresnel = p.Fresnel != FresnelType.None && !special;
            var on0 = p.Layers[0].On;
            var on1 = p.Layers[1].On;
            var on2 = p.Layers[2].On;
            var on3 = p.Layers[3].On;
            var on4 = p.Distortion.On;
            var uvSets = p.UvSets;
            var uvIdx = p.UvIndex;
            var distortPower = p.DistortPower;
            const float inv255 = 1f / 255f;

            // Each vertex once (they are shared by several triangles), then the triangles take them by index
            if( ModelScratch.Length < vertices.Count ) ModelScratch = new Vertex[vertices.Count * 2];
            for( var i = 0; i < vertices.Count; i++ ) {
                var v = vertices[i];
                var place = new NVector3( v.Position.X, v.Position.Y, v.Position.Z );
                var outward = new NVector3( v.Normal[0], v.Normal[1], v.Normal[2] );
                var along = new NVector3( v.Tangent[0], v.Tangent[1], v.Tangent[2] );
                if( shape != null ) {
                    var to = shape[i];
                    place = NVector3.Lerp( place, new NVector3( to.Position.X, to.Position.Y, to.Position.Z ), by );
                    outward = NVector3.Lerp( outward, new NVector3( to.Normal[0], to.Normal[1], to.Normal[2] ), by );
                    along = NVector3.Lerp( along, new NVector3( to.Tangent[0], to.Tangent[1], to.Tangent[2] ), by );
                }
                var position = NVector3.Transform( place, world );
                var color = new NVector4( v.Color[0] * inv255, v.Color[1] * inv255, v.Color[2] * inv255, v.Color[3] * inv255 );
                if( doFresnel ) {
                    var normal = NVector3.TransformNormal( outward, world );
                    var axis = p.Fresnel == FresnelType.Camera ? eye - position : p.FresnelAxis;
                    var facing = MathF.Abs( NVector3.Dot( normal, axis ) ) / MathF.Max( 1e-6f, normal.Length() * axis.Length() );
                    color *= NVector4.Lerp( p.ColorBegin, p.ColorEnd, MathF.Pow( MathF.Max( facing, 1e-5f ), p.FresnelPower ) );
                }
                var uvs = new Uvs { Power = distortPower };
                if( on0 ) uvs.A = uvSets[0].Apply( uvIdx[0] switch { 0 => v.Uv1, 1 => v.Uv2, 2 => v.Uv3, _ => v.Uv4 } );
                if( on1 ) uvs.B = uvSets[1].Apply( uvIdx[1] switch { 0 => v.Uv1, 1 => v.Uv2, 2 => v.Uv3, _ => v.Uv4 } );
                if( on2 ) uvs.C = uvSets[2].Apply( uvIdx[2] switch { 0 => v.Uv1, 1 => v.Uv2, 2 => v.Uv3, _ => v.Uv4 } );
                if( on3 ) uvs.D = uvSets[3].Apply( uvIdx[3] switch { 0 => v.Uv1, 1 => v.Uv2, 2 => v.Uv3, _ => v.Uv4 } );
                if( on4 ) uvs.Distortion = uvSets[4].Apply( uvIdx[4] switch { 0 => v.Uv1, 1 => v.Uv2, 2 => v.Uv3, _ => v.Uv4 } );
                var vertex = new Vertex( position, uvs, tint * color );
                if( special ) {
                    vertex.Normal = NVector3.TransformNormal( outward, world );
                    vertex.Tangent = NVector3.TransformNormal( along, world );
                    vertex.NormalUv = uvSets[5].Apply( uvIdx[5] switch { 0 => v.Uv1, 1 => v.Uv2, 2 => v.Uv3, _ => v.Uv4 } );
                }
                ModelScratch[i] = vertex;
            }
            Vertices.EnsureCapacity( Vertices.Count + indexes.Count * 3 );
            for( var i = 0; i < indexes.Count; i++ ) {
                var tri = indexes[i];
                if( tri.I1 >= vertices.Count || tri.I2 >= vertices.Count || tri.I3 >= vertices.Count ) continue;
                Vertices.Add( ModelScratch[tri.I1] ); Vertices.Add( ModelScratch[tri.I2] ); Vertices.Add( ModelScratch[tri.I3] );
            }
        }

        private Vertex[] ModelScratch = [];

        private readonly Dictionary<CharacterModel, Buffer> Meshes = [];

        /// <summary>Static vertex buffer of a character model in its bind pose, with up to eight bones per vertex.</summary>
        private unsafe Buffer MeshBuffer( CharacterModel model ) {
            if( Meshes.TryGetValue( model, out var known ) ) return known;
            if( Meshes.Count >= 12 ) { // a change of character or skill leaves old ones behind
                foreach( var mesh in Meshes.Values ) mesh.Dispose();
                Meshes.Clear();
            }
            var vertices = new SkinVertex[model.Triangles.Count];
            for( var i = 0; i < vertices.Length; i++ ) {
                ref var v = ref vertices[i];
                (v.Position, v.Normal) = model.Triangles[i];
                if( i < model.Uvs.Count ) v.Uv = model.Uvs[i];
                var skin = i < model.Skin.Count && model.Skin[i].Length > 0 ? model.Skin[i] : [(0, 1f)];
                var total = 0f;
                foreach( var (_, weight) in skin ) total += weight;
                for( var k = 0; k < Math.Min( 8, skin.Length ); k++ ) {
                    v.Bones[k] = ( ushort )skin[k].Bone;
                    v.Weights[k] = ( byte )MathF.Round( skin[k].Weight / total * 255 );
                }
            }
            return Meshes[model] = Buffer.Create( Device, BindFlags.VertexBuffer, vertices );
        }

        private void UploadBones( NMatrix[] bones ) {
            if( BoneBuffer == null || BoneBuffer.Description.SizeInBytes < bones.Length * 64 ) {
                BoneView?.Dispose();
                BoneBuffer?.Dispose();
                BoneBuffer = new Buffer( Device, Math.Max( 256, bones.Length ) * 64, ResourceUsage.Dynamic, BindFlags.ShaderResource, CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, 64 );
                BoneView = new ShaderResourceView( Device, BoneBuffer );
            }
            var box = Ctx.MapSubresource( BoneBuffer, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None );
            Utilities.Write( box.DataPointer, bones, 0, bones.Length );
            Ctx.UnmapSubresource( BoneBuffer, 0 );
        }

        private void Draw( NMatrix viewProj, PrimitiveTopology topology, BlendState blend, DepthStencilState depth, NVector4 flags = default, TextureLayer[] layers = null, NVector4 distorted = default, float soft = 0, ParticleState special = null, NVector3 eye = default ) {
            if( Vertices.Count == 0 ) return;
            EnsureVertexBuffer( Vertices.Count );
            var box = Ctx.MapSubresource( VertexBuffer, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None );
            var span = CollectionsMarshal.AsSpan( Vertices );
            unsafe {
                fixed( Vertex* src = span ) {
                    System.Buffer.MemoryCopy( src, ( void* )box.DataPointer, VertexCapacity * sizeof( Vertex ), span.Length * sizeof( Vertex ) );
                }
            }
            Ctx.UnmapSubresource( VertexBuffer, 0 );

            var constants = new Constants { ViewProjection = viewProj, Flags = flags, Distorted = distorted, Soft = new( soft, Width, Height, 0 ) };
            if( soft > 0 || special != null ) NMatrix.Invert( viewProj, out constants.Unproject );
            constants.Surface.Z = -1;
            constants.Bias.X = DepthPerMetre;
            if( special is { } p ) {
                float By( int i ) => p.UvSets[i].ByPixel ? 1 : 0;
                NVector4 Move( int i ) => new( p.UvSets[i].Scale, p.UvSets[i].Scroll.X, p.UvSets[i].Scroll.Y );
                NVector4 Turn( int i ) => new( MathF.Cos( p.UvSets[i].Rotation ), MathF.Sin( p.UvSets[i].Rotation ), 0, 0 );
                (constants.Pixel1, constants.Pixel2) = (new( By( 0 ), By( 1 ), By( 2 ), By( 3 ) ), new( By( 4 ), By( 5 ), 0, 0 ));
                (constants.Move1, constants.Move2, constants.Move3, constants.Move4, constants.Move5, constants.Move6) = (Move( 0 ), Move( 1 ), Move( 2 ), Move( 3 ), Move( 4 ), Move( 5 ));
                (constants.Turn1, constants.Turn2, constants.Turn3, constants.Turn4, constants.Turn5, constants.Turn6) = (Turn( 0 ), Turn( 1 ), Turn( 2 ), Turn( 3 ), Turn( 4 ), Turn( 5 ));
                constants.Surface = new( p.Normal.On ? p.NormalPower : 0, p.ReflectionRate, p.Reflection.On ? p.Reflection.Color : -1, p.PaletteOffset );
                constants.Eye = new( eye, p.Palette.On ? 1 : 0 );
                constants.FresnelOn.Y = p.Lit;
                if( p.Kind == ParticleType.Model && p.Fresnel != FresnelType.None ) {
                    constants.FresnelOn.X = p.Fresnel == FresnelType.Camera ? 1 : 2;
                    constants.Fresnel = new( p.FresnelAxis, p.FresnelPower );
                    (constants.FresnelBegin, constants.FresnelEnd) = (p.ColorBegin, p.ColorEnd);
                }
            }
            if( layers != null ) {
                static NVector4 Pack( TextureLayer l ) => new( l.On ? l.ScreenCopy ? 2 : 1 : 0, l.Color, l.Alpha, l.ColorToAlpha ? 1 : 0 );
                (constants.Layer1, constants.Layer2, constants.Layer3, constants.Layer4) = (Pack( layers[0] ), Pack( layers[1] ), Pack( layers[2] ), Pack( layers[3] ));
            }
            Ctx.UpdateSubresource( ref constants, ConstantBuffer );
            Ctx.InputAssembler.PrimitiveTopology = topology;
            Ctx.InputAssembler.SetVertexBuffers( 0, new VertexBufferBinding( VertexBuffer, Utilities.SizeOf<Vertex>(), 0 ) );
            Ctx.OutputMerger.SetBlendState( blend );
            Ctx.OutputMerger.SetDepthStencilState( depth );
            Ctx.Draw( Vertices.Count, 0 );
        }

        private void EnsureVertexBuffer( int count ) {
            if( VertexBuffer != null && count <= VertexCapacity ) return;
            VertexBuffer?.Dispose();
            VertexCapacity = Math.Max( count, Math.Max( 4096, VertexCapacity * 2 ) );
            VertexBuffer = new Buffer( Device, VertexCapacity * Utilities.SizeOf<Vertex>(), ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0 );
        }

        // ===== Textures (decoded and uploaded by upstream's TextureManager) =====

        private static readonly MethodInfo GetPreviewMethod = typeof( TextureDrawable ).GetMethod( "GetPreview", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public );

        /// <summary>Textures that are nowhere to be found; their layers show white.</summary>
        public readonly HashSet<string> Missing = [];
        private ShaderResourceView White;

        private ShaderResourceView WhiteSrv( string path ) {
            Missing.Add( path.Trim( '\0' ) );
            if( White == null ) {
                using var pixel = DataStream.Create( new[] { 0xFFFFFFFFu }, true, false );
                using var texture = new Texture2D( Device, new Texture2DDescription {
                    Width = 1, Height = 1, MipLevels = 1, ArraySize = 1, Format = Format.R8G8B8A8_UNorm, SampleDescription = new SampleDescription( 1, 0 ), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, new DataRectangle( pixel.DataPointer, 4 ) );
                White = new ShaderResourceView( Device, texture );
            }
            return White;
        }

        private ShaderResourceView TextureSrv( string path ) {
            try {
                var drawable = Plugin.TextureManager?.GetTexture( path );
                if( drawable is TextureMissing ) return WhiteSrv( path );
                var preview = drawable as TexturePreview ?? GetPreviewMethod?.Invoke( drawable, null ) as TexturePreview;
                if( preview?.Wrap is Host.D3DTextureWrap d3d ) return d3d.ResourceView;
                return preview?.Wrap?.Handle.Handle is { } handle && handle != 0 ? new ShaderResourceView( ( nint )handle ) : null;
            }
            catch( Exception ) {
                return null;
            }
        }

        private nint TextureView( string path ) => TextureSrv( path )?.NativePointer ?? 0;

        public void Dispose() {
            DisposeMarks();
            foreach( var blend in Blends.Values.Distinct() ) blend.Dispose();
            Opaque.Dispose();
            foreach( var shader in ModShaders.Values ) shader?.Dispose();
            foreach( var mesh in ShaderMeshes.Values ) mesh.Dispose();
            OverPs.Dispose(); Premultiplied.Dispose(); ShaderCamera.Dispose(); ShaderCommon.Dispose(); OverSrv?.Dispose(); OverView?.Dispose(); OverTexture?.Dispose();
            White?.Dispose();
            DepthReadWrite.Dispose(); DepthRead.Dispose(); DepthOff.Dispose();
            Raster.Dispose(); FrontOnly.Dispose(); BackOnly.Dispose(); foreach( var sampler in Samplers ) sampler.Dispose(); ResolveVs.Dispose(); ResolvePs.Dispose(); BeforePs.Dispose(); CharacterVs.Dispose(); CharacterPs.Dispose(); CharacterLayout.Dispose(); BoneView?.Dispose(); BoneBuffer?.Dispose(); foreach( var mesh in Meshes.Values ) mesh.Dispose(); ConstantBuffer.Dispose(); LightBuffer.Dispose(); BlurBuffer.Dispose(); LookBuffer.Dispose(); VertexBuffer?.Dispose();
            DepthSrv?.Dispose(); DepthReadView?.Dispose(); BehindSrv?.Dispose(); BehindTexture?.Dispose(); Cubes.Dispose();
            Layout.Dispose(); Vs.Dispose(); Ps.Dispose();
            HdrSrv?.Dispose(); HdrView?.Dispose(); HdrTexture?.Dispose(); ColorSrv?.Dispose(); ColorView?.Dispose(); ColorTexture?.Dispose(); DepthView?.Dispose(); DepthTexture?.Dispose();
        }
    }
}
