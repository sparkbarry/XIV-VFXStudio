namespace VfxEditor.App;

/// <summary>Everything that leaves the program as a mod goes through the pack.</summary>
internal sealed unsafe partial class HostUi {
    /// <summary>Ctrl+E: to the pack, and from there into a file. The classic interface keeps its own window for it.</summary>
    private void ExportMod() {
        if( !Gui.Modern ) { OpenExport(); return; }
        if( Bench.Current == 4 && Pack is { IsOpen: true, Pack.Empty: false } ) { if( Pack.Free ) Pack.Export(); return; }
        Start?.Dismiss();
        UseWorkspace( 4 );
    }
}
