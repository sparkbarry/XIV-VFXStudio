using System.Text.Json;

namespace VfxEditor.App;

/// <summary>Where the user has the programs motions come through: RGBMoCap, and Blender for FBX. Shared by the pose window and the import wizard.</summary>
internal static class MocapSettings {
    private static string File => Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "mocap.json" );
    private static bool Loaded;
    private static string? folder, blender;

    public static string? Folder { get { Load(); return folder; } set { Load(); folder = value; Save(); } }
    public static string? Blender { get { Load(); return blender; } set { Load(); blender = value; Save(); } }

    private static void Load() {
        if( Loaded ) return;
        Loaded = true;
        try {
            if( !System.IO.File.Exists( File ) ) return;
            using var document = JsonDocument.Parse( System.IO.File.ReadAllText( File ) );
            if( document.RootElement.TryGetProperty( "folder", out var f ) ) folder = f.GetString();
            if( document.RootElement.TryGetProperty( "blender", out var b ) ) blender = b.GetString();
        }
        catch( Exception ) { } // a damaged file: as if nothing had been chosen
    }

    private static void Save() {
        try { System.IO.File.WriteAllText( File, JsonSerializer.Serialize( new { folder, blender } ) ); }
        catch( Exception ) { }
    }
}
