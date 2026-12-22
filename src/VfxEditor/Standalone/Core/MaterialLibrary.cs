using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// The user's own material presets, kept in <see cref="PresetLibrary"/> with all of the user's others; that also renames, deletes and
    /// shares them. The built-in ones are in <see cref="MaterialSurvey"/>.
    /// </summary>
    public static class MaterialLibrary {
        public const string Kind = "material";
        private const string Main = "material.json";

        private static (string Root, long Time, List<MaterialPreset> Presets) Read;

        /// <summary>To see at once what was just changed in the library.</summary>
        public static void Refresh() => Read = default;

        /// <summary>The user's own. Read again after a second, so that a page can ask every frame.</summary>
        public static List<MaterialPreset> Mine() {
            if( Read.Presets != null && Read.Root == PresetLibrary.Root && Environment.TickCount64 - Read.Time < 1000 ) return Read.Presets;
            var found = new List<MaterialPreset>();
            foreach( var kept in PresetLibrary.List( Kind ) ) {
                try {
                    var preset = MaterialPreset.FromJson( JsonNode.Parse( Encoding.UTF8.GetString( kept.ReadMain() ) ) );
                    (preset.Id, preset.Name) = (kept.Id, kept.Name);
                    found.Add( preset );
                }
                catch( Exception e ) { Dalamud.Log( $"Material preset {kept.Name} cannot be read: {e.Message}" ); }
            }
            Read = (PresetLibrary.Root, Environment.TickCount64, found);
            return found;
        }

        /// <summary>Keeps a preset under its name.</summary>
        /// <param name="replace">Whether it takes the place of one with the same name.</param>
        public static MaterialPreset Save( MaterialPreset preset, bool replace = false ) {
            preset.Name = preset.Name.Trim();
            var same = PresetLibrary.List( Kind ).Where( p => p.Name.Equals( preset.Name, StringComparison.OrdinalIgnoreCase ) ).ToList();
            if( same.Count > 0 && !replace ) throw new ArgumentException( $"已经有叫“{preset.Name}”的预设，要覆盖它请加 replace / there is a preset with this name; use replace to write over it" );
            var data = JsonSerializer.SerializeToUtf8Bytes( preset.ToJson(), new JsonSerializerOptions { WriteIndented = true } );
            var kept = PresetLibrary.Add( Kind, preset.Name, same.FirstOrDefault()?.Category ?? "", same.FirstOrDefault()?.Description ?? "", Main, data, info: new JsonObject { ["shader"] = preset.Shader, ["source"] = preset.Source } );
            // The old ones go once the new one is there; until then it has a number behind its name
            foreach( var old in same ) PresetLibrary.Delete( old );
            if( same.Count > 0 ) PresetLibrary.Update( kept, name: preset.Name );
            preset.Id = kept.Id;
            Refresh();
            return preset;
        }

        /// <summary>By id or name, the built-in ones as well.</summary>
        public static MaterialPreset Find( string which ) {
            bool Is( MaterialPreset p ) => p.Id.Equals( which, StringComparison.OrdinalIgnoreCase ) || p.Name.Split( '¦' ).Contains( which, StringComparer.OrdinalIgnoreCase );
            if( string.IsNullOrWhiteSpace( which ) ) throw new ArgumentException( "要写预设的 id 或名称 / give a preset's id or name" );
            return Mine().Find( Is ) ?? MaterialSurvey.Current.Presets.Find( Is ) ?? throw new ArgumentException(
                MaterialSurvey.Kinds.Any( k => k.Id.Equals( which, StringComparison.OrdinalIgnoreCase ) || k.Name.Split( '¦' ).Contains( which, StringComparer.OrdinalIgnoreCase ) )
                    ? $"“{which}”的数值还没有从游戏里统计出来：在装了 FF14 的电脑上运行 vfx material survey / this preset has no values yet: run vfx material survey on a computer with the game"
                    : $"没有这个预设 / no such preset: {which}" );
        }
    }
}
