using System.Text.Json.Nodes;

namespace VfxEditor.App;

/// <summary>The blender.exe the user picked, for FBX files; null while the usual places do. Kept with the mocap settings, where it always was.</summary>
internal static class BlenderPath {
    private static string Settings => Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "mocap.json" );
    private static string? chosen;
    private static bool read;

    private static JsonObject Read() {
        try { return File.Exists( Settings ) && JsonNode.Parse( File.ReadAllText( Settings ) ) is JsonObject saved ? saved : []; }
        catch( Exception ) { return []; }
    }

    public static string? Chosen {
        get {
            if( !read ) (chosen, read) = (Read()["blender"]?.ToString(), true);
            return chosen;
        }
        set {
            (chosen, read) = (value, true);
            var all = Read();
            all["blender"] = value;
            try { File.WriteAllText( Settings, all.ToJsonString() ); }
            catch( Exception e ) { global::VfxEditor.Dalamud.Error( e, "Could not keep where Blender is" ); }
        }
    }
}
