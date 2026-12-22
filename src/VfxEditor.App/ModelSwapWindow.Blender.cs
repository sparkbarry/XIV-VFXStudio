using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// New models sent from Blender: each one is a file that Blender writes over when it is sent again
internal sealed unsafe partial class ModelSwapWindow {
    /// <summary>A model just written by Blender. One that is in use is updated where it is; any other is taken as if it were dropped here.</summary>
    public void FromBlender( string file ) {
        bool Same( string other ) => other.Length > 0 && string.Equals( Path.GetFullPath( other ), Path.GetFullPath( file ), StringComparison.OrdinalIgnoreCase );
        if( New.IsOpen && Same( New.Model ) ) { IsOpen = true; return; } // the panel reads it again by itself
        if( ModelSwap.Swaps.LastOrDefault( s => s.Import != null && Same( s.File ) ) is not { } made ) { Receive( file ); return; }
        (IsOpen, Local) = (true, true); // the page of a thing watches its files
        if( Target?.Key == made.Target.Key ) return;
        (Kind, SourceKind, Target, Source, PickingSource, Query, Status, ListedFor) = (made.Target.Kind, made.Target.Kind, made.Target, null, false, "", "", "");
        Unplaced.Clear();
        Look( made.Target );
    }
}
