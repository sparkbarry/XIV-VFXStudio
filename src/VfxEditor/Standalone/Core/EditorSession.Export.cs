using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Automation;

namespace VfxEditor.Standalone.Core {
    /// <summary>Turning open documents into a Penumbra mod.</summary>
    public sealed partial class EditorSession {
        /// <param name="documents">Documents to include, as "id" or "id=game path"; null for every edited one.</param>
        /// <param name="files">Other files to include, as "game path=local file".</param>
        public JsonObject ExportMod( string output, ModExport.Info info, string[] documents, string[] files, bool intoOpenMod, bool overwrite, bool checkOnly ) => Run( () => {
            var items = Edited( documents );
            foreach( var (text, option) in ( files ?? [] ).Select( Tagged ) ) {
                var (path, local) = Split( text );
                items.Add( new ModExport.Item( path, File.ReadAllBytes( local ?? throw new ArgumentException( $"'{path}' must be game path=local file" ) ), null, option ) );
            }
            if( string.IsNullOrWhiteSpace( info.Name ) && !intoOpenMod ) throw new ArgumentException( "name is required / 需要模组名称" );

            var result = ModExport.Export( output ?? "", info, items, intoOpenMod, overwrite, checkOnly );
            var data = new JsonObject {
                ["written"] = result.Output,
                ["files"] = new JsonArray( result.Files.Select( f => ( JsonNode )f ).ToArray() ),
                ["includedFromOpenMod"] = new JsonArray( result.Included.Select( f => ( JsonNode )f ).ToArray() ),
                ["settings"] = new JsonArray( result.Settings.Select( f => ( JsonNode )f ).ToArray() ),
                ["issues"] = Issues( result.Issues ),
            };
            if( result.Ok ) return Wire.Success( data );
            var failed = Wire.Error( "check_failed", "Nothing was written: fix the errors first / 检查未通过，未写入任何文件" );
            failed["data"] = data;
            return failed;
        } );

        private static JsonArray Issues( IEnumerable<ModChecks.Issue> issues ) => new( issues.Select( i => ( JsonNode )new JsonObject { ["severity"] = i.Error ? "error" : "warning", ["path"] = i.Path, ["message"] = i.Message } ).ToArray() );

        private static (string Key, string Value) Split( string text ) => text.IndexOf( '=' ) is var i and >= 0 ? (text[..i], text[( i + 1 )..]) : (text, null);

        /// <summary>"…@group/option" puts a file in an option of the mod.</summary>
        private static (string Text, string Option) Tagged( string text ) => text.LastIndexOf( '@' ) is var i and > 0 && text[( i + 1 )..] is var option && ModExport.Parts( option ) != null && !option.Contains( '.' ) ? (text[..i], option) : (text, "");

        /// <summary>Edited documents and replacements, with the game paths they go to.</summary>
        private List<ModExport.Item> Edited( string[] documents ) {
            var items = new List<ModExport.Item>();
            var chosen = documents is { Length: > 0 } ? documents.Select( Tagged ).Select( d => (Split( d.Text ), d.Option) ).Select( d => (Doc: Get( d.Item1.Key ), Target: d.Item1.Value, d.Option) )
                : Documents.Values.Where( d => !d.File.ToBytes().AsSpan().SequenceEqual( d.OriginalBytes ) ).Select( d => (Doc: d, Target: ( string )null, Option: "") );
            foreach( var (doc, target, option) in chosen ) {
                if( target == null && !string.IsNullOrEmpty( doc.Target ) ) {
                    items.Add( new ModExport.Item( doc.Target, doc.File.ToBytes(), null, option ) ); // chosen in the editor
                    continue;
                }
                var replaced = SkillReplace.Resolve( doc.SourcePath ) != null;
                var entry = target != null || replaced ? null : doc.Origin == "mod" ? EffectMod.Current?.Find( doc.SourcePath ) : doc.Origin == "local" ? EffectMod.EntryOf( doc.SourcePath ) : null;
                var path = target ?? entry?.GamePath ?? ( doc.Origin == "local" ? SkillReplace.GamePathOf( doc.SourcePath ) ?? throw new ArgumentException( $"{doc.Id} is a local file: say which game path it replaces, as \"{doc.Id}=vfx/…\" / 本地文件需要指定要替换的游戏路径" ) : doc.SourcePath );
                items.Add( new ModExport.Item( path, doc.File.ToBytes(), entry, option ) );
            }
            if( documents is not { Length: > 0 } ) items.AddRange( SkillReplace.Items( items.Select( i => i.GamePath ).ToList() ) );
            return items;
        }

        /// <summary>Exported mods whose originals a game update has changed.</summary>
        public JsonObject OutdatedMods() => Run( () => Wire.Success( new JsonObject {
            ["mods"] = new JsonArray( ModWatch.Check().Select( o => ( JsonNode )new JsonObject { ["mod"] = o.Mod, ["exportedFor"] = o.GameVersion, ["changedFiles"] = new JsonArray( o.Changed.Select( c => ( JsonNode )c ).ToArray() ) } ).ToArray() ),
            ["note"] = "这些模组会盖住游戏更新后的新文件，请在新版本上重新制作 / these mods bring back files from before a game update; make them again on the new ones",
        } ) );

        // ===== The running game =====

        /// <summary>Shows the edits in the running game through the bridge plugin, or takes them back.</summary>
        public JsonObject PushToGame( string[] documents, bool clear, string playKind = null, string playTarget = null, string place = null, bool loop = false, double? every = null ) => Run( () => {
            if( clear ) return Wire.Success( GameBridge.Send( new JsonObject { ["command"] = "clear" } ) );
            var play = string.IsNullOrEmpty( playKind ) ? null : GameBridge.PlayRequest( playKind, playTarget ?? "", Staging( playKind, playTarget, place, loop, every ) );
            var (files, issues) = ModExport.Collect( Edited( documents ) );
            if( issues.Any( i => i.Error ) ) {
                var failed = Wire.Error( "check_failed", "Nothing was sent: fix the errors first / 检查未通过，没有推送" );
                failed["data"] = new JsonObject { ["issues"] = Issues( issues ) };
                return failed;
            }
            var reply = GameBridge.Push( files, play );
            var sent = new JsonObject { ["sent"] = new JsonArray( files.Select( f => ( JsonNode )f.GamePath ).ToArray() ), ["played"] = reply["played"]?.DeepClone(), ["issues"] = Issues( issues ) };
            foreach( var name in new[] { "playError", "note" } ) if( reply[name] is { } said ) sent[name] = said.DeepClone();
            return Wire.Success( sent );
        } );

        public JsonObject GameFiles() => Run( () => Wire.Success( GameBridge.Send( new JsonObject { ["command"] = "recent" } ) ) );

        /// <summary>
        /// Plays something in the game: "effect" (.avfx) on the character, its target or the ground, once or looping;
        /// "timeline" (a skill's .tmb, an animation's .pap, or a timeline key) or "emote" on the character.
        /// </summary>
        public JsonObject PlayInGame( string kind, string target, string place = null, bool loop = false, double? every = null ) => Run( () => {
            if( kind is not ("effect" or "timeline" or "emote") ) throw new ArgumentException( "kind: effect, timeline or emote" );
            if( string.IsNullOrWhiteSpace( target ) ) throw new ArgumentException( "target: what to play" );
            return Wire.Success( GameBridge.Play( kind, target, Staging( kind, target, place, loop, every ) ) );
        } );

        /// <summary>Checks the staging before the game is asked. A looping effect without an interval repeats when it is over, as far as its length is known here.</summary>
        private EffectStaging Staging( string kind, string target, string place, bool loop, double? every ) {
            if( kind != "effect" ) {
                if( !string.IsNullOrEmpty( place ) && place != "self" || loop || every != null ) throw new ArgumentException( "place, loop and every are for effects only / 只有特效能选位置和循环" );
                return null;
            }
            if( loop && every == null && Documents.Values.FirstOrDefault( d => d.File is AvfxFormat.AvfxFile && string.Equals( string.IsNullOrEmpty( d.Target ) ? d.SourcePath : d.Target, target, StringComparison.OrdinalIgnoreCase ) )?.File is AvfxFormat.AvfxFile open )
                every = EffectStaging.SecondsOf( open );
            return new EffectStaging( EffectStaging.PlaceOf( place ), loop, every );
        }

        public JsonObject StopInGame() => Run( () => Wire.Success( GameBridge.Stop() ) );

        /// <summary>Whether the game plugin is there, its Penumbra, what it shows and plays.</summary>
        public JsonObject GameStatus() => Run( () => Wire.Success( GameBridge.Status() ) );

        /// <summary>Action timeline keys containing a text, for playing one.</summary>
        public JsonObject FindTimelines( string text ) => Run( () => Wire.Success( GameBridge.Timelines( text ?? "" ) ) );
    }
}
