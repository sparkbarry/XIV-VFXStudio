using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace VfxEditor.Standalone.Core {
    /// <summary>Talks to the bridge plugin in the running game (bridge/VfxStudio, "VFX Studio" in Dalamud), over a named pipe on this computer.</summary>
    public static class GameBridge {
        /// <summary>The plugin's pipe; FFXIV_VFX_PIPE names another, so tests never reach a running game.</summary>
        private static string PipeName => Environment.GetEnvironmentVariable( "FFXIV_VFX_PIPE" ) is { Length: > 0 } other ? other : "ffxiv-vfx-bridge";

        public static JsonObject Send( JsonObject request ) {
            using var pipe = new NamedPipeClientStream( ".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly );
            try { pipe.Connect( 700 ); }
            catch( Exception e ) when( e is TimeoutException or IOException ) { throw new ArgumentException( "没有连上游戏：请先启动游戏并启用 VFX Studio 插件 / the game is not running or the bridge plugin is off" ); }
            using var timeout = new CancellationTokenSource( 10_000 );
            pipe.WriteAsync( Encoding.UTF8.GetBytes( request.ToJsonString() + "\n" ), timeout.Token ).AsTask().GetAwaiter().GetResult();
            using var reader = new StreamReader( pipe, Encoding.UTF8 );
            var line = reader.ReadLineAsync( timeout.Token ).AsTask().GetAwaiter().GetResult() ?? throw new IOException( "游戏端断开了连接 / the game closed the connection" );
            var reply = ( JsonObject )JsonNode.Parse( line );
            return reply["ok"]?.GetValue<bool>() == true ? reply : throw new ArgumentException( $"游戏端 / in the game: {reply["error"]}" );
        }

        /// <summary>Applies the files in the game as a temporary mod, in place of what was sent before; then plays <paramref name="play"/> if given (the reply's "playError" says why that did not work).</summary>
        public static JsonObject Push( IEnumerable<ModExport.Item> items, JsonObject play = null ) {
            var files = new JsonObject();
            foreach( var item in items ) files[item.GamePath] = Store( item.GamePath, item.Data );
            var request = new JsonObject { ["command"] = "push", ["files"] = files };
            if( play != null ) request["play"] = play;
            var reply = Send( request );
            if( play != null ) EffectStaging.NoteOldPlugin( play, reply );
            return reply;
        }

        /// <summary>
        /// A file for the game to read, in the system's temporary folder: the settings folder (Roaming) is not always the
        /// one the game sees (an editor started from a packaged app writes its Roaming somewhere else).
        /// </summary>
        private static string Store( string gamePath, byte[] data ) {
            var file = Path.Combine( StudioPaths.GameTempDir, Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( data ) )[..16], Path.GetFileName( gamePath ) );
            Directory.CreateDirectory( Path.GetDirectoryName( file )! );
            if( !File.Exists( file ) ) File.WriteAllBytes( file, data );
            return file;
        }

        /// <summary>
        /// What to play: "effect" (an .avfx), "timeline" (a skill's .tmb, an animation's .pap or a timeline key) or "emote".
        /// <paramref name="staging"/> says where an effect plays and whether it repeats; the other two always play once on the character.
        /// </summary>
        public static JsonObject PlayRequest( string kind, string target, EffectStaging staging = null ) {
            var request = new JsonObject { ["kind"] = kind, ["target"] = target };
            if( kind == "effect" ) staging?.WriteTo( request );
            return request;
        }

        /// <summary>Plays it in the game.</summary>
        public static JsonObject Play( string kind, string target, EffectStaging staging = null ) {
            var request = PlayRequest( kind, target, staging );
            request["command"] = "play";
            var reply = Send( request );
            EffectStaging.NoteOldPlugin( request, reply );
            return reply;
        }

        public static JsonObject Stop() => Send( new JsonObject { ["command"] = "stop" } );

        /// <summary>
        /// Puts a pose (a Brio .pose as text) on the character in the game's group pose, through Brio there; with
        /// <paramref name="release"/> the character is let go again (Brio's pose reset).
        /// </summary>
        public static JsonObject Pose( string json, bool release = false ) => Send( new JsonObject { ["command"] = "pose", ["json"] = json, ["release"] = release } );

        public static JsonObject Status() => Send( new JsonObject { ["command"] = "status" } );

        /// <summary>What the character is made of right now (models, materials, textures… each game path and the file it really is) and the animations it plays.</summary>
        public static JsonObject Character() => Send( new JsonObject { ["command"] = "character" } );

        /// <summary>Action timeline keys containing <paramref name="text"/>.</summary>
        public static JsonObject Timelines( string text ) => Send( new JsonObject { ["command"] = "timelines", ["text"] = text } );
    }
}
