using Dalamud.Bindings.ImGui;
using System.Collections.Generic;
using System.Linq;
using VfxEditor.Data.Command;
using VfxEditor.Formats.MtrlFormat.Data.Table;
using VfxEditor.Formats.MtrlFormat.Shader;
using VfxEditor.Formats.MtrlFormat.Texture;
using VfxEditor.Formats.ShpkFormat;
using VfxEditor.Parsing;
using VfxEditor.Parsing.Int;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Formats.MtrlFormat {
    /// <summary>standalone: what <see cref="MaterialSettings"/> and the material page work on.</summary>
    public partial class MtrlFile {
        public List<MtrlTexture> TextureList => Textures;
        public List<MtrlKey> KeyList => Keys;
        public List<MtrlMaterialParameter> ConstantList => MaterialParameters;
        public List<MtrlSampler> SamplerList => Samplers;
        public ParsedFlag<ShaderFlagOptions> OptionFlags => ShaderOptions;
        public ParsedUIntHex OtherFlags => ShaderFlags;
        public MtrlTableBase ColourTable => Table;

        /// <summary>The shader flags as the file has them.</summary>
        public uint AllFlags => Masked( ShaderFlags.Value ) | ( uint )ShaderOptions.Value;

        /// <summary>How many rows of colours it has: 32, 16 in older ones, or none.</summary>
        public int ColourRows => !ColorTableEnabled ? 0 : Table switch { MtrlTable => 32, MtrlTableLegacy => 16, _ => 0 };

        /// <summary>The shader package it names, or null when there is none to read.</summary>
        public ShpkFile Package() {
            if( ShaderFileState == ShpkFileState.Unloaded ) UpdateShaderFile();
            return ShaderFile;
        }

        /// <summary>Where a shader package of this name is read from: one being edited, one of a mod, or the game's.</summary>
        public static (string Path, ShpkFileState State) PackagePath( string shader ) {
            var path = $"shader/sm5/shpk/{shader}";
            if( Plugin.ShpkManager?.GetReplacePath( path, out var replaced ) == true ) return (replaced, ShpkFileState.Replaced);
            if( Plugin.PenumbraIpc?.PenumbraFileExists( path, out var penumbra ) == true ) return (penumbra, ShpkFileState.Penumbra);
            if( EffectMod.Resolve( path ) is { } modded ) return (modded, ShpkFileState.Replaced);
            return Dalamud.GameFileExists( path ) ? (path, ShpkFileState.None) : ("", ShpkFileState.Missing);
        }

        /// <summary>What the shader package takes, or null when it is not there to read.</summary>
        public ShaderFacts Facts() => ShaderFacts.Of( Package() );

        public void DrawTable() => Table?.Draw();
        public void DrawFlags() {
            ShaderFlags.Draw();
            ShaderOptions.Draw();
            using var edited = new Edited();
            Flags.Draw();
            if( edited.IsEdited && ColorTableEnabled && Table == null ) Table = new MtrlTable( this );
        }
        public void DrawUvSets() => UvSetView.Draw();
        public void DrawColourSets() => ColorSetView.Draw();
        public void DrawTextures() {
            TextureView.Draw();
            ShowTexture( TextureView.GetSelected()?.Path.Value );
        }

        /// <summary>The texture being looked at in the editor, for the preview to mark what uses it; null when none is.</summary>
        public string ShownTexture => ImGui.GetFrameCount() - TextureShown.Frame <= 1 ? TextureShown.Path : null;
        private (string Path, int Frame) TextureShown = (null, -10);

        /// <summary>Called in every frame the texture is being looked at.</summary>
        public void ShowTexture( string path ) => TextureShown = (path, ImGui.GetFrameCount());
    }
}
