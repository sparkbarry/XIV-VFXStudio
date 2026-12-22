using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.FileManager;
using VfxEditor.Utils;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Headless editing session shared by the CLI, the MCP server and (later) the GUI: open documents,
    /// inspect the parsed tree, edit through the upstream command system (undo/redo), save with re-verification.
    /// All public methods return the same {ok, data | error} envelope as the in-game bridge, and are serialized
    /// by a single lock because upstream editor state is not thread-safe.
    /// </summary>
    public sealed partial class EditorSession {
        public sealed class Document {
            public string Id;
            public string SourcePath;
            public string Origin;          // "local" | "game"
            public string Format;
            public FileManagerFile File;
            public byte[] OriginalBytes;
            public DateTime OpenedUtc;
            public string Target;          // the game path chosen for it in the editor
            public bool Private;           // not shown in the editor: a template or a file being built
            public bool Made;              // built from a description, which building it again replaces
            /// <summary>How an effect was when work on it began, and when it was last looked at; for comparing.</summary>
            internal Moment Begun, Looked;
        }

        /// <summary>The desktop editor's own documents, when this session works on them.</summary>
        public interface IHost {
            /// <summary>Runs on the editor's thread and waits.</summary>
            T Run<T>( Func<T> action );
            IEnumerable<(string Source, string Target, FileManagerFile File)> Documents { get; }
            FileManagerFile Open( string path );
            void Close( FileManagerFile file );
            void CloseAll();
            /// <summary>Something was changed through the session.</summary>
            void Changed();
            /// <summary>Where a file's nodes sit in the graph, for projects.</summary>
            JsonNode Layout( FileManagerFile file );
            void SetLayout( FileManagerFile file, JsonNode layout );
            /// <summary>Camera, skill being played, open windows, for projects.</summary>
            JsonObject View { get; set; }
        }

        public IHost Host { get; init; }

        private T On<T>( Func<T> action ) => Host == null ? action() : Host.Run( action );

        /// <summary>Documents opened and closed by hand in the editor appear and disappear here.</summary>
        private void Follow() {
            if( Host == null ) return;
            var open = Host.Documents.ToList();
            foreach( var gone in Documents.Values.Where( d => !d.Private && !open.Any( o => ReferenceEquals( o.File, d.File ) ) ).ToList() ) Documents.Remove( gone.Id );
            foreach( var (_, target, file) in open ) if( Documents.Values.FirstOrDefault( d => ReferenceEquals( d.File, file ) ) is { } known ) known.Target = target;
            foreach( var (source, target, file) in open.Where( o => !Documents.Values.Any( d => ReferenceEquals( d.File, o.File ) ) ) ) {
                var path = File.Exists( source ) ? SkillReplace.GamePathOf( source ) ?? source : source;
                var extension = Path.GetExtension( path ).TrimStart( '.' ).ToLowerInvariant();
                byte[] original;
                try { original = File.Exists( source ) ? File.ReadAllBytes( source ) : Dalamud.DataManager.GetFile( source )?.Data ?? []; }
                catch( IOException ) { original = []; }
                var doc = new Document { Id = $"{extension}:{NextId++}", SourcePath = path, Format = extension, File = file, Target = target, OriginalBytes = original, OpenedUtc = DateTime.UtcNow, Origin = path != source ? "mod" : File.Exists( source ) ? "local" : "game" };
                Documents[doc.Id] = doc;
            }
        }

        private readonly object Lock = new();
        private readonly Dictionary<string, Document> Documents = new( StringComparer.OrdinalIgnoreCase );
        private int NextId = 1;

        public IReadOnlyCollection<Document> OpenDocuments { get { lock( Lock ) return Documents.Values.ToList(); } }

        private JsonObject Run( Func<JsonObject> action ) => On( () => {
            lock( Lock ) {
                try {
                    Follow();
                    // An option of a pack being looked at is only for the preview; files are opened and built as they are
                    var result = EffectMod.Aside( action );
                    Host?.Changed();
                    return result;
                }
                catch( ArgumentException e ) { return Wire.Error( "invalid_argument", e.Message ); }
                catch( FileNotFoundException e ) { return Wire.Error( "not_found", e.Message ); }
                catch( NotSupportedException e ) { return Wire.Error( "unsupported", e.Message ); }
                catch( Exception e ) {
                    Dalamud.Error( e, "Editor operation failed" );
                    return Wire.Error( "exception", e.GetType().Name + ": " + e.Message );
                }
            }
        } );

        private Document Get( string id ) {
            if( string.IsNullOrEmpty( id ) ) throw new ArgumentException( "documentId is required / 需要 documentId" );
            return Documents.TryGetValue( id, out var doc ) ? doc : throw new ArgumentException( $"No open document '{id}'; call documents to list them / 文档不存在" );
        }

        private static JsonObject Summary( Document d ) => new() {
            ["id"] = d.Id,
            ["format"] = d.Format,
            ["source"] = d.SourcePath,
            ["origin"] = d.Origin,
            ["verified"] = d.File.Verified.ToString(),
            ["unsaved"] = d.File.Unsaved,
            ["canUndo"] = d.File.Command.CanUndo,
            ["canRedo"] = d.File.Command.CanRedo,
            ["bytes"] = d.OriginalBytes.Length,
        };

        // ===== Status / resources =====

        public JsonObject Status() => Run( () => Wire.Success( new JsonObject {
            ["gamePath"] = Dalamud.DataManager?.GamePath,
            ["gameVersion"] = Dalamud.DataManager == null ? null : GameLocator.GameVersion( Dalamud.DataManager.GamePath ),
            ["language"] = Dalamud.DataManager?.Language.ToString(),
            ["formats"] = new JsonArray( FormatRegistry.Formats.Select( x => (JsonNode)new JsonObject { ["extension"] = x.Extension, ["description"] = x.Description } ).ToArray() ),
            ["pendingFormats"] = new JsonArray( FormatRegistry.PendingHavokFormats.Select( x => (JsonNode)x ).ToArray() ),
            ["openDocuments"] = Documents.Count,
            ["penumbraModDirectory"] = Plugin.PenumbraIpc?.GetModDirectory(),
        } ) );

        public JsonObject FindPaths( string query, string extension, int limit ) => Run( () => {
            if( string.IsNullOrWhiteSpace( query ) && string.IsNullOrWhiteSpace( extension ) ) throw new ArgumentException( "query or extension is required" );
            limit = Math.Clamp( limit <= 0 ? 50 : limit, 1, 500 );
            var hits = PathIndex.Search( query, extension ).Take( limit + 1 ).ToList();
            return Wire.Success( new JsonObject {
                ["paths"] = new JsonArray( hits.Take( limit ).Select( x => (JsonNode)x ).ToArray() ),
                ["truncated"] = hits.Count > limit,
                ["note"] = "Searches the bundled path lists; any exact game path can also be opened directly / 搜索内置路径列表；也可直接打开任意游戏路径",
            } );
        } );

        public JsonObject Exists( string path ) => Run( () => Wire.Success( new JsonObject {
            ["path"] = path,
            ["local"] = File.Exists( path ),
            ["game"] = Dalamud.GameFileExists( path ),
        } ) );

        // ===== Documents =====

        public JsonObject Open( string path ) => Run( () => {
            if( Host == null || FormatRegistry.Get( path ?? "" ) == null ) return Load( path );
            var file = Host.Open( path );
            Follow();
            return Wire.Success( Summary( Documents.Values.FirstOrDefault( d => file != null && ReferenceEquals( d.File, file ) ) ?? throw new FileNotFoundException( $"打不开 / could not open {path}" ) ) );
        } );

        /// <summary>Opens a file for this session only.</summary>
        private JsonObject Load( string path ) => Run( () => {
            if( string.IsNullOrWhiteSpace( path ) ) throw new ArgumentException( "path is required / 需要 path" );
            var format = FormatRegistry.Get( path );
            if( format == null ) {
                var ext = Path.GetExtension( path ).TrimStart( '.' ).ToLowerInvariant();
                if( FormatRegistry.PendingHavokFormats.Contains( ext ) ) throw new NotSupportedException( $".{ext} needs the standalone Havok layer, which is not implemented yet / 需要独立 Havok 模块，尚未实现" );
                throw new NotSupportedException( $"Unsupported file type .{ext} / 不支持的文件类型" );
            }
            var data = FormatRegistry.ReadBytes( path, out var origin );
            var file = FormatRegistry.Parse( data, path, verify: true );
            var doc = new Document {
                Id = $"{format.Extension}:{NextId++}",
                SourcePath = path,
                Origin = origin,
                Format = format.Extension,
                File = file,
                OriginalBytes = data,
                OpenedUtc = DateTime.UtcNow,
                Private = Host != null,
            };
            Documents[doc.Id] = doc;
            Dalamud.Log( $"Opened {path} as {doc.Id} ({file.Verified})" );
            return Wire.Success( Summary( doc ) );
        } );

        public JsonObject Close( string id ) => Run( () => {
            var doc = Get( id );
            Documents.Remove( doc.Id );
            if( Host != null && !doc.Private ) Host.Close( doc.File );
            else doc.File.Dispose();
            return Wire.Success( new JsonObject { ["closed"] = doc.Id } );
        } );

        public JsonObject List() => Run( () => Wire.Success( new JsonObject {
            ["documents"] = new JsonArray( Documents.Values.Select( x => (JsonNode)Summary( x ) ).ToArray() )
        } ) );

        public JsonObject Inspect( string id, string path, int depth, int items ) => Run( () => {
            var doc = Get( id );
            var snapshot = new Snapshot( depth <= 0 ? 4 : depth, items <= 0 ? 50 : items );
            return Wire.Success( new JsonObject {
                ["document"] = Summary( doc ),
                ["path"] = path ?? "",
                ["snapshot"] = snapshot.Read( Snapshot.Resolve( doc.File, path ?? "" ) ),
                ["note"] = "Field names are stable English identifiers; $truncated marks omitted data, read deeper with path / 字段名保持英文；$truncated 表示截断，可用 path 继续读取",
            } );
        } );

        public JsonObject Parameter( string id, string path ) => Run( () => {
            var doc = Get( id );
            return Wire.Success( new EditorParameter( doc.File, path ).Describe() );
        } );

        public JsonObject Set( string id, JsonObject arguments ) => Run( () => {
            var doc = Get( id );
            var path = arguments["path"]?.GetValue<string>() ?? throw new ArgumentException( "path is required / 需要 path" );
            var result = ( doc.File is AvfxFormat.AvfxFile effect ? SetSpecial( effect, path, arguments ) : null ) ?? new EditorParameter( doc.File, path ).Set( doc.File, arguments );
            if( result["ok"]?.GetValue<bool>() == true ) {
                AutomationLog.Record( "ai_set", $"{doc.Id} {path}" );
                result["document"] = Summary( doc );
            }
            return result;
        } );

        public JsonObject Undo( string id ) => Run( () => {
            var doc = Get( id );
            var changed = doc.File.Command.TryUndo();
            return Wire.Success( new JsonObject { ["changed"] = changed, ["document"] = Summary( doc ) } );
        } );

        public JsonObject Redo( string id ) => Run( () => {
            var doc = Get( id );
            var changed = doc.File.Command.TryRedo();
            return Wire.Success( new JsonObject { ["changed"] = changed, ["document"] = Summary( doc ) } );
        } );

        /// <summary>
        /// Writes the document. The written bytes are parsed again before they are kept: a file the editor cannot
        /// read back is never left on disk. Source files are never overwritten unless overwrite is set.
        /// </summary>
        public JsonObject Save( string id, string outputPath, bool overwrite ) => Run( () => {
            var doc = Get( id );
            if( string.IsNullOrWhiteSpace( outputPath ) ) throw new ArgumentException( "outputPath is required / 需要 outputPath" );
            var full = Path.GetFullPath( outputPath );
            if( !overwrite && File.Exists( full ) ) throw new ArgumentException( $"{full} exists; pass overwrite=true to replace it / 文件已存在" );
            if( doc.Origin == "local" && string.Equals( full, Path.GetFullPath( doc.SourcePath ), StringComparison.OrdinalIgnoreCase ) && !overwrite )
                throw new ArgumentException( "Refusing to overwrite the source file without overwrite=true / 未指定 overwrite 时不覆盖源文件" );

            SlotFxMod.BeforeWrite( full );
            var bytes = doc.File.ToBytes();
            var reparsed = FormatRegistry.Parse( bytes, doc.SourcePath, verify: true );
            var check = reparsed.Verified;
            reparsed.Dispose();
            if( check == VerifiedStatus.ERROR ) return Wire.Error( "verify_failed", "Output did not read back cleanly; nothing was written / 输出回读校验失败，未写入" );

            Directory.CreateDirectory( Path.GetDirectoryName( full )! );
            SlotFxMod.Write( full, bytes );
            return Wire.Success( new JsonObject {
                ["path"] = full,
                ["bytes"] = bytes.Length,
                ["readBack"] = check.ToString(),
                ["identicalToSource"] = bytes.AsSpan().SequenceEqual( doc.OriginalBytes ),
            } );
        } );

        public JsonObject Logs( long since, int limit ) => Run( () => Wire.Success( new JsonObject {
            ["entries"] = AutomationLog.Read( since, Math.Clamp( limit <= 0 ? 100 : limit, 1, 500 ) )
        } ) );
    }
}
