using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Read-only view of a Penumbra mod: a .pmp archive or an unpacked mod folder. Lists every game path the mod
    /// replaces (default files and every group option) and reads the replacement bytes.
    /// Handles both layouts: everything in meta.json (newer TexTools-made packs) or default_mod.json + group_*.json.
    /// </summary>
    public sealed class ModPackage : IDisposable {
        /// <summary>Default: part of the mod as it is first installed (default files and each group's preselected options).</summary>
        public sealed record Entry( string GamePath, string FilePath, string Option, bool Default );

        public string Source { get; }
        public string Name { get; private set; } = "";
        public IReadOnlyList<Entry> Entries => entries;

        private readonly List<Entry> entries = [];
        /// <summary>Changes to the game's tables that are on as the mod is first installed.</summary>
        public readonly List<JObject> Manipulations = [];
        private void AddSettings( JToken list ) { if( list is JArray all ) Manipulations.AddRange( all.OfType<JObject>() ); }
        private readonly ZipArchive Zip;
        private readonly string Folder;

        private ModPackage( string source, ZipArchive zip, string folder ) {
            Source = source;
            Zip = zip;
            Folder = folder;
        }

        public static ModPackage Open( string path ) {
            ModPackage mod;
            if( Directory.Exists( path ) ) mod = new ModPackage( path, null, path );
            else if( File.Exists( path ) ) mod = new ModPackage( path, ZipFile.OpenRead( path ), null );
            else throw new FileNotFoundException( "Mod not found / 找不到模组", path );
            mod.ReadManifest();
            return mod;
        }

        private string ReadText( string relative ) {
            var bytes = TryRead( relative );
            return bytes == null ? null : System.Text.Encoding.UTF8.GetString( bytes ).TrimStart( '﻿' );
        }

        private IEnumerable<string> ListJson() => Zip != null
            ? Zip.Entries.Where( e => e.FullName.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) && !e.FullName.Contains( '/' ) ).Select( e => e.FullName )
            : Directory.GetFiles( Folder, "*.json" ).Select( Path.GetFileName );

        /// <summary>A group of options: which are on, one bit each. A single one can have only one on.</summary>
        public sealed record Choice( string Group, bool Multi, IReadOnlyList<string> Options, ulong On );
        public IReadOnlyList<Choice> Choices => choices;
        private readonly List<Choice> choices = [];
        private readonly Dictionary<string, ulong> picked = [];

        /// <summary>Turns options on or off as the mod manager would; the files on by default follow.</summary>
        public void Choose( string group, ulong on ) {
            picked[group] = on;
            entries.Clear(); choices.Clear(); Manipulations.Clear();
            ReadManifest();
        }

        private void ReadManifest() {
            var meta = ReadText( "meta.json" );
            if( meta != null ) {
                var json = JObject.Parse( meta );
                Name = json["Name"]?.ToString() ?? "";
                if( json["DefaultData"] is JObject def ) {
                    AddFiles( def["Files"], "default", true );
                    AddSettings( def["Manipulations"] );
                }
                if( json["Groups"] is JArray groups ) foreach( var group in groups ) AddGroup( group );
            }
            var defaultMod = ReadText( "default_mod.json" );
            if( defaultMod != null ) {
                var json = JObject.Parse( defaultMod );
                AddFiles( json["Files"], "default", true );
                AddSettings( json["Manipulations"] );
            }
            foreach( var name in ListJson().Where( n => n.StartsWith( "group_", StringComparison.OrdinalIgnoreCase ) ) ) {
                var text = ReadText( name );
                if( text != null ) AddGroup( JObject.Parse( text ) );
            }
        }

        private void AddGroup( JToken group ) {
            var groupName = group["Name"]?.ToString() ?? "group";
            if( group["Options"] is not JArray options ) return;
            // Single groups store the chosen index, multi groups a bit mask.
            var settings = ( ulong? )group["DefaultSettings"] ?? 0;
            var multi = string.Equals( group["Type"]?.ToString(), "Multi", StringComparison.OrdinalIgnoreCase );
            var on = picked.TryGetValue( groupName, out var mine ) ? mine : multi ? settings : settings < 64 ? 1ul << ( int )settings : 0;
            choices.Add( new( groupName, multi, [.. options.Select( o => o["Name"]?.ToString() ?? "" )], on ) );
            for( var i = 0; i < options.Count; i++ ) {
                var chosen = i < 64 && ( on & ( 1ul << i ) ) != 0;
                AddFiles( options[i]["Files"], $"{groupName} / {options[i]["Name"]}", chosen );
                if( chosen ) AddSettings( options[i]["Manipulations"] );
            }
        }

        private void AddFiles( JToken files, string option, bool chosen ) {
            if( files is not JObject map ) return;
            foreach( var (gamePath, file) in map ) {
                if( file == null ) continue;
                entries.Add( new Entry( gamePath.Replace( '\\', '/' ).ToLowerInvariant(), file.ToString().Replace( '\\', '/' ), option, chosen ) );
            }
        }

        /// <summary>The entry a game path resolves to: the preselected option's file if there is one, else the first offered.</summary>
        public Entry Find( string gamePath ) {
            if( string.IsNullOrEmpty( gamePath ) ) return null;
            var clean = gamePath.Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();
            var matches = entries.Where( e => e.GamePath == clean ).ToList();
            return matches.FirstOrDefault( e => e.Default ) ?? matches.FirstOrDefault();
        }

        public bool IsArchive => Zip != null;

        /// <summary>What may be edited when this is a SlotFX mod; null for any other.</summary>
        public SlotFxMod Slot => ( slot ??= new( () => SlotFxMod.Of( Source ) ) ).Value;
        private Lazy<SlotFxMod> slot;

        private byte[] TryRead( string relative ) {
            relative = relative.Replace( '\\', '/' );
            if( Zip != null ) {
                var entry = Zip.GetEntry( relative ) ?? Zip.Entries.FirstOrDefault( e => e.FullName.Equals( relative, StringComparison.OrdinalIgnoreCase ) );
                if( entry == null ) return null;
                using var stream = entry.Open();
                using var ms = new MemoryStream();
                stream.CopyTo( ms );
                return ms.ToArray();
            }
            var full = Path.Combine( Folder, relative );
            return File.Exists( full ) ? File.ReadAllBytes( full ) : null;
        }

        public byte[] Read( Entry entry ) => TryRead( entry.FilePath ) ?? throw new FileNotFoundException( $"{entry.FilePath} is listed but missing in the mod / 模组中缺少该文件" );

        public void Dispose() => Zip?.Dispose();
    }
}
