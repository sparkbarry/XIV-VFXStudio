using System.Runtime.InteropServices;

namespace VfxEditor.App;

/// <summary>The handful of Win32 calls needed to host one window and run a message loop.</summary>
internal static unsafe partial class Win32 {
    [DllImport( "imm32.dll" )]
    private static extern bool ImmAssociateContextEx( nint window, nint context, uint flags );
    private static readonly Dictionary<nint, bool> InputMethod = [];

    /// <summary>Input methods (Chinese, Japanese…) swallow letter keys, so they are only on while text is being typed.</summary>
    public static void UseInputMethod( nint window, bool on ) {
        if( InputMethod.TryGetValue( window, out var now ) && now == on ) return;
        InputMethod[window] = on;
        ImmAssociateContextEx( window, 0, on ? 0x10u : 0u ); // IACE_DEFAULT brings the window's own back
    }

    [DllImport( "user32.dll", EntryPoint = "SetWindowLongPtrW" )]
    private static extern nint SetWindowLongPtr( nint window, int index, nint value );
    [DllImport( "user32.dll", EntryPoint = "CallWindowProcW" )]
    private static extern nint CallWindowProc( nint proc, nint window, uint message, nuint wParam, nint lParam );
    private static readonly Dictionary<nint, nint> Before = [];
    private static readonly WndProc Typing = ( window, message, wParam, lParam ) => {
        if( message is 0x102 or 0x286 ) { // WM_CHAR, WM_IME_CHAR
            Hexa.NET.ImGui.ImGui.GetIO().AddInputCharacterUTF16( ( ushort )wParam );
            return 0;
        }
        var before = Before[window];
        if( message == 0x82 ) Before.Remove( window ); // WM_NCDESTROY
        return CallWindowProc( before, window, message, wParam, lParam );
    };

    /// <summary>ImGui's own windows take text one byte at a time, which breaks Chinese: they get whole characters here.</summary>
    public static void TakeText( nint window ) {
        if( window == 0 || Before.ContainsKey( window ) ) return;
        Before[window] = GetWindowLongPtr( window, -4 );
        Before[window] = SetWindowLongPtr( window, -4, Marshal.GetFunctionPointerForDelegate( Typing ) );
    }

    [DllImport( "user32.dll", EntryPoint = "GetWindowLongPtrW" )]
    private static extern nint GetWindowLongPtr( nint window, int index );

    [DllImport( "dwmapi.dll" )]
    private static extern int DwmSetWindowAttribute( nint window, int attribute, ref int value, int size );
    private static readonly HashSet<nint> Dark = [];
    [DllImport( "user32.dll" )]
    private static extern nint SendMessage( nint window, uint message, nint wParam, nint lParam );
    [DllImport( "user32.dll" )]
    private static extern bool IsWindow( nint window );

    public static void DarkTitle( nint window ) {
        if( window == 0 || !Dark.Add( window ) ) return;
        Dark.RemoveWhere( w => !IsWindow( w ) );
        foreach( var gone in InputMethod.Keys.Where( w => !IsWindow( w ) ).ToList() ) InputMethod.Remove( gone );
        var on = 1;
        if( DwmSetWindowAttribute( window, 20, ref on, 4 ) != 0 ) DwmSetWindowAttribute( window, 19, ref on, 4 ); // its number before Windows 10 2004
        // A title that is on screen already is only painted anew when it changes between active and not.
        var front = GetForegroundWindow() == window;
        SendMessage( window, 0x86, front ? 0 : 1, 0 );
        SendMessage( window, 0x86, front ? 1 : 0, 0 );
    }

    [DllImport( "user32.dll" )]
    private static extern uint GetWindowThreadProcessId( nint window, out uint process );

    public static bool Ours( nint window ) => window != 0 && GetWindowThreadProcessId( window, out var process ) != 0 && process == ( uint )Environment.ProcessId;

    public delegate nint WndProc( nint hWnd, uint msg, nuint wParam, nint lParam );

    [StructLayout( LayoutKind.Sequential, CharSet = CharSet.Unicode )]
    public struct WNDCLASSEX {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public nint lpszMenuName;
        public nint lpszClassName;
        public nint hIconSm;
    }

    [StructLayout( LayoutKind.Sequential )]
    public struct MSG {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [StructLayout( LayoutKind.Sequential )]
    public struct RECT { public int Left, Top, Right, Bottom; }

    public const uint WM_DESTROY = 0x0002;
    public const uint WM_SIZE = 0x0005;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_QUIT = 0x0012;
    public const uint WM_SETICON = 0x0080;
    public const uint WM_SYSCOMMAND = 0x0112;
    public const uint WM_DPICHANGED = 0x02E0;
    public const uint WM_DROPFILES = 0x0233;
    public const nuint ICON_SMALL = 0, ICON_BIG = 1;
    public const uint IMAGE_ICON = 1;
    public const uint LR_LOADFROMFILE = 0x0010, LR_DEFAULTSIZE = 0x0040, LR_SHARED = 0x8000;
    public const int SM_CXICON = 11, SM_CYICON = 12, SM_CXSMICON = 49, SM_CYSMICON = 50;
    public const int IDI_APPICON = 32512;
    public const uint SC_KEYMENU = 0xF100;
    public const uint CS_HREDRAW = 0x0002, CS_VREDRAW = 0x0001, CS_CLASSDC = 0x0040;
    public const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    public const uint WS_POPUP = 0x80000000;
    public const int CW_USEDEFAULT = unchecked(( int )0x80000000);
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_SHOW = 5;
    public const uint PM_REMOVE = 0x0001;
    public const int IDC_ARROW = 32512;
    public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    [LibraryImport( "user32.dll", EntryPoint = "RegisterClassExW" )]
    public static partial ushort RegisterClassEx( ref WNDCLASSEX wc );

    [LibraryImport( "user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16 )]
    public static partial nint CreateWindowEx( uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param );

    [LibraryImport( "user32.dll", EntryPoint = "DefWindowProcW" )]
    public static partial nint DefWindowProc( nint hWnd, uint msg, nuint wParam, nint lParam );

    [LibraryImport( "user32.dll", EntryPoint = "PeekMessageW" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool PeekMessage( out MSG msg, nint hWnd, uint min, uint max, uint remove );

    [LibraryImport( "user32.dll" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool TranslateMessage( in MSG msg );

    [LibraryImport( "user32.dll", EntryPoint = "DispatchMessageW" )]
    public static partial nint DispatchMessage( in MSG msg );

    [LibraryImport( "user32.dll" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool ShowWindow( nint hWnd, int cmd );

    [LibraryImport( "user32.dll" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool UpdateWindow( nint hWnd );

    [LibraryImport( "user32.dll" )]
    public static partial void PostQuitMessage( int code );

    [LibraryImport( "user32.dll", EntryPoint = "LoadCursorW" )]
    public static partial nint LoadCursor( nint instance, nint name );

    [LibraryImport( "user32.dll", EntryPoint = "LoadImageW" )]
    public static partial nint LoadImageResource( nint instance, nint name, uint type, int cx, int cy, uint flags );

    [LibraryImport( "user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16 )]
    public static partial nint LoadImageFile( nint instance, string name, uint type, int cx, int cy, uint flags );

    [LibraryImport( "user32.dll" )]
    public static partial int GetSystemMetrics( int index );

    [LibraryImport( "user32.dll", EntryPoint = "SendMessageW" )]
    public static partial nint SendMessage( nint hWnd, uint msg, nuint wParam, nint lParam );

    private static nint CachedBigIcon, CachedSmallIcon;
    private static bool IconsLoaded;

    /// <summary>Loads the embedded Vfx app icon (big + small) from Win32 resource #32512 or Assets\app.ico fallback.</summary>
    public static (nint Big, nint Small) LoadAppIcons() {
        if( IconsLoaded ) return (CachedBigIcon, CachedSmallIcon);
        IconsLoaded = true;
        var instance = GetModuleHandle( null );
        int cxBig = Math.Max( 32, GetSystemMetrics( SM_CXICON ) );
        int cyBig = Math.Max( 32, GetSystemMetrics( SM_CYICON ) );
        int cxSm = Math.Max( 16, GetSystemMetrics( SM_CXSMICON ) );
        int cySm = Math.Max( 16, GetSystemMetrics( SM_CYSMICON ) );

        CachedBigIcon = LoadImageResource( instance, IDI_APPICON, IMAGE_ICON, cxBig, cyBig, LR_SHARED );
        CachedSmallIcon = LoadImageResource( instance, IDI_APPICON, IMAGE_ICON, cxSm, cySm, LR_SHARED );

        var icoFile = Path.Combine( AppContext.BaseDirectory, "Assets", "app.ico" );
        if( File.Exists( icoFile ) ) {
            if( CachedBigIcon == 0 ) CachedBigIcon = LoadImageFile( 0, icoFile, IMAGE_ICON, cxBig, cyBig, LR_LOADFROMFILE );
            if( CachedSmallIcon == 0 ) CachedSmallIcon = LoadImageFile( 0, icoFile, IMAGE_ICON, cxSm, cySm, LR_LOADFROMFILE );
        }
        return (CachedBigIcon, CachedSmallIcon);
    }

    /// <summary>Applies the Vfx app icon to a Win32 window (title bar, taskbar, Alt+Tab).</summary>
    public static void ApplyAppIcon( nint hWnd ) {
        if( hWnd == 0 ) return;
        var (big, small) = LoadAppIcons();
        if( big != 0 ) SendMessage( hWnd, WM_SETICON, ICON_BIG, big );
        if( small != 0 ) SendMessage( hWnd, WM_SETICON, ICON_SMALL, small );
    }

    [LibraryImport( "user32.dll" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool DestroyWindow( nint hWnd );

    [LibraryImport( "user32.dll" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool SetWindowPos( nint hWnd, nint after, int x, int y, int cx, int cy, uint flags );

    [LibraryImport( "user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16 )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool SetWindowText( nint hWnd, string text );

    [LibraryImport( "user32.dll" )]
    public static partial short GetAsyncKeyState( int key );

    [LibraryImport( "user32.dll" )]
    public static partial nint GetForegroundWindow();

    [LibraryImport( "user32.dll" )]
    [return: MarshalAs( UnmanagedType.Bool )]
    public static partial bool IsIconic( nint hWnd );

    [LibraryImport( "kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16 )]
    public static partial nint GetModuleHandle( string name );

    [LibraryImport( "shell32.dll" )]
    public static partial void DragAcceptFiles( nint hWnd, [MarshalAs( UnmanagedType.Bool )] bool accept );

    [LibraryImport( "shell32.dll", EntryPoint = "DragQueryFileW" )]
    public static partial uint DragQueryFile( nint hDrop, uint index, char* file, uint size );

    [LibraryImport( "shell32.dll" )]
    public static partial void DragFinish( nint hDrop );

    public static ushort LoWord( nint v ) => ( ushort )( ( long )v & 0xFFFF );
    public static ushort HiWord( nint v ) => ( ushort )( ( ( long )v >> 16 ) & 0xFFFF );
}
