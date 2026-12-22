using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

/// <summary>One option of a mod being packed, shown with its own files and none of the other changes.</summary>
internal sealed unsafe partial class PreviewWindow {
    /// <summary>An effect that plays without being open in an editor.</summary>
    private AvfxFile? Alone;
    private bool OnOption;
    /// <summary>The options to choose from are beside the preview.</summary>
    public bool OptionsAtLeft;

    /// <summary>
    /// Shows a mod's file where it is used: gear worn, an effect in its skill or by itself. Says what is shown, "" when there is no way to.
    /// </summary>
    /// <param name="files">Every file that counts, by game path; none for the game as it is.</param>
    public string ShowOption( IReadOnlyDictionary<string, string> files, string main, ModelSwap.Thing? thing ) {
        EndOption();
        EffectMod.Show( files );
        (OnOption, FrontWas) = (true, Gui.ShownEditor?.Group);
        if( ModelShown != null ) PutModelAway();
        if( thing != null ) {
            ShowThing( thing, false );
            // Without the game there is no character to wear it: the model by itself
            if( Dalamud.DataManager == null && ModelSwap.ModelsFor( thing, CharacterSetup.Current.Race ).FirstOrDefault() is { } alone && ModelBytes( alone ) is { } model ) DisplayModelProp( alone, model, default, true, liveMtrl: true );
            return thing.Name;
        }
        var name = System.IO.Path.GetFileName( main );
        switch( System.IO.Path.GetExtension( main ) ) {
            case ".avfx":
                if( SkillIndex.ForEffect( main )?.FirstOrDefault() is { } owner ) { PlaySkill( owner.Timeline ); return owner.Name; }
                if( BytesOf( main ) is not { } data ) return "";
                try { Alone = ( AvfxFile )FormatRegistry.Parse( data, main, verify: false ); }
                catch( Exception e ) { Dalamud.Error( e, "Option preview" ); return ""; }
                Playing = true;
                return name;
            case ".tmb" when SkillTimeline.IsSkill( main ):
                PlaySkill( main );
                return name;
            case ".pap" when BytesOf( main ) is { } pap:
                PlayClip( pap, 0, name );
                return name;
            default: return "";
        }
    }

    /// <summary>Back to what is open in the editors.</summary>
    public void EndOption() {
        if( !OnOption ) return;
        OnOption = false;
        EffectMod.Show( null );
        Alone?.Dispose();
        Alone = null;
        if( Gear != null ) ShowThing( null, false );
        if( ModelShown != null ) PutModelAway();
        CloseSkill();
    }

    /// <summary>The option stays in the preview until another editor comes to the front.</summary>
    private bool StaysOnOption( object? front ) {
        if( !OnOption ) return false;
        if( front == FrontWas ) return true;
        EndOption();
        return false;
    }

    private static byte[]? BytesOf( string path ) {
        var local = EffectMod.Resolve( path );
        return local != null && System.IO.File.Exists( local ) ? System.IO.File.ReadAllBytes( local ) : Dalamud.GameFileExists( path ) ? Dalamud.DataManager.GetFile( path )?.Data : null;
    }
}
