using VfxEditor.Automation;
using VfxEditor.FileManager;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>The gear workspace: the piece worked on in the left column, and the part of it that is open on the right.</summary>
internal sealed unsafe partial class HostUi {
    internal ModelSwap.Thing? GearNow => Swapping?.Chosen;

    internal bool GoToGear( ModelSwap.Thing thing ) {
        if( Swapping == null ) return false;
        Swapping.GoTo( thing );
        return true;
    }

    /// <summary>Opens a material, model or texture of a piece of gear on the right, as it is now, and marks it on the left.</summary>
    public void OpenGearPart( string gamePath ) {
        if( Bench.Current != 2 ) UseWorkspace( 2 );
        OpenSwap();
        Swapping!.Select( gamePath );
        OpenPart( gamePath );
    }

    private void OpenPart( ModelSwap.Part part ) => OpenPart( part.Path );

    private void OpenPart( string gamePath ) {
        if( IsTexture( gamePath ) ) { OpenTexture( gamePath ); return; }
        // Open already, with its changes: that one comes forward
        foreach( var manager in Managers() ) foreach( var doc in DocumentsOf( manager ) ) if( Names( doc, gamePath ) && GoToFile( manager, doc ) ) return;
        // Changes to another part that are not saved stay in a tab of their own
        var editor = FirstManager( Path.GetExtension( gamePath ).ToLowerInvariant() == ".mdl" ? Plugin.MdlManager : Plugin.MtrlManager );
        OpenGameFile( gamePath, newTab: editor != null && DocumentOf( editor ) is IAutomationDocument open && open.AutomationSummary()["unsaved"]?.GetValue<bool>() == true );
    }

    private static IEnumerable<IAutomationDocument> DocumentsOf( FileManagerBase manager ) =>
        ( manager.GetType().GetField( "Documents" )?.GetValue( manager ) as System.Collections.IEnumerable )?.OfType<IAutomationDocument>() ?? [];

    private static IReadOnlySet<string> UnsavedPaths() {
        var found = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
        foreach( var doc in Managers().SelectMany( DocumentsOf ) ) {
            var summary = doc.AutomationSummary();
            if( summary["unsaved"]?.GetValue<bool>() != true ) continue;
            found.Add( summary["replace"]?.ToString() is { Length: > 0 } replace ? replace : summary["source"]?.ToString() ?? "" );
        }
        return found;
    }
}
