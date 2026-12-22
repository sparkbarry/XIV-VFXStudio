#nullable enable
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli;

/// <summary>
/// Descriptions are built on a small effect of the game's. Where there is no game, on a build server, this makes one of the same parts from
/// the editor's own files, so that what is built can be checked as far as that goes: files, timing, colours and the preview, not the game's own settings.
/// </summary>
internal static class EffectStandIn {
    /// <summary>Makes it if the game's is not there. Returns what descriptions are built on, for the reports.</summary>
    public static string Use() {
        if( EffectMod.Resolve( EditorSession.SpecTemplate ) != null ) return "the open mod's effect";
        if( Dalamud.GameFileExists( EditorSession.SpecTemplate ) ) return "the game's effect";
        var session = new EditorSession();
        var id = EffectCommands.Id( EffectCommands.Data( session.Open( Path.Combine( AppContext.BaseDirectory, "Files", "default_vfx.avfx" ) ) ) );
        var file = ( AvfxFile )session.OpenDocuments.First( d => d.Id == id ).File;
        void Set( string path, JsonNode value ) => EffectCommands.Data( session.Set( id, new JsonObject { ["path"] = $"Main.{path}.Value", ["value"] = value } ) );
        new EffectLinks( file ).CreateSet();
        file.Command.ExecuteAutomation( () => file.Import( file.ModelView.GetDefaultPath() ) );
        Set( "Particles[0].Type", "Model" );
        if( file.Main.Particles[0].GetData() is AvfxParticleDataModel shown ) (shown.IsMorph.Value, shown.FresnelType.Value) = (false, VfxEditor.AvfxFormat.Enums.FresnelType.None);
        var model = file.Main.Models[0];
        new EffectLinks( file ).Slots( file.Main.Particles[0] ).First( s => s.Accepts( model ) ).Connect( model );
        new EffectBatch( file, file.Main.Textures.Where( t => t.Parents.Count == 0 ).ToList() ).Delete();
        var folder = Path.Combine( StudioPaths.WorkTempDir, "recipe" );
        Directory.CreateDirectory( folder );
        EditorSession.SpecStandIn = Path.Combine( folder, "stand-in.avfx" );
        File.WriteAllBytes( EditorSession.SpecStandIn, file.ToBytes() );
        return "a stand-in, for want of the game's";
    }
}
