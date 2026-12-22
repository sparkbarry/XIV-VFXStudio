using System.Numerics;
using Hexa.NET.ImGui;

namespace VfxEditor.App;

/// <summary>
/// Buttons a lesson can point at. The code that draws one calls <see cref="Mark"/> right after it with a name; a lesson's step
/// gives that name. Whole panels need no mark: a step names them by their window title.
/// </summary>
internal static class Spots {
    private static readonly Dictionary<string, (Vector2 Min, Vector2 Max, int Frame)> Seen = [];

    /// <summary>The item drawn last is this spot.</summary>
    public static void Mark( string name ) {
        if( ImGui.IsItemVisible() ) Seen[name] = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetFrameCount());
    }

    /// <summary>Where a marked button or a panel is on the screen now; null when it is not in sight.</summary>
    public static unsafe (Vector2 Min, Vector2 Max)? Find( string name ) {
        if( Seen.TryGetValue( name, out var at ) ) return ImGui.GetFrameCount() - at.Frame <= 1 ? (at.Min, at.Max) : null;
        if( !name.Contains( "###" ) ) return null;
        var window = ImGuiP.FindWindowByName( Gui.Window( name ) );
        return window.IsNull || !window.WasActive || window.Hidden ? null : (window.Pos, window.Pos + window.Size);
    }
}
