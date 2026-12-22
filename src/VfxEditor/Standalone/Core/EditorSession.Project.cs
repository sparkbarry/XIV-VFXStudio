using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.FileManager.Interfaces;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Project files (.vfxproj): everything being worked on, to carry on later. A zip with project.json and the edited files.
    /// Files that were not edited are kept as paths only; game files and the open mod are never copied in. See README.
    /// </summary>
    public sealed partial class EditorSession {
        public const string ProjectFormat = "ffxiv-vfx-project";
        private const int ProjectVersion = 1;
        private static readonly JsonSerializerOptions ProjectJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>Whether anything is edited or replaced, and a number that changes with it.</summary>
        public bool HasWork( out int content ) {
            var hash = new HashCode();
            var any = SkillReplace.Loose.Count + SkillReplace.Changes.Count + ModelSwap.Swaps.Count > 0;
            foreach( var (path, data) in SkillReplace.Loose ) {
                hash.Add( path );
                hash.AddBytes( data ); // another picture of the same size is a change too
            }
            foreach( var change in SkillReplace.Changes ) {
                hash.Add( change.Target.Timeline );
                hash.Add( change.Source.Timeline );
                hash.Add( change.What );
            }
            foreach( var swap in ModelSwap.Swaps ) {
                hash.Add( swap.Target );
                hash.Add( swap.SourceName );
                foreach( var (path, (file, time)) in swap.Local ) hash.Add( (path, file, time) );
                hash.Add( swap.Import?.ToString() );
            }
            lock( Lock ) {
                Follow();
                foreach( var doc in Documents.Values.Where( d => !d.Private ) ) {
                    var data = doc.File.ToBytes();
                    any |= !data.AsSpan().SequenceEqual( doc.OriginalBytes );
                    hash.AddBytes( data );
                }
            }
            content = hash.ToHashCode();
            return any;
        }

        private static string OwnPath( string source ) {
            var name = Path.GetFileName( source ).ToLowerInvariant().Replace( ' ', '_' );
            return $"vfx/custom/{Path.GetFileNameWithoutExtension( name )}/{name}";
        }

        private byte[] PackProject() {
            using var stream = new MemoryStream();
            using( var zip = new ZipArchive( stream, ZipArchiveMode.Create, true ) ) {
                var stored = new Dictionary<string, string>(); // content hash -> entry, so nothing is kept twice
                string Store( string name, byte[] data ) {
                    var hash = Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( data ) )[..16];
                    if( stored.TryGetValue( hash, out var entry ) ) return entry;
                    entry = $"files/{hash}/{Path.GetFileName( name )}";
                    using var output = zip.CreateEntry( entry, CompressionLevel.Fastest ).Open();
                    output.Write( data );
                    return stored[hash] = entry;
                }

                var documents = new JsonArray();
                foreach( var doc in Documents.Values.Where( d => !d.Private ) ) {
                    var data = doc.File.ToBytes();
                    var edited = !data.AsSpan().SequenceEqual( doc.OriginalBytes );
                    var entry = doc.Origin == "local" ? EffectMod.EntryOf( doc.SourcePath )
                        : doc.Origin == "mod" && SkillReplace.Resolve( doc.SourcePath ) == null ? EffectMod.Current?.Find( doc.SourcePath ) : null;
                    var names = ( doc.File as IRenamableFile )?.GetRenamingMap();
                    documents.Add( new JsonObject {
                        ["source"] = doc.SourcePath,
                        // What an export puts it in place of. Files that replace nothing yet get a path of their own.
                        ["target"] = !string.IsNullOrEmpty( doc.Target ) ? doc.Target : entry?.GamePath ?? ( doc.Origin == "local" ? OwnPath( doc.SourcePath ) : doc.SourcePath ),
                        ["modFile"] = entry?.FilePath,
                        ["file"] = edited ? Store( doc.SourcePath, data ) : null,
                        ["names"] = names is { Count: > 0 } ? new JsonObject( names.Select( n => new KeyValuePair<string, JsonNode>( n.Key, n.Value ) ) ) : null,
                        ["layout"] = Host?.Layout( doc.File )?.DeepClone(),
                    } );
                }

                JsonObject Files( IEnumerable<KeyValuePair<string, byte[]>> files ) => new( files.Select( f => new KeyValuePair<string, JsonNode>( f.Key, Store( f.Key, f.Value ) ) ) );
                static JsonObject Skill( SkillCatalog.Skill s ) => new() { ["id"] = s.Id, ["name"] = s.Name, ["job"] = s.Job, ["pvp"] = s.Pvp, ["timeline"] = s.Timeline, ["hit"] = s.Hit };
                var loose = ReplacedTextures();
                var newer = documents.Where( d => d["file"] != null ).Select( d => d["target"]!.ToString() ).ToHashSet();
                foreach( var (path, data) in SkillReplace.Loose.Where( f => !newer.Contains( f.Key ) ) ) loose.TryAdd( path, data );
                var project = new JsonObject {
                    ["format"] = ProjectFormat,
                    ["version"] = ProjectVersion,
                    ["saved"] = DateTime.UtcNow.ToString( "O" ),
                    ["gameVersion"] = Dalamud.DataManager == null ? null : GameLocator.GameVersion( Dalamud.DataManager.GamePath ),
                    ["mod"] = EffectMod.Current?.Source,
                    ["documents"] = documents,
                    ["skills"] = new JsonArray( SkillReplace.Changes.Select( c => ( JsonNode )new JsonObject {
                        ["target"] = Skill( c.Target ), ["source"] = Skill( c.Source ), ["part"] = c.What.ToString(), ["files"] = Files( c.Files ),
                        ["notes"] = new JsonArray( c.Notes.Select( n => ( JsonNode )n ).ToArray() ),
                    } ).ToArray() ),
                    ["models"] = new JsonArray( ModelSwap.Swaps.Select( s => ( JsonNode )new JsonObject {
                        // The parts with table settings are Newtonsoft's, as in a mod
                        ["target"] = JsonNode.Parse( ModelSwap.ToJson( s.Target ).ToString() ), ["source"] = s.Source == null ? null : JsonNode.Parse( ModelSwap.ToJson( s.Source ).ToString() ), ["from"] = s.File, ["files"] = Files( s.Files ),
                        ["race"] = s.FileRace, ["import"] = s.Import == null ? null : JsonNode.Parse( s.Import.ToString() ),
                        ["local"] = new JsonObject( s.Local.Select( l => new KeyValuePair<string, JsonNode>( l.Key, l.Value.File ) ) ), ["under"] = Files( s.Under.Where( u => u.Value != null ).ToDictionary() ),
                        ["settings"] = JsonNode.Parse( new Newtonsoft.Json.Linq.JArray( s.Settings ).ToString() ), ["notes"] = new JsonArray( s.Notes.Select( n => ( JsonNode )n ).ToArray() ),
                    } ).ToArray() ),
                    ["files"] = Files( loose ),
                    ["modFiles"] = new JsonObject( SkillReplace.Entries.Select( e => new KeyValuePair<string, JsonNode>( e.Key, e.Value ) ) ),
                    ["view"] = Host?.View?.DeepClone(),
                };
                using var text = new StreamWriter( zip.CreateEntry( "project.json" ).Open(), new UTF8Encoding( false ) );
                text.Write( project.ToJsonString( ProjectJson ) );
            }
            return stream.ToArray();
        }

        /// <summary>Textures replaced in the textures window.</summary>
        private static Dictionary<string, byte[]> ReplacedTextures() {
            var result = new Dictionary<string, byte[]>();
            if( Plugin.TextureManager == null ) return result;
            var folder = Path.Combine( Plugin.Configuration.WriteLocation, "export-textures" );
            var paths = new Dictionary<string, string>();
            foreach( var texture in Plugin.TextureManager.GetDocuments() ) texture.PenumbraExport( folder, "", paths );
            foreach( var (path, relative) in paths ) result[path.ToLowerInvariant()] = File.ReadAllBytes( Path.Combine( folder, relative ) );
            return result;
        }

        public JsonObject SaveProject( string path, bool overwrite ) => Run( () => {
            path = Path.GetFullPath( string.IsNullOrWhiteSpace( path ) ? throw new ArgumentException( "path is required / 需要路径" ) : path );
            if( !path.EndsWith( ".vfxproj", StringComparison.OrdinalIgnoreCase ) ) path += ".vfxproj";
            if( File.Exists( path ) && !overwrite ) throw new ArgumentException( $"{path} 已存在 / exists" );
            var data = PackProject();
            Directory.CreateDirectory( Path.GetDirectoryName( path )! );
            File.WriteAllBytes( path + ".tmp", data ); // a half-written project never takes the place of a good one
            File.Move( path + ".tmp", path, true );
            return Wire.Success( new JsonObject { ["written"] = path, ["documents"] = Documents.Values.Count( d => !d.Private ), ["bytes"] = data.Length } );
        } );

        /// <summary>Closes what is open and carries on with a project.</summary>
        public JsonObject OpenProject( string path ) => Run( () => {
            if( !File.Exists( path ) ) throw new FileNotFoundException( $"找不到工程 / no such project: {path}" );
            using var zip = ZipFile.OpenRead( path );
            JsonObject project;
            using( var reader = new StreamReader( ( zip.GetEntry( "project.json" ) ?? throw new ArgumentException( "这不是特效工程文件 / not a project file" ) ).Open(), Encoding.UTF8 ) )
                project = JsonNode.Parse( reader.ReadToEnd() ) as JsonObject;
            if( project?["format"]?.ToString() != ProjectFormat ) throw new ArgumentException( "这不是特效工程文件 / not a project file" );
            if( project["version"]!.GetValue<int>() > ProjectVersion ) throw new NotSupportedException( "工程来自更新的版本，请先更新编辑器 / saved by a newer version" );
            byte[] Read( JsonNode entry ) {
                using var input = ( zip.GetEntry( entry.ToString() ) ?? throw new InvalidDataException( $"工程缺少文件 / missing in the project: {entry}" ) ).Open();
                using var copy = new MemoryStream();
                input.CopyTo( copy );
                return copy.ToArray();
            }
            // Everything is read before anything open is closed.
            var loose = ( project["files"] as JsonObject ?? [] ).ToDictionary( f => f.Key, f => Read( f.Value ) );
            var skills = ( project["skills"] as JsonArray ?? [] ).Select( s => (Json: s, Files: ( s["files"] as JsonObject ?? [] ).ToDictionary( f => f.Key, f => Read( f.Value ) )) ).ToList();
            var models = ( project["models"] as JsonArray ?? [] ).Select( s => (Json: s, Files: ( s["files"] as JsonObject ?? [] ).ToDictionary( f => f.Key, f => Read( f.Value ) ), Under: ( s["under"] as JsonObject ?? [] ).ToDictionary( f => f.Key, f => Read( f.Value ) )) ).ToList();
            var documents = ( project["documents"] as JsonArray ?? [] ).Select( d => (Json: d, Data: d["file"] == null ? null : Read( d["file"] )) ).ToList();

            var problems = new JsonArray();
            foreach( var doc in Documents.Values.Where( d => Host == null || d.Private ).ToList() ) doc.File.Dispose();
            Documents.Clear();
            Host?.CloseAll();
            SkillReplace.Clear();
            Plugin.TextureManager?.Reset( false );
            var mod = project["mod"]?.ToString();
            var modThere = mod != null && ( File.Exists( mod ) || Directory.Exists( mod ) );
            if( mod != null && !modThere ) problems.Add( $"找不到模组，已跳过 / the mod is gone: {mod}" );
            EffectMod.Use( modThere ? mod : null );

            static SkillCatalog.Skill Skill( JsonNode s ) => new( s["id"]!.GetValue<uint>(), s["name"]!.ToString(), s["job"]?.ToString() ?? "", s["pvp"]?.GetValue<bool>() == true, s["timeline"]!.ToString(), s["hit"]?.ToString() );
            foreach( var (json, files) in skills )
                SkillReplace.Restore( Skill( json["target"] ), Skill( json["source"] ), Enum.Parse<SkillReplace.Part>( json["part"]!.ToString() ), files, ( json["notes"] as JsonArray ?? [] ).Select( n => n.ToString() ) );
            foreach( var (json, files, under) in models ) {
                static Newtonsoft.Json.Linq.JToken Token( JsonNode node ) => node == null ? null : Newtonsoft.Json.Linq.JToken.Parse( node.ToJsonString() );
                var swap = new ModelSwap.Swap { Target = ModelSwap.FromJson( Token( json["target"] ) ), Source = ModelSwap.FromJson( Token( json["source"] ) ), File = json["from"]?.ToString() ?? "", FileRace = json["race"]?.ToString(), Import = Token( json["import"] ) as Newtonsoft.Json.Linq.JObject };
                foreach( var (path, data) in files ) swap.Files[path] = data;
                swap.FileTime = ModelSwap.TimeOf( swap.File );
                foreach( var (path, file) in json["local"] as JsonObject ?? [] ) (swap.Local[path], swap.Under[path]) = ((file.ToString(), ModelSwap.TimeOf( file.ToString() )), under.GetValueOrDefault( path ));
                swap.Settings.AddRange( ( Token( json["settings"] ) as Newtonsoft.Json.Linq.JArray ?? [] ).OfType<Newtonsoft.Json.Linq.JObject>() );
                swap.Notes.AddRange( ( json["notes"] as JsonArray ?? [] ).Select( n => n.ToString() ) );
                ModelSwap.Add( swap );
            }
            var entries = project["modFiles"] as JsonObject ?? [];
            foreach( var (target, data) in loose ) SkillReplace.Put( target, data, entries[target]?.ToString() );
            // Edited files stand in for what they replace, so previews and exports have them whether or not they stay open.
            foreach( var (json, data) in documents.Where( d => d.Data != null ) ) SkillReplace.Put( json["target"]!.ToString(), data, json["modFile"]?.ToString() );
            foreach( var (json, data) in documents ) {
                var source = data != null ? json["target"]!.ToString() : json["source"]!.ToString();
                var opened = Open( source );
                if( !opened["ok"]!.GetValue<bool>() ) {
                    problems.Add( $"{source}: {opened["error"]?["message"]}" );
                    continue;
                }
                var file = Get( opened["data"]!["id"]!.ToString() ).File;
                if( json["names"] is JsonObject names && file is IRenamableFile renamable ) renamable.ReadRenamingMap( names.ToDictionary( n => n.Key, n => n.Value.ToString() ) );
                Begin( opened["data"]!["id"]!.ToString() );
                if( json["layout"] is { } layout ) Host?.SetLayout( file, layout );
            }
            if( Host != null && project["view"] is JsonObject view ) Host.View = view;
            var now = Dalamud.DataManager == null ? null : GameLocator.GameVersion( Dalamud.DataManager.GamePath );
            if( project["gameVersion"]?.ToString() is { } then && now != null && then != now )
                problems.Add( $"工程保存于游戏版本 {then}，现在是 {now}，请重新检查替换的文件 / saved with another game version" );
            return Wire.Success( new JsonObject {
                ["project"] = Path.GetFullPath( path ), ["saved"] = project["saved"]?.DeepClone(),
                ["documents"] = new JsonArray( Documents.Values.Where( d => !d.Private ).Select( d => ( JsonNode )Summary( d ) ).ToArray() ),
                ["replacedSkills"] = skills.Count, ["files"] = loose.Count, ["problems"] = problems,
            } );
        } );
    }
}
