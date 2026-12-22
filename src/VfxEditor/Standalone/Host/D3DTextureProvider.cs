using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Hexa.NET.ImGui;
using Lumina.Data.Files;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using TeximpNet;
using Device = SharpDX.Direct3D11.Device;

namespace VfxEditor.Standalone.Host;

/// <summary>A D3D11 texture + shader resource view usable as an ImGui texture id.</summary>
public sealed class D3DTextureWrap : IDalamudTextureWrap {
    private Texture2D Texture;
    private ShaderResourceView View;
    public int Width { get; }
    public int Height { get; }
    public ImTextureID Handle => new( View?.NativePointer ?? 0 );
    public ShaderResourceView ResourceView => View;

    public D3DTextureWrap( Device device, int width, int height, int pitch, Format format, ReadOnlySpan<byte> data ) {
        Width = width;
        Height = height;
        // Smaller copies for far away, as the game's files have: without them thin lines flicker.
        var levels = new List<(byte[] Data, int Pitch)> { (data[..( pitch * height )].ToArray(), pitch) };
        if( pitch == width * 4 && format is Format.R8G8B8A8_UNorm or Format.B8G8R8A8_UNorm )
            for( int w = width, h = height; w > 1 || h > 1; w = Math.Max( 1, w / 2 ), h = Math.Max( 1, h / 2 ) ) levels.Add( (Half( levels[^1].Data, w, h ), Math.Max( 1, w / 2 ) * 4) );
        var pins = levels.Select( l => GCHandle.Alloc( l.Data, GCHandleType.Pinned ) ).ToList();
        try {
            Texture = new Texture2D( device, new Texture2DDescription {
                Width = width,
                Height = height,
                MipLevels = levels.Count,
                ArraySize = 1,
                Format = format,
                SampleDescription = new SampleDescription( 1, 0 ),
                Usage = ResourceUsage.Immutable,
                BindFlags = BindFlags.ShaderResource,
            }, [.. levels.Select( ( l, i ) => new SharpDX.DataRectangle( pins[i].AddrOfPinnedObject(), l.Pitch ) )] );
        }
        finally { foreach( var pin in pins ) pin.Free(); }
        View = new ShaderResourceView( device, Texture );
    }

    private static byte[] Half( byte[] from, int width, int height ) {
        int w = Math.Max( 1, width / 2 ), h = Math.Max( 1, height / 2 );
        var to = new byte[w * h * 4];
        for( var y = 0; y < h; y++ ) for( var x = 0; x < w; x++ ) {
            int x0 = Math.Min( x * 2, width - 1 ), x1 = Math.Min( x0 + 1, width - 1 ), y0 = Math.Min( y * 2, height - 1 ), y1 = Math.Min( y0 + 1, height - 1 );
            for( var c = 0; c < 4; c++ ) to[( y * w + x ) * 4 + c] = ( byte )( ( from[( y0 * width + x0 ) * 4 + c] + from[( y0 * width + x1 ) * 4 + c] + from[( y1 * width + x0 ) * 4 + c] + from[( y1 * width + x1 ) * 4 + c] + 2 ) / 4 );
        }
        return to;
    }

    public void Dispose() {
        View?.Dispose();
        Texture?.Dispose();
        View = null;
        Texture = null;
    }
}

public sealed class LoadedSharedTexture( IDalamudTextureWrap wrap ) : ISharedImmediateTexture {
    public IDalamudTextureWrap GetWrapOrEmpty() => wrap;
    public IDalamudTextureWrap GetWrapOrDefault( IDalamudTextureWrap defaultWrap = null ) => wrap ?? defaultWrap;
    public bool TryGetWrap( out IDalamudTextureWrap texture, out Exception exception ) {
        texture = wrap;
        exception = null;
        return wrap != null;
    }
}

/// <summary>Texture service for the desktop host: raw uploads and game icons/textures read through Lumina.</summary>
public sealed class D3DTextureProvider( Device device ) : StandaloneTextureProvider {
    private readonly Dictionary<string, ISharedImmediateTexture> Cache = new( StringComparer.OrdinalIgnoreCase );

    public override IDalamudTextureWrap CreateFromRaw( RawImageSpecification spec, ReadOnlySpan<byte> bytes, string debugName = null ) {
        if( spec.Width <= 0 || spec.Height <= 0 || bytes.Length < spec.Pitch * spec.Height ) return null;
        // Single-channel effect textures (A8) decode to RGB = 0 with the shape in alpha. The game uses them as masks,
        // so upload them as white + alpha; otherwise every glow multiplied by them would render black.
        if( spec.DxgiFormat == 28 && IsAlphaOnly( bytes ) ) {
            var copy = bytes.ToArray();
            for( var i = 0; i < copy.Length; i += 4 ) { copy[i] = 255; copy[i + 1] = 255; copy[i + 2] = 255; }
            return new D3DTextureWrap( device, spec.Width, spec.Height, spec.Pitch, ( Format )spec.DxgiFormat, copy );
        }
        return new D3DTextureWrap( device, spec.Width, spec.Height, spec.Pitch, ( Format )spec.DxgiFormat, bytes );
    }

    private static bool IsAlphaOnly( ReadOnlySpan<byte> rgba ) {
        var anyAlpha = false;
        for( var i = 0; i + 3 < rgba.Length; i += 4 ) {
            if( rgba[i] != 0 || rgba[i + 1] != 0 || rgba[i + 2] != 0 ) return false;
            anyAlpha |= rgba[i + 3] != 0;
        }
        return anyAlpha;
    }

    public override ISharedImmediateTexture GetFromGameIcon( GameIconLookup lookup ) {
        var hd = GetIconPath( lookup with { hiRes = true } );
        if( Dalamud.GameFileExists( hd ) ) return GetFromGame( hd );
        return GetFromGame( GetIconPath( lookup with { hiRes = false } ) );
    }

    public override ISharedImmediateTexture GetFromFile( string path ) {
        if( !string.IsNullOrEmpty( path ) && File.Exists( path ) ) {
            var ext = Path.GetExtension( path ).ToLowerInvariant();
            if( ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" or ".gif" ) {
                return GetFromImageFile( path );
            }
        }
        return GetFromGame( path );
    }

    private ISharedImmediateTexture GetFromImageFile( string path ) {
        var key = $"{path}|{File.GetLastWriteTimeUtc( path ).Ticks}";
        if( Cache.TryGetValue( key, out var cached ) ) return cached;
        IDalamudTextureWrap wrap = null;
        try {
            using var picture = File.OpenRead( path ); // not by its path, which the library reads in the system's code page
            using var surface = TeximpNet.Surface.LoadFromStream( picture );
            if( surface != null ) {
                surface.ConvertTo( ImageConversion.To32Bits );
                surface.FlipVertically();
                int w = surface.Width, h = surface.Height, stride = w * 4;
                var bgra = new byte[stride * h];
                for( var y = 0; y < h; y++ ) {
                    Marshal.Copy( surface.DataPtr + y * surface.Pitch, bgra, y * stride, stride );
                }
                wrap = new D3DTextureWrap( device, w, h, stride, Format.B8G8R8A8_UNorm, bgra );
            }
        }
        catch( Exception e ) {
            Dalamud.Error( e, $"Could not load image preview {path}" );
        }
        var shared = new LoadedSharedTexture( wrap );
        Cache[key] = shared;
        return shared;
    }

    private ISharedImmediateTexture GetFromGame( string path ) {
        if( Cache.TryGetValue( path, out var cached ) ) return cached;
        IDalamudTextureWrap wrap = null;
        try {
            var tex = File.Exists( path ) ? Dalamud.DataManager?.GameData.GetFileFromDisk<TexFile>( path ) : Dalamud.DataManager?.GetFile<TexFile>( path );
            if( tex != null ) {
                var data = tex.ImageData; // B8G8R8A8
                wrap = new D3DTextureWrap( device, tex.Header.Width, tex.Header.Height, tex.Header.Width * 4, Format.B8G8R8A8_UNorm, data );
            }
        }
        catch( Exception e ) {
            Dalamud.Error( e, $"Could not load texture {path}" );
        }
        var shared = new LoadedSharedTexture( wrap );
        Cache[path] = shared;
        return shared;
    }
}
