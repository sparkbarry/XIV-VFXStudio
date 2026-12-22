using System.Numerics;
using System.Text.Json;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Preview;
using Device = SharpDX.Direct3D11.Device;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The preview's light (the colours the game shows) and quality: their settings, and keeping the picture fast.</summary>
internal sealed class PreviewLookPanel {
    private sealed class Settings {
        public string Light { get; set; } = "";
        public bool AutoQuality { get; set; } = !Capturing; // pictures of the interface are taken at full size unless asked otherwise
    }

    private static readonly bool Capturing = Environment.GetCommandLineArgs().Contains( "--capture" );
    private static readonly string FilePath = Path.Combine( Dalamud.PluginInterface.ConfigDirectory.ToString(), "preview.json" );
    private readonly PreviewRenderer Renderer;
    private readonly PreviewQuality Quality = new();
    private readonly GpuTimer Timer;

    public PreviewLookPanel( Device device, PreviewRenderer renderer ) {
        Renderer = renderer;
        Timer = new( device );
        var saved = new Settings();
        try { if( File.Exists( FilePath ) ) saved = JsonSerializer.Deserialize<Settings>( File.ReadAllText( FilePath ) ) ?? saved; }
        catch( Exception e ) when( e is JsonException or IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "Preview settings" ); }
        Renderer.Look = saved.Light == "off" ? null : GameLook.All.FirstOrDefault( l => l.Id == saved.Light ) ?? GameLook.Default;
        Quality.Automatic = saved.AutoQuality;
    }

    private void Save() {
        if( Capturing ) return;
        try { File.WriteAllText( FilePath, JsonSerializer.Serialize( new Settings { Light = Renderer.Look?.Id ?? "off", AutoQuality = Quality.Automatic }, new JsonSerializerOptions { WriteIndented = true } ) ); }
        catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "Preview settings" ); }
    }

    /// <summary>Draws the picture for a place of this size, smaller when the graphics card cannot keep up.</summary>
    public void Render( Vector2 size, Action render ) {
        while( Timer.Read() is { } ms ) Quality.Add( ms );
        Renderer.Resize( ( int )( size.X * Quality.Scale ), ( int )( size.Y * Quality.Scale ) );
        Timer.Begin();
        try { render(); }
        finally { Timer.End(); }
    }

    private const string AsInFile = "文件原色¦As in the file";
    private static string Name( string light, bool measured ) {
        var (zh, en) = (light.Split( '¦' )[0], light.Split( '¦' )[1].ToLowerInvariant());
        return measured ? $"游戏里（{zh}）¦In the game, {en}" : $"游戏里（{zh}，还没有测量）¦In the game, {en} (not measured yet)";
    }

    /// <summary>The choices, in the surroundings menu.</summary>
    public void Draw() {
        ImGui.SetNextItemWidth( 220 * ImGuiHelpers.GlobalScale );
        if( Gui.BeginCombo( "特效颜色¦Effect colours", Renderer.Look is { } shown ? Name( shown.Title, true ) : AsInFile ) ) {
            foreach( var (id, title) in GameLook.Lights ) {
                var look = GameLook.All.FirstOrDefault( l => l.Id == id );
                if( look == null ) ImGui.BeginDisabled();
                if( Gui.Selectable( Name( title, look != null ), look != null && Renderer.Look == look ) ) { Renderer.Look = look; Save(); }
                if( look == null ) ImGui.EndDisabled();
            }
            if( Gui.Selectable( AsInFile, Renderer.Look == null ) ) { Renderer.Look = null; Save(); }
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "游戏会提亮特效的中间调，并让纯色变淡。这里按游戏里量到的颜色显示；文件里的数值不变。¦The game brightens the middle tones of effects and makes pure colours paler. This shows them as measured in the game; the file's values stay the same." );
        var automatic = Quality.Automatic;
        if( Gui.Checkbox( "显卡跟不上时降低清晰度¦Lower the resolution when the graphics card cannot keep up", ref automatic ) ) { Quality.Automatic = automatic; Save(); }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"画 3D 画面超过 {PreviewQuality.Budget:0} 毫秒时降到 75% 或 50%，变快后自动恢复。现在用了 {Quality.Milliseconds:0.0} 毫秒。¦Goes to 75% or 50% when the 3D picture takes more than {PreviewQuality.Budget:0} ms, and back once it is faster. It takes {Quality.Milliseconds:0.0} ms now." );
    }

    /// <summary>Says so in the status line when the picture is drawn smaller.</summary>
    public void DrawStatus() {
        if( Quality.Scale >= 1 ) return;
        ImGui.SameLine();
        Gui.TextDisabled( $" · 清晰度 {Quality.Scale * 100:0}%¦ · resolution {Quality.Scale * 100:0}%" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "显卡跟不上，预览自动降低了清晰度。可以在“环境”里关掉。¦The graphics card could not keep up, so the preview is drawn at a lower resolution. Switch this off under Surroundings." );
    }

    public void Dispose() => Timer.Dispose();
}
