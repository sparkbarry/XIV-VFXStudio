using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>What an AI client is told: how the work goes, when it connects, and how effects are described, when it asks.</summary>
    public static class EffectGuide {
        /// <summary>Sent to every client that connects.</summary>
        public const string Instructions = """
            Editor for Final Fantasy XIV visual effects (.avfx). Nothing here writes to the game; exports are mod packs. Answer in the user's language.

            Changing an effect:
            1. vfx_open it, or vfx_open_project for a .vfxproj (vfx_documents lists what is open), then vfx_look: a row of pictures, and every particle with its name, colour, size, times and speed.
            2. Change it. Colour, size, length, brightness and start of the whole: vfx_adjust. One part: vfx_inspect that particle or emitter, then vfx_set, vfx_curve or vfx_batch; vfx_remove_node takes a part out, its emitter ("from" in vfx_look) with it. How many: CreateInterval (frames between copies) and CreateCount of the emitter, with vfx_curve. Change what was asked for and leave the rest.
            3. vfx_look again: before above, now below, and the differences in numbers. Check them against every point of the request, and that "problems" is empty. vfx_undo and change again until it fits.
            4. Say what changed and what you could not check. The preview is close, not exact, and its colours are matched to the game at night only.

            Making an effect: vfx_list_templates and vfx_make_template or vfx_apply_preset when one fits; otherwise vfx_effect_guide, then vfx_make_effect with a description (vfx_template_spec gives a template's, to start from). Then look and change as above.
            Handing it over: vfx_replace_skill or a game path in "replaces" says what it stands in for; vfx_export_mod writes the pack and runs the checks. vfx_save_project keeps the work to go on with.
            """;

        private static string Path => System.IO.Path.Combine( Plugin.RootLocation ?? AppContext.BaseDirectory, "Files", "effect-format.md" );

        private static string N( float value ) => value.ToString( "0.###", CultureInfo.InvariantCulture );

        /// <summary>The format's document with the lists that only the program knows put in.</summary>
        public static string Format() => File.ReadAllText( Path ).Replace( "\r", "" )
            .Replace( "{shapes}", "### Shapes / 内置形状\n\n" + string.Join( '\n', EffectShapes.All.Select( s => $"- `shape:{s.Id}` {s.Help}. {string.Join( "; ", s.Options.Select( o => $"`{o.Name}` {o.Help} ({N( o.Low )}..{N( o.High )}, {N( o.Value )})" ) )}" ) ) )
            .Replace( "{textures}", "### Generators / 贴图生成器\n\n" + string.Join( '\n', TextureMaker.All.GroupBy( g => g.GroupEn ).Select( g => $"- {g.Key}: {string.Join( ", ", g.Select( t => t.Id ) )}" ) ) );

        /// <summary>Every texture generator with its settings.</summary>
        public static string Textures() => "Written `make:<Generator>?<Setting>=<number>&…`: setting (lowest..highest, usual)\n\n"
            + string.Join( '\n', TextureMaker.All.Select( g => $"- {g.Id} ({g.En}, {g.Zh}): {string.Join( ", ", g.Settings.Select( s => $"{s.Key}{( s.En.Replace( " ", "" ).Equals( s.Key, StringComparison.OrdinalIgnoreCase ) ? "" : $" \"{s.En}\"" )} ({N( s.Min )}..{N( s.Max )}, {N( s.Value )})" ) )}" ) );
    }

    public sealed partial class EditorSession {
        public JsonObject Guide( string topic = "" ) => Run( () => Wire.Success( new JsonObject { ["guide"] = ( topic ?? "" ).Trim().ToLowerInvariant() switch {
            "" or "format" => EffectGuide.Format(), "textures" or "texture" => EffectGuide.Textures(), _ => throw new ArgumentException( "topic: textures, 或留空 / or empty" ) } } ) );
    }
}
