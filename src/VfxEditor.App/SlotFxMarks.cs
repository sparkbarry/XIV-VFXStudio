using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>How a SlotFX mod's files are shown wherever a mod is listed: what can be edited, what is read-only and why.</summary>
internal static class SlotFxMarks {
    /// <summary>A card over the list; nothing for an ordinary mod.</summary>
    public static void Card( SlotFxMod? slot ) {
        if( slot == null ) return;
        Modern.Card( "##slotfx", () => {
            Modern.Chip( slot.About, Modern.Orchid, FontAwesomeIcon.Star );
            ImGui.SameLine();
            Modern.Chip( $"{slot.EditableCount} 个特效可改¦{slot.EditableCount} editable effects", slot.EditableCount > 0 ? Modern.Green : Modern.Grey, FontAwesomeIcon.PencilAlt );
            ImGui.SameLine();
            Modern.Chip( $"{slot.Files.Count - slot.EditableCount} 个文件只读¦{slot.Files.Count - slot.EditableCount} read-only files", Modern.Grey, FontAwesomeIcon.Lock );
            Modern.Hint( FontAwesomeIcon.InfoCircle, "SlotFX 的文件互相校验，改一个就可能整个失效，所以只读。只读的文件能打开看，但改动存不回去。¦SlotFX's files check each other: changing one can break the mod, so they are read-only. They can be opened to look at, but changes are not saved back." );
            Modern.Hint( FontAwesomeIcon.Star, slot.Advice, Modern.Orchid );
        }, 0, Modern.Orchid );
        ImGui.Spacing();
    }

    /// <summary>A pencil or a lock.</summary>
    public static (FontAwesomeIcon Icon, Vector4 Colour) Mark( bool editable ) => editable ? (FontAwesomeIcon.PencilAlt, Modern.Green) : (FontAwesomeIcon.Lock, Modern.Grey);

    /// <summary>For the tooltip of a file.</summary>
    public static string Tip( SlotFxMod slot, string file ) => slot.Editable( file ) ? Gui.T( "可改：这是普通特效，不属于 SlotFX 的容器¦Editable: an ordinary effect, not part of SlotFX's container" ) : slot.Why( file );
}
