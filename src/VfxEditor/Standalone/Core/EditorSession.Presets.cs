using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VfxEditor.Automation;
using VfxEditor.AvfxFormat;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Formats.TextureFormat;
using VfxEditor.Standalone.Preview;
using VfxEditor.Utils;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// "My presets" for effects: keeps an open effect or some of its parts with the textures and sounds that are not the game's own, and
    /// makes an effect from it again in other colours, sizes and lengths, as an effect of its own or added to an open one.
    /// The library itself is <see cref="PresetLibrary"/>.
    /// </summary>
    public sealed partial class EditorSession {
        private const string PresetMain = "effect.avfx";

        // ===== The library, for every kind =====

        private static JsonArray Rgb( Vector3 colour ) => new( colour.X, colour.Y, colour.Z );

        private static JsonObject Describe( PresetLibrary.Preset preset ) {
            var json = preset.ToJson();
            foreach( var own in new[] { "format", "version" } ) json.Remove( own );
            ( json["info"] as JsonObject )?.Remove( "names" ); // what the nodes are called, for applying it
            json["folder"] = preset.Folder;
            json["thumbnail"] = preset.Thumbnail;
            return json;
        }

        private static JsonArray Describe( IEnumerable<PresetLibrary.Preset> presets ) => new( [.. presets.Select( p => ( JsonNode )Describe( p ) )] );

        private static string Kind( string kind ) => string.IsNullOrWhiteSpace( kind ) ? null : kind.Trim().ToLowerInvariant();

        /// <param name="kind">"effect", "material" or nothing for all.</param>
        /// <param name="query">Part of the name, category or description.</param>
        public JsonObject ListPresets( string kind = null, string category = null, string query = null ) => Run( () => {
            var all = PresetLibrary.List( Kind( kind ) );
            var shown = all.Where( p => string.IsNullOrWhiteSpace( category ) || string.Equals( p.Category, category.Trim(), StringComparison.OrdinalIgnoreCase ) )
                .Where( p => string.IsNullOrWhiteSpace( query ) || new[] { p.Name, p.Category, p.Description }.Any( t => t.Contains( query.Trim(), StringComparison.OrdinalIgnoreCase ) ) );
            return Wire.Success( new JsonObject {
                ["folder"] = PresetLibrary.Root, ["categories"] = new JsonArray( [.. all.Select( p => p.Category ).Where( c => c.Length > 0 ).Distinct( StringComparer.OrdinalIgnoreCase ).Select( c => ( JsonNode )c )] ), ["presets"] = Describe( shown ),
            } );
        } );

        /// <summary>Renames, sorts or describes a preset; null leaves something as it is.</summary>
        public JsonObject UpdatePreset( string preset, string name = null, string category = null, string description = null, string author = null ) =>
            Run( () => Wire.Success( new JsonObject { ["preset"] = Describe( PresetLibrary.Update( PresetLibrary.Find( preset ), name, category, description, author ) ) } ) );

        public JsonObject DeletePreset( string preset ) => Run( () => {
            var gone = PresetLibrary.Find( preset );
            PresetLibrary.Delete( gone );
            return Wire.Success( new JsonObject { ["deleted"] = gone.Id, ["name"] = gone.Name } );
        } );

        /// <param name="presets">Ids or names; none for all of them.</param>
        public JsonObject ExportPresets( string[] presets, string output, bool overwrite = false ) => Run( () => {
            var path = Path.GetFullPath( string.IsNullOrWhiteSpace( output ) ? throw new ArgumentException( "output is required / 需要路径" ) : output );
            if( !path.EndsWith( PresetLibrary.Extension, StringComparison.OrdinalIgnoreCase ) ) path += PresetLibrary.Extension;
            if( File.Exists( path ) && !overwrite ) throw new ArgumentException( $"{path} 已存在 / exists" );
            var chosen = presets is { Length: > 0 } ? presets.Select( p => PresetLibrary.Find( p ) ).DistinctBy( p => p.Id ).ToList() : PresetLibrary.List();
            PresetLibrary.Export( chosen, path );
            return Wire.Success( new JsonObject { ["written"] = path, ["presets"] = chosen.Count, ["bytes"] = new FileInfo( path ).Length } );
        } );

        public JsonObject ImportPresets( string path ) => Run( () => {
            var (added, skipped) = PresetLibrary.Import( path );
            return Wire.Success( new JsonObject { ["added"] = Describe( added ), ["alreadyHere"] = new JsonArray( [.. skipped.Select( p => ( JsonNode )p.Name )] ) } );
        } );

        // ===== Keeping an effect =====

        /// <param name="nodes">Parts to keep ("particle:0", "emitter:*"), with what they need and what makes them appear; none for the whole effect.</param>
        public JsonObject SavePreset( string id, string name, string category = null, string description = null, string[] nodes = null ) => Run( () => {
            var source = Get( id );
            var original = Effect( id );
            if( string.IsNullOrWhiteSpace( name ) ) name = Path.GetFileNameWithoutExtension( source.SourcePath ?? "" );
            var whole = nodes is not { Length: > 0 };
            var file = ( AvfxFile )FormatRegistry.Parse( original.ToBytes(), PresetMain, true );
            using var closing = new Closing( file );
            if( file.Verified == VerifiedStatus.ERROR ) throw new InvalidDataException( "这个特效存下来读不回来，没有保存 / this effect does not read back, nothing was kept" );
            file.ReadRenamingMap( original.GetRenamingMap() );
            if( !whole ) Trim( file, Chosen( file, nodes ) );

            var warnings = new List<string>();
            var (frames, ends, best) = Watch( file );
            if( file.Main.Particles.Count + file.Main.Effectors.Count == 0 ) throw new ArgumentException( "特效里没有粒子，没有可存的 / nothing in this effect to keep" );
            var picture = Portrait( file, best, warnings ); // while the textures still have their own paths
            var palette = new EffectAdjust( file ).ReadPalette( TextureOf );

            // The game's files are named, everybody else's come along: whoever uses the preset may not have that mod
            var edited = ReplacedTextures();
            var bundled = new List<(PresetLibrary.Bundled File, byte[] Data)>();
            var (paths, fromGame) = (new Dictionary<string, string>(), new SortedSet<string>( StringComparer.Ordinal ));
            string Bundle( string path ) {
                if( path.Length == 0 ) return null;
                if( paths.TryGetValue( path, out var known ) ) return known;
                var data = edited.GetValueOrDefault( path ) ?? ( EffectMod.Resolve( path ) is { } local ? File.ReadAllBytes( local ) : null );
                if( data == null ) {
                    if( Dalamud.GameFileExists( path ) ) fromGame.Add( path );
                    else warnings.Add( $"找不到这个文件，预设里没有它 / not found, so not in the preset: {path}" );
                    return paths[path] = null;
                }
                var stem = Regex.Replace( Path.GetFileNameWithoutExtension( path ), "[^a-z0-9_]+", "_" );
                var file = $"{stem[..Math.Min( stem.Length, 40 )]}_{Hash( data )}{Path.GetExtension( path )}";
                var own = $"{( Path.GetExtension( path ) == ".scd" ? "sound" : "vfx" )}/custom/preset/{file}";
                if( !OwnPreset( own ) ) { warnings.Add( $"不能放进预设 / cannot be kept: {path}" ); return paths[path] = null; }
                if( bundled.All( b => b.File.File != file ) ) bundled.Add( (new( file, own, path ), data) );
                return paths[path] = own;
            }
            foreach( var texture in file.Main.Textures ) if( Bundle( EffectAdjust.PathOf( texture ) ) is { } path ) texture.Path.Value = path;
            foreach( var emitter in file.Main.Emitters.Where( e => e.Sound.IsAssigned() ) ) if( Bundle( emitter.Sound.Value.Trim( '\0', ' ' ).Replace( '\\', '/' ).ToLowerInvariant() ) is { } path ) emitter.Sound.Value = path;

            var info = new JsonObject {
                ["whole"] = whole, ["source"] = source.Target ?? source.SourcePath, ["frames"] = frames, ["loops"] = !ends,
                ["main"] = Rgb( palette.Main ), ["accent"] = palette.Accent is { } accent ? Rgb( accent ) : null, ["longest"] = new EffectAdjust( file ).Longest,
                ["counts"] = new JsonObject { ["timelines"] = file.Main.Timelines.Count, ["emitters"] = file.Main.Emitters.Count, ["particles"] = file.Main.Particles.Count, ["textures"] = file.Main.Textures.Count, ["models"] = file.Main.Models.Count },
                ["gameFiles"] = new JsonArray( [.. fromGame.Select( p => ( JsonNode )p )] ),
                ["names"] = new JsonObject( file.GetRenamingMap().Select( n => new KeyValuePair<string, JsonNode>( n.Key, n.Value ) ) ),
            };
            var kept = PresetLibrary.Add( "effect", name, category, description, PresetMain, file.ToBytes(), bundled, info, picture );
            return Wire.Success( new JsonObject { ["preset"] = Describe( kept ), ["warnings"] = new JsonArray( [.. warnings.Select( w => ( JsonNode )w )] ) } );
        } );

        private sealed class Closing( AvfxFile file ) : IDisposable {
            public void Dispose() => file.Dispose();
        }

        private static string Hash( byte[] data ) => Convert.ToHexString( SHA256.HashData( data ) )[..8].ToLowerInvariant();

        /// <summary>Where a preset may put files: a shared one must not replace anything of the game's.</summary>
        private static bool OwnPreset( string path ) => Regex.IsMatch( path ?? "", @"^(vfx|sound)/custom/preset/[a-z0-9_]+\.(atex|tex|scd)$" );

        private static List<AvfxNode> Chosen( AvfxFile file, IEnumerable<string> nodes ) {
            var chosen = new List<AvfxNode>();
            foreach( var text in nodes ) {
                var parts = text.Trim().Split( ':' );
                var all = NodesOf( file, parts[0] );
                if( parts.Length < 2 || parts[1] == "*" ) for( var i = 0; i < all.Count; i++ ) chosen.Add( all[i] );
                else chosen.Add( all[int.TryParse( parts[1], out var index ) ? index : throw new ArgumentException( $"{text}: particle:0, emitter:*" )] );
            }
            return chosen;
        }

        /// <summary>Leaves only some nodes, what they use, and as much of what creates and starts them as it takes to see them.</summary>
        private static void Trim( AvfxFile file, List<AvfxNode> chosen ) {
            var main = file.Main;
            var wanted = chosen.ToHashSet(); // the nodes that are to appear
            static void Under( AvfxNode node, HashSet<AvfxNode> into ) {
                if( node != null && into.Add( node ) ) foreach( var child in node.ChildNodes ) Under( child, into );
            }
            var kept = new HashSet<AvfxNode>();
            foreach( var node in chosen ) Under( node, kept );

            bool Creates( AvfxEmitterItem item ) => ( ( AvfxNode )item.ParticleSelect?.Selected ?? item.EmitterSelect?.Selected ) is { } made && wanted.Contains( made );
            var through = new HashSet<AvfxEmitter>(); // kept only for what they create
            for( var more = true; more; ) {
                more = false;
                foreach( var emitter in main.Emitters.Where( e => !kept.Contains( e ) && !through.Contains( e ) ) ) {
                    if( !emitter.Particles.Concat( emitter.Emitters ).Any( Creates ) && !( emitter.EffectorSelect.Selected is { } effector && wanted.Contains( effector ) ) ) continue;
                    through.Add( emitter );
                    wanted.Add( emitter );
                    more = true;
                }
            }
            bool Plays( AvfxTimelineItem item ) => item.EmitterSelect.Selected is { } e && wanted.Contains( e ) || item.EffectorSelect.Selected is { } f && wanted.Contains( f );
            var playing = main.Timelines.Where( t => !kept.Contains( t ) && t.Items.Any( Plays ) ).ToHashSet();
            if( playing.Count == 0 && !kept.OfType<AvfxTimeline>().Any() )
                throw new ArgumentException( "选中的部分不会自己出现，请选粒子、发射器、效果器或时间线 / nothing starts these parts; choose particles, emitters, effectors or timelines" );

            file.Command.ExecuteAutomation( () => {
                foreach( var emitter in through ) foreach( var (items, split) in new[] { (emitter.Particles, emitter.ParticleSplit), (emitter.Emitters, emitter.EmitterSplit) } )
                    foreach( var item in items.Where( i => !Creates( i ) ).ToList() ) file.Command.AddAndExecute( new AvfxItemSplitViewRemoveCommand<AvfxEmitterItem>( split, items, item ) );
                foreach( var timeline in playing ) foreach( var item in timeline.Items.Where( i => !Plays( i ) ).ToList() ) file.Command.AddAndExecute( new UiTimelineItemRemoveCommand( timeline.ItemSplit, item ) );
            } );
            // With those entries gone, these reach only what is needed
            foreach( var node in through.Cast<AvfxNode>().Concat( playing ) ) Under( node, kept );
            new EffectBatch( file, EffectBatch.All( file ).Where( n => n is not AvfxScheduler && !kept.Contains( n ) ) ).Delete();
            file.Command.ExecuteAutomation( () => {
                static void Link( AvfxSchedulerItem item, bool add ) { if( add ) item.TimelineSelect.Enable(); else item.TimelineSelect.Disable(); }
                foreach( var scheduler in main.Schedulers ) foreach( var item in scheduler.Items.Where( i => i.TimelineSelect.Selected == null ).ToList() ) file.Command.AddAndExecute( new ListRemoveCommand<AvfxSchedulerItem>( scheduler.Items, item, Link ) );
            } );
        }

        /// <summary>Frames until an effect is over, whether it ever is, and the frame with the most to see.</summary>
        private static (int Frames, bool Ends, int Best) Watch( AvfxFile file ) {
            var runtime = new AvfxRuntime( file );
            var (best, most, last) = (0, 0, 0);
            for( var frame = 1; frame <= 600 && !runtime.Finished; frame++ ) {
                runtime.Step();
                if( runtime.Particles.Count == 0 ) continue;
                last = frame;
                if( runtime.Particles.Count > most ) (most, best) = (runtime.Particles.Count, frame);
            }
            return (runtime.Finished ? Math.Max( 1, last ) : 600, runtime.Finished, Math.Min( best + 2, Math.Max( 1, last ) )); // a little in, when it has faded in
        }

        /// <summary>A picture of an effect by itself; null where nothing can be drawn.</summary>
        private byte[] Portrait( AvfxFile file, int frame, List<string> warnings ) {
            var doc = new Document { Id = $"avfx:preset-{Guid.NewGuid():N}", SourcePath = PresetMain, Origin = "local", Format = "avfx", File = file, OriginalBytes = [], OpenedUtc = DateTime.UtcNow, Private = true };
            Documents[doc.Id] = doc;
            try {
                // In the middle and filling the picture; a few that fly far off do not count
                var seen = RunTo( doc, frame, new RenderRequest().TargetDistance ).Particles;
                static float Middle( IEnumerable<float> values ) {
                    var sorted = values.Order().ToList();
                    return sorted.Count == 0 ? 0 : ( sorted[sorted.Count / 20] + sorted[sorted.Count - 1 - sorted.Count / 20] ) / 2;
                }
                var middle = new Vector3( Middle( seen.Select( p => p.Position.X ) ), Middle( seen.Select( p => p.Position.Y ) ), Middle( seen.Select( p => p.Position.Z ) ) );
                var reaches = seen.Select( p => ( p.Position - middle ).Length() + p.Size.Length() / 2 ).Order().ToList();
                var reach = reaches.Count == 0 ? 1 : reaches[( reaches.Count - 1 ) * 9 / 10];
                return RenderFrameNow( doc.Id, new RenderRequest { Frame = frame, Width = 480, Height = 320, View = "caster", Middle = middle, Distance = Math.Clamp( reach * 2.6f, 0.8f, 60 ), ShowActors = false, ShowGrid = false } ).Png;
            }
            catch( Exception e ) {
                Dalamud.Log( $"No thumbnail: {e.Message}" );
                warnings.Add( "没有画出预览图 / no thumbnail could be drawn" );
                return null;
            }
            finally { Documents.Remove( doc.Id ); }
        }

        /// <summary>A texture as the preview would show it; null when it is nowhere or in a format that cannot be read.</summary>
        private static EffectAdjust.Image TextureOf( string path ) {
            try { return EffectMod.Resolve( path ) is { } local ? Pixels( TextureDataFile.LoadFromLocal( local ) ) : Dalamud.GameFileExists( path ) ? Pixels( Dalamud.DataManager.GetFile<TextureDataFile>( path ) ) : null; }
            catch( Exception e ) {
                Dalamud.Log( $"Could not read {path}: {e.Message}" );
                return null;
            }
        }

        private static EffectAdjust.Image Pixels( TextureDataFile texture ) => texture is { ValidFormat: true } && texture.ImageData.Length >= texture.Header.Width * texture.Header.Height * 4
            ? new( texture.Header.Width, texture.Header.Height, texture.ImageData ) : null;

        // ===== Using one =====

        /// <summary>Makes an effect from a preset and opens it, or adds it to one that is open (as one undo step).</summary>
        /// <param name="into">Id of the open effect to add to; none makes an effect of its own.</param>
        public JsonObject ApplyPreset( string text, EffectTemplates.Options options, string into = null ) => Run( () => {
            var preset = PresetLibrary.Find( text, "effect" );
            if( options.Size is not ( >= EffectTemplates.SmallestSize and <= EffectTemplates.LargestSize ) ) throw new ArgumentException( $"大小应在 {EffectTemplates.SmallestSize} 到 {EffectTemplates.LargestSize} 之间 / size out of range: {options.Size}" );
            var target = string.IsNullOrWhiteSpace( into ) ? null : Effect( into );
            if( target != null && options.Replaces is { Length: > 0 } ) throw new ArgumentException( "加进已打开的特效时不能再指定替换路径 / replaces does not go with into" );
            var file = ( AvfxFile )FormatRegistry.Parse( preset.ReadMain(), PresetMain, true );
            using var closing = new Closing( file );
            if( file.Verified == VerifiedStatus.ERROR ) throw new InvalidDataException( "预设里的特效已损坏 / the effect in this preset is damaged" );
            file.ReadRenamingMap( Names( preset ) );

            var adjust = new EffectAdjust( file );
            if( options.Length is not >= EffectTemplates.ShortestLength || options.Length > adjust.Longest ) throw new ArgumentException( $"时长倍率应在 {EffectTemplates.ShortestLength} 到 {adjust.Longest} 之间 / length out of range: {options.Length}" );
            var (name, path) = target != null ? ("preset", null) : Place( preset, options );

            var own = preset.Files.ToDictionary( f => OwnPreset( f.Path ) ? f.Path : throw new InvalidDataException( $"预设里的路径不对 / bad path in this preset: {f.Path}" ), f => f.File );
            var placed = new List<string>();
            void Give( string game, Action put ) {
                if( !SkillReplace.Loose.ContainsKey( game ) ) placed.Add( game );
                put();
            }
            try {
                foreach( var used in ModChecks.References( file ).Distinct().Where( own.ContainsKey ).ToList() ) Give( used, () => SkillReplace.Put( used, preset.Read( own[used] ) ) );
                adjust.Recolour( adjust.ReadPalette( TextureOf ), options.Main, options.Accent, TextureOf, ( from, image ) => {
                    var made = $"vfx/custom/{name}/{Regex.Replace( Path.GetFileNameWithoutExtension( from ), "_[0-9a-f]{8}$|[^a-z0-9_]", "" )}_{Hash( image.Rgba )}.atex";
                    var png = Path.Combine( StudioPaths.WorkTempDir, $"vfx-{Guid.NewGuid():N}.png" );
                    File.WriteAllBytes( png, FrameCapture.EncodePng( image.Width, image.Height, image.Rgba ) );
                    try { Give( made, () => Texture( png, "", made ) ); }
                    finally { File.Delete( png ); }
                    return made;
                } );
                adjust.Resize( options.Size );
                adjust.Stretch( options.Length );
                if( options.Length != 1 ) EffectRepair.RaiseLimits( file ); // shorter intervals can round to more at once
                if( target != null ) adjust.SettleColour();

                var data = file.ToBytes();
                var issues = ModChecks.Check( path ?? "vfx/custom/preset/preset.avfx", data, p => EffectMod.Resolve( p ) != null || Dalamud.GameFileExists( p ) );
                if( issues.FirstOrDefault( i => i.Error ) is { } bad ) throw new InvalidDataException( bad.Message );
                // Textures it no longer uses, now that there are recoloured ones
                var left = ModChecks.References( file ).ToHashSet();
                foreach( var unused in placed.Where( p => !left.Contains( p ) ).ToList() ) SkillReplace.Take( unused );

                var result = new JsonObject { ["preset"] = preset.Name, ["textures"] = new JsonArray( [.. left.Where( p => SkillReplace.Loose.ContainsKey( p ) ).Select( p => ( JsonNode )p )] ) };
                if( target != null ) {
                    result["added"] = Merge( file, target, adjust.Warnings );
                    result["document"] = Summary( Get( into ) );
                }
                else {
                    SkillReplace.Put( path, data );
                    var opened = Data( Open( path ) );
                    Effect( opened["id"]!.GetValue<string>() ).ReadRenamingMap( file.GetRenamingMap() );
                    Begin( opened["id"]!.GetValue<string>() );
                    (result["name"], result["effect"], result["document"]) = (name, path, opened.DeepClone());
                }
                result["warnings"] = new JsonArray( [.. adjust.Warnings.Concat( issues.Select( i => i.Message ) ).Select( w => ( JsonNode )w )] );
                return Wire.Success( result );
            }
            catch {
                foreach( var game in placed ) SkillReplace.Take( game );
                throw;
            }
        } );

        private static Dictionary<string, string> Names( PresetLibrary.Preset preset ) =>
            ( preset.Info["names"] as JsonObject ?? [] ).Where( n => n.Value is JsonValue ).ToDictionary( n => n.Key, n => n.Value!.ToString() );

        /// <summary>The name and game path of a new effect: what was asked for, or the preset's name with a number when that is taken.</summary>
        private static (string Name, string Path) Place( PresetLibrary.Preset preset, EffectTemplates.Options options ) {
            static string Slug( string text ) => Regex.Replace( ( text ?? "" ).ToLowerInvariant(), "[^a-z0-9_]+", "_" ).Trim( '_' );
            var name = Slug( options.Name );
            if( name.Length == 0 ) {
                var first = Slug( preset.Name ) is { Length: > 0 } slug ? slug : "preset";
                name = first;
                for( var n = 2; SkillReplace.Resolve( $"vfx/custom/{name}/{name}.avfx" ) != null; n++ ) name = $"{first}{n}";
            }
            var path = options.Replaces is { Length: > 0 } replaces ? replaces.Trim().Replace( '\\', '/' ).ToLowerInvariant() : $"vfx/custom/{name}/{name}.avfx";
            return path.EndsWith( ".avfx" ) ? (name, path) : throw new ArgumentException( "replaces 应是 .avfx 游戏路径 / must be an .avfx game path" );
        }

        /// <summary>Adds what an effect's schedulers start to another effect, at the same times.</summary>
        private static JsonObject Merge( AvfxFile from, AvfxFile into, List<string> warnings ) {
            var scheduler = into.Main.Schedulers.FirstOrDefault() ?? throw new ArgumentException( "这个特效没有调度器 / this effect has no scheduler" );
            var starts = from.Main.Schedulers.SelectMany( s => s.Items ).Where( i => i.TimelineSelect.Selected != null ).ToList();
            if( starts.Count == 0 ) throw new ArgumentException( "这个预设里没有会自己开始的内容，只能作为单独的特效使用 / nothing in this preset starts by itself; use it as an effect of its own" );
            var timelines = starts.Select( i => i.TimelineSelect.Selected ).Distinct().ToList();
            if( from.Main.Schedulers.SelectMany( s => s.Triggers ).Any( t => t.TimelineSelect.Selected != null ) ) warnings.Add( "由触发器启动的部分没有加进来 / parts started by triggers were left out" );
            static float Of( AvfxFloat value ) => value.IsAssigned() ? value.Value : 1;
            static Vector3 Scale( AvfxMain main ) => new( Of( main.RevisedValuesScaleX ), Of( main.RevisedValuesScaleY ), Of( main.RevisedValuesScaleZ ) );
            if( Scale( from.Main ) != Scale( into.Main ) ) warnings.Add( "两个特效的整体缩放不同，加进来的部分大小会变 / the effects have different overall scales, so what was added changes size" );

            var before = Kinds.ToDictionary( k => k, k => NodesOf( into, k ).Count );
            var temp = Path.Combine( StudioPaths.WorkTempDir, $"vfx-{Guid.NewGuid():N}.vfxedit2" );
            try {
                AvfxFile.Export( [.. timelines], temp, true );
                into.Command.ExecuteAutomation( () => {
                    into.Import( temp );
                    static void Link( AvfxSchedulerItem item, bool add ) { if( add ) item.TimelineSelect.Enable(); else item.TimelineSelect.Disable(); }
                    foreach( var start in starts ) {
                        var item = new AvfxSchedulerItem( scheduler, "Item", true );
                        item.Enabled.Value = start.Enabled.Value;
                        item.StartTime.Value = start.StartTime.Value;
                        CommandManager.Add( new ListAddCommand<AvfxSchedulerItem>( scheduler.Items, item, Link ) );
                        CommandManager.Add( new AvfxNodeSelectCommand<AvfxTimeline>( item.TimelineSelect, into.Main.Timelines[before["timeline"] + timelines.IndexOf( start.TimelineSelect.Selected )] ) );
                    }
                } );
            }
            finally { File.Delete( temp ); }
            return new JsonObject( Kinds.Where( k => NodesOf( into, k ).Count > before[k] ).Select( k => new KeyValuePair<string, JsonNode>( k, new JsonArray( [.. Enumerable.Range( before[k], NodesOf( into, k ).Count - before[k] ).Select( i => ( JsonNode )i )] ) ) ) );
        }
    }
}
