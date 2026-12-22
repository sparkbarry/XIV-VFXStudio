namespace VfxEditor.App;

/// <summary>What the user's own presets need from the window.</summary>
internal sealed partial class HostUi {
    private EffectShelf Shelf => Presets ??= new( this, new( Preview.Selection ), new( this, Session, Preview.Selection ) );

    /// <summary>The owner of file dialogs.</summary>
    internal nint Window => Hwnd;

    internal void ShowMyPresets() {
        UseWorkspace( 0 );
        ShowPresets( true );
        Shelf.Choose( MyPresets.Title );
    }

    internal byte[]? PreviewPicture( int width, int height ) => Preview.Picture( width, height );
}
