using System.Runtime.InteropServices;

namespace VfxEditor.Cli.GameTest;

/// <summary>Reads text from the Windows clipboard.</summary>
internal static class Clipboard {
    private const uint UnicodeText = 13;

    /// <summary>The text on the clipboard, or null when there is none.</summary>
    public static string Text() {
        // Another program may be holding it for a moment
        for( var attempt = 0; !OpenClipboard( 0 ); attempt++ ) {
            if( attempt == 10 ) return null;
            Thread.Sleep( 50 );
        }
        try {
            var data = GetClipboardData( UnicodeText );
            var text = data == 0 ? 0 : GlobalLock( data );
            if( text == 0 ) return null;
            try { return Marshal.PtrToStringUni( text ); }
            finally { GlobalUnlock( data ); }
        }
        finally { CloseClipboard(); }
    }

    [DllImport( "user32.dll", SetLastError = true )] private static extern bool OpenClipboard( nint window );
    [DllImport( "user32.dll" )] private static extern bool CloseClipboard();
    [DllImport( "user32.dll" )] private static extern nint GetClipboardData( uint format );
    [DllImport( "kernel32.dll" )] private static extern nint GlobalLock( nint memory );
    [DllImport( "kernel32.dll" )] private static extern bool GlobalUnlock( nint memory );
}
