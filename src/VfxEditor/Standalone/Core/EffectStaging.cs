using System;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// How an effect plays in the game: on the character, on its target (both followed) or on the ground where the character
    /// stands, once or over and over. <see cref="Every"/> is the seconds between two starts (null: the plugin's own choice; 0: it goes
    /// on by itself). With <see cref="Stay"/> it goes where the last one was. The plugin's side is EffectStage.cs.
    /// </summary>
    public sealed record EffectStaging( string Place = "self", bool Loop = false, double? Every = null, bool Stay = false ) {
        public const double Shortest = 0.2, Longest = 600;
        /// <summary>The first plugin that knows places and loops.</summary>
        public const string Since = "1.3.0";

        private const int Rate = SkillTimeline.FramesPerSecond;
        /// <summary>An effect that still runs after this is taken for one that goes on by itself.</summary>
        private const int Limit = 60 * Rate;
        /// <summary>By now what still loops is not going to end.</summary>
        private const int Settled = 10 * Rate;

        public static string PlaceOf( string name ) => string.IsNullOrWhiteSpace( name ) ? "self"
            : name.Trim().ToLowerInvariant() is "self" or "target" or "ground" ? name.Trim().ToLowerInvariant() : throw new ArgumentException( $"place {name}: self, target or ground" );

        public void WriteTo( JsonObject request ) {
            if( Every is { } wrong && wrong != 0 && !( wrong >= Shortest && wrong <= Longest ) )
                throw new ArgumentException( $"every: {Shortest} to {Longest} seconds, or 0 / 间隔要在 {Shortest} 到 {Longest} 秒之间，或者 0" );
            if( Place != "self" ) request["place"] = Place;
            if( Loop ) request["loop"] = true;
            if( Loop && Every is { } every ) request["every"] = every;
            if( Stay ) request["stay"] = true;
        }

        /// <summary>A plugin from before places and loops plays the effect once on the character and says nothing of where: the reply then gets a note.</summary>
        public static void NoteOldPlugin( JsonObject request, JsonObject reply ) {
            if( request["place"] == null && request["loop"] == null || reply["played"] == null || reply["place"] != null ) return;
            reply["note"] = $"游戏里的 VFX Studio 插件太旧，只在自己身上播放了一次；换位置和循环需要 {Since} 或更新的插件 / the game's plugin is too old: played once on the character; places and loops need {Since}";
        }

        /// <summary>Seconds until the effect is over, as the preview plays it; 0 when it goes on by itself.</summary>
        public static double SecondsOf( AvfxFile file ) {
            var runtime = new AvfxRuntime( file );
            while( !runtime.Finished ) {
                if( runtime.Time >= Limit || runtime.Time >= Settled && runtime.Endless ) return 0;
                runtime.Step();
            }
            return Math.Max( Shortest, Math.Round( runtime.Time / ( double )Rate, 2 ) );
        }
    }
}
