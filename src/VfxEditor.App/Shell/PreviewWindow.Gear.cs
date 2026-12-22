using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

/// <summary>
/// The piece of gear, minion or mount being worked on: it stays on the character while its materials are changed, with the changes
/// on it, and can be looked at alone.
/// </summary>
internal sealed unsafe partial class PreviewWindow {
    /// <summary>What <see cref="ShowThing"/> shows; null when nothing is worked on.</summary>
    public ModelSwap.Thing? Gear { get; private set; }
    /// <summary>The piece without the character.</summary>
    public bool OnlyPiece;
    /// <summary>Whether a file belongs to what is worked on.</summary>
    public Func<string, bool> OfGear = _ => false;

    private bool GearBefore;
    private int GearStamp, GearSeen;
    /// <summary>Asked for, or because without the game there is no character to wear it.</summary>
    private bool GearAlone => Gear is { Creature: false } && Space is MaterialWorkspace && ( OnlyPiece || Dalamud.DataManager == null );

    private SceneProp? worn;
    /// <summary>The character with the gear on, named after the gear's own model: for finding and marking its materials in the picture.</summary>
    private SceneProp? WornGear {
        get {
            if( Gear is not { } thing || Space is not MaterialWorkspace || Caster?.Model is not { } model ) return null;
            if( worn?.Model == model && worn.Name == thing.Key ) return worn;
            return worn = ModelSwap.ModelsFor( thing, CharacterSetup.Current.Race ).FirstOrDefault() is { } source ? new() { Name = thing.Key, Source = source, Model = model } : null;
        }
    }

    /// <summary>The path in the game of what an editor shows: what it replaces, or where it was read from.</summary>
    private static string PathOf( VfxEditor.Automation.IAutomationDocument? doc ) {
        if( doc?.AutomationSummary() is not { } summary ) return "";
        return ( summary["replace"]?.ToString() is { Length: > 0 } replace ? replace : summary["source"]?.ToString() ?? "" ).Replace( '\\', '/' );
    }

    /// <summary>With gear being worked on, its editors do not take the preview: false when the file in front has nothing to do with it.</summary>
    private bool FollowGear( object? front ) {
        if( Gear is not { } thing || Space is not MaterialWorkspace ) return false;
        var model = front == ( object? )Plugin.MdlManager && front != null;
        var material = front == ( object? )Plugin.MtrlManager && front != null;
        if( front != null && !model && !material && front != ( object? )Plugin.ShpkManager ) return false;
        PollMtrlEdits();
        var path = model ? PathOf( Plugin.MdlManager.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null ) )
            : material ? PathOf( Plugin.MtrlManager.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null ) ) : "";
        if( path.Length > 0 && !OfGear( path ) ) return false;
        FrontWas = front;
        if( GearAlone ) {
            if( ( model && path.Length > 0 ? path : MdlMaterials.ModelForMaterial( path ) ?? ModelSwap.ModelsFor( thing, CharacterSetup.Current.Race ).FirstOrDefault() ) is not { } shown ) return true;
            var key = (thing.Key.GetHashCode(), shown, EffectMod.Current?.Source ?? "", MtrlStamp);
            if( key == ModelKey || ModelBytes( shown ) is not { } data ) return true;
            DisplayModelProp( shown, data, key, ModelShown?.Source != shown, liveMtrl: true );
            return true;
        }
        if( ModelShown != null ) PutModelAway();
        // Putting the changes on the character takes a moment, so it waits until a slider rests
        if( MtrlStamp == GearStamp || GearBefore ) return true;
        if( GearSeen != MtrlStamp ) { (GearSeen, GearSettled) = (MtrlStamp, Hexa.NET.ImGui.ImGui.GetTime() + 0.3); return true; }
        if( Hexa.NET.ImGui.ImGui.GetTime() < GearSettled ) return true;
        GearStamp = MtrlStamp;
        if( thing.Creature ) ShowThing( thing, false );
        else CharacterSetup.Current.Apply();
        return true;
    }
    private double GearSettled;
}
