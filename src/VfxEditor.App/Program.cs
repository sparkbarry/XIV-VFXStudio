using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Hexa.NET.ImGui;
using Hexa.NET.ImGui.Backends.D3D11;
using Hexa.NET.ImGui.Backends.Win32;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Host;
using VfxEditor.Standalone.Preview;
using Device = SharpDX.Direct3D11.Device;

namespace VfxEditor.App;

/// <summary>
/// Desktop host: one Win32 window with a D3D11 swap chain, Dear ImGui (Hexa backends), and the upstream editor
/// windows drawn inside it. The editor core shares this D3D11 device for its own preview renderers.
/// </summary>
internal static unsafe class Program {
    private static nint Hwnd;
    private static Device Device;
    /// <summary>The graphics card the window draws with, for problem reports.</summary>
    public static string GpuName { get; private set; } = "?";
    /// <summary>The settings folder in use (--config or the default).</summary>
    public static string ConfigDir { get; private set; } = "";
    private static SwapChain SwapChain;
    private static RenderTargetView BackBufferView;
    private static int PendingWidth, PendingHeight;
    private static Win32.WndProc WndProcDelegate; // kept alive for the lifetime of the window
    private static bool Running = true;
    private static float DpiScale = 1f;
    private static readonly List<string> DroppedFiles = [];
    private static HostUi Ui;

    [STAThread]
    private static int Main( string[] args ) {
        try {
            Run( args );
            return 0;
        }
        catch( Exception e ) {
            var log = Path.Combine( AppContext.BaseDirectory, "crash.log" );
            File.WriteAllText( log, e.ToString() );
            MessageBox( 0, e.Message + "\n\n" + log, "XIV-VFXStudio", 0x10 );
            return 1;
        }
    }

    [DllImport( "user32.dll", CharSet = CharSet.Unicode )]
    private static extern int MessageBox( nint hWnd, string text, string caption, uint type );

    private static readonly List<nint> NativeDependencyHandles = [];

    [DllImport( "kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true )]
    private static extern nint LoadLibraryEx( string fileName, nint file, uint flags );

    private static bool TryLoadNativeDependency( string path ) {
        var handle = LoadLibraryEx( path, 0, 0 );
        if( handle == 0 ) return false;
        NativeDependencyHandles.Add( handle );
        return true;
    }

    private static void CheckNativeDependencies() {
        const uint LoadWithAlteredSearchPath = 0x00000008;
        var nativeDir = Path.Combine( AppContext.BaseDirectory, "runtimes", "win-x64", "native" );
        var implPath = Path.Combine( nativeDir, "ImGuiImpl.dll" );
        if( !File.Exists( implPath ) ) {
            ShowNativeDependencyError( "未找到随程序发布的 ImGuiImpl.dll。请重新下载并完整解压 XIV-VFXStudio。", "https://github.com/sparkbarry/XIV-VFXStudio/releases/latest" );
            Environment.Exit( 1 );
        }

        foreach( var name in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "vulkan-1.dll" } ) {
            var localPath = Path.Combine( AppContext.BaseDirectory, name );
            var systemPath = Path.Combine( Environment.SystemDirectory, name );
            var path = File.Exists( localPath ) ? localPath : systemPath;
            if( !File.Exists( path ) || !TryLoadNativeDependency( path ) ) {
                var isVulkan = name.Equals( "vulkan-1.dll", StringComparison.OrdinalIgnoreCase );
                var dependency = isVulkan ? "Vulkan Runtime (vulkan-1.dll)" : "VC++ 2015–2022 x64 运行库 " + name;
                var url = isVulkan ? "https://vulkan.lunarg.com/sdk/home" : "https://aka.ms/vc14/vc_redist.x64.exe";
                ShowNativeDependencyError( "缺少 " + dependency + "。请安装依赖后重新启动 XIV-VFXStudio。", url );
                Environment.Exit( 1 );
            }
        }

        var impl = LoadLibraryEx( implPath, 0, LoadWithAlteredSearchPath );
        if( impl == 0 ) {
            var error = Marshal.GetLastWin32Error();
            var detail = error == 126
                ? "ImGuiImpl.dll 或它依赖的原生 DLL 无法加载，请确认 VC++ 运行库和 Vulkan Runtime 完整。"
                : $"加载 ImGuiImpl.dll 失败（Windows 错误 {error}）。";
            ShowNativeDependencyError( detail );
            Environment.Exit( 1 );
        }
        NativeDependencyHandles.Add( impl );
    }

    private static void ShowNativeDependencyError( string detail, string downloadUrl = "https://github.com/sparkbarry/XIV-VFXStudio/releases/latest" ) {
        var message = detail + "\n\n是否打开官方页面？\n" + downloadUrl + "\n\n" + AppContext.BaseDirectory;
        if( MessageBox( 0, message, "XIV-VFXStudio — 原生依赖检查", 0x34 ) == 6 ) {
            try { System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( downloadUrl ) { UseShellExecute = true } ); }
            catch( Exception e ) { MessageBox( 0, e.Message, "无法打开下载页面", 0x10 ); }
        }
    }
    private static void Run( string[] args ) {
        CheckNativeDependencies();
        ImGuiImplWin32.EnableDpiAwareness();
        var fixedSize = WindowSize( args );
        CreateWindow( fixedSize );
        CreateDevice();

        // ImGui context first, so the editor core reuses it instead of creating its own.
        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext( context );
        Hexa.NET.ImPlot.ImPlot.SetImGuiContext( context );
        Hexa.NET.ImPlot.ImPlot.CreateContext();
        Hexa.NET.ImPlot.ImPlot.GetInputMap().Pan = ImGuiMouseButton.Middle; // the left button selects
        Hexa.NET.ImGuizmo.ImGuizmo.SetImGuiContext( context );

        var configDir = GetArg( args, "--config" ) ?? Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "VfxEditorStandalone" );
        Directory.CreateDirectory( configDir );
        ConfigDir = configDir;
        var layout = Path.Combine( configDir, "imgui.ini" );
        var firstRun = !File.Exists( layout ) || !File.ReadAllText( layout ).Contains( "[Window][###LivePreview]" ); // the classic windows
        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard | ImGuiConfigFlags.DockingEnable;
        // Windows may leave the main one. A self-test's input is in the main window's own coordinates.
        if( GetArg( args, "--input" ) == null ) io.ConfigFlags |= ImGuiConfigFlags.ViewportsEnable;
        // Upstream was written against Dalamud's ImGui build, which tolerates some API misuse (e.g. SetCursorPos used to
        // grow a window). Recover from such user errors and log them instead of aborting the process.
        io.ConfigErrorRecovery = true;
        io.ConfigErrorRecoveryEnableAssert = false;
        io.ConfigErrorRecoveryEnableDebugLog = true; // at least one reporting channel is required
        io.ConfigErrorRecoveryEnableTooltip = false;
        io.IniFilename = ( byte* )Marshal.StringToHGlobalAnsi( Path.Combine( configDir, "imgui.ini" ) );

        DpiScale = ImGuiImplWin32.GetDpiScaleForHwnd( ( void* )Hwnd );
        if( DpiScale <= 0 ) DpiScale = 1f;
        Fonts.Load( DpiScale );
        Style.Apply( DpiScale );
        global::Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale = DpiScale;

        ImGuiImplWin32.SetCurrentContext( context );
        ImGuiImplD3D11.SetCurrentContext( context );
        ImGuiImplWin32.Init( ( void* )Hwnd );
        ImGuiImplD3D11.Init( new ID3D11DevicePtr( ( ID3D11Device* )Device.NativePointer ), new ID3D11DeviceContextPtr( ( ID3D11DeviceContext* )Device.ImmediateContext.NativePointer ) );

        // Editor core: shares our device, uses our texture service and key state.
        var gamePath = GetArg( args, "--game" ) ?? GameLocator.Find( configDir );
        if( !GameLocator.IsGameDirectory( gamePath ) ) gamePath = null;
        Dalamud.TextureProvider = new D3DTextureProvider( Device );
        var logPath = Path.Combine( configDir, "XIV-VFXStudio.log" );
        File.WriteAllText( logPath, $"=== {DateTime.Now:O}\n" );
        var logLock = new object();
        Dalamud.OnLog += ( level, message ) => { lock( logLock ) File.AppendAllText( logPath, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}\n" ); };
        Dalamud.KeyState.Query = key => ( Win32.GetAsyncKeyState( ( int )key ) & 0x8000 ) != 0 && Win32.Ours( Win32.GetForegroundWindow() );
        Plugin.Initialize( new StandaloneOptions {
            RootLocation = AppContext.BaseDirectory,
            ConfigDirectory = configDir,
            GamePath = gamePath,
            Language = GameLocator.GuessLanguage( gamePath ),
            Headless = false,
            DeviceHandle = Device.NativePointer,
        } );

        // Self-test: a made-up character to pose where there is no game
        global::VfxEditor.Standalone.Preview.StandInBody.On = args.Contains( "--stand-in" ) && gamePath == null;
        if( global::VfxEditor.Standalone.Preview.StandInBody.On ) global::VfxEditor.Standalone.Core.SkillCatalog.Use( global::VfxEditor.Standalone.Preview.StandInBody.Skills() );
        var preview = new PreviewWindow( Device, Hwnd );
        Ui = new HostUi( gamePath, Hwnd, firstRun, preview, DpiScale, args.Contains( "--modern" ) ? true : args.Contains( "--classic" ) ? false : null );
        if( int.TryParse( GetArg( args, "--workspace" ), out var wsIdx ) ) Ui.UseWorkspace( wsIdx );
        var droppedAny = false;
        foreach( var file in args.Where( ( a, i ) => !a.StartsWith( "--" ) && ( i == 0 || args[i - 1] is not ("--penumbra-root" or "--pack" or "--pack-export" or "--slotfx" or "--capture" or "--export" or "--config" or "--game" or "--workspace" or "--size" or "--frames" or "--camera" or "--input" or "--open" or "--skill" or "--set" or "--replace" or "--spec" or "--lights" or "--pose" or "--pose-bone" or "--pose-card" or "--pose-frame" or "--library" or "--lesson") ) && File.Exists( a ) ) ) {
            OpenDropped( file );
            droppedAny = true;
        }
        // --open a|b opens several files
        var opening = 0;
        foreach( var openGame in GetArg( args, "--open" )?.Split( '|', StringSplitOptions.RemoveEmptyEntries ) ?? [] ) {
            if( File.Exists( openGame ) ) OpenDropped( openGame );
            else Ui.OpenGameFile( openGame, newTab: opening > 0 );
            opening++;
        }
        if( args.Contains( "--show-source" ) ) Ui.ShowSourcePicker();
        // Self-test: --capture out.png [--frames N] renders N frames, saves the window image and exits.
        if( args.Contains( "--materials" ) ) Ui.OpenMaterials();
        if( GetArg( args, "--skill" ) is { } skill ) preview.PlaySkill( skill );
        if( GetArg( args, "--set" )?.Split( '=', 2 ) is [var parameter, var value] && Plugin.AvfxManager.Managers.SelectMany( m => m.Documents ).FirstOrDefault( d => d.File != null )?.File is { } edited )
            try { new global::VfxEditor.Automation.EditorParameter( edited, parameter ).Set( edited, new JsonObject { ["value"] = JsonNode.Parse( value ) } ); }
            catch( Exception e ) { Dalamud.Error( e, "--set " + parameter ); } // a wrong path is reported, not a crash
        if( GetArg( args, "--replace" ) is { } pair ) Ui.OpenReplace( pair );
        if( GetArg( args, "--swap" ) is { } swap ) Ui.OpenSwap( swap, true );
        if( GetArg( args, "--spec" ) is { } specs ) foreach( var spec in specs.Split( ';' ) ) Ui.OpenSpec( spec );
        if( args.Contains( "--blender" ) ) Ui.OpenBlender();
        if( args.Contains( "--lesson" ) ) Ui.OpenLessons( GetArg( args, "--lesson" ) ?? "" );
        if( GetArg( args, "--templates" ) is { } template ) Ui.OpenTemplates( template );
        if( GetArg( args, "--lights" ) is { } stage ) Ui.OpenLights( stage );
        if( GetArg( args, "--camera" ) is { } cameraArg && cameraArg.Split( ',' ).Select( v => float.Parse( v, System.Globalization.CultureInfo.InvariantCulture ) ).ToArray() is { Length: 6 } cam )
            preview.SetCamera( new System.Numerics.Vector3( cam[0], cam[1], cam[2] ), cam[3], cam[4], cam[5] );
        if( args.Contains( "--pose" ) ) {
            Ui.OpenPose( GetArg( args, "--pose" ) is { } pose && ( pose.EndsWith( ".json" ) || pose.EndsWith( ".pose" ) ) ? pose : null, GetArg( args, "--pose-bone" ), args.Contains( "--pose-timeline" ) || args.Contains( "--pose-curves" ), args.Contains( "--pose-curves" ), GetArg( args, "--pose-card" ) );
            if( int.TryParse( GetArg( args, "--pose-frame" ), out var poseFrame ) ) Ui.PoseFrame( poseFrame );
        }
        if( args.Contains( "--arrange" ) ) Ui.OpenArrange();
        if( GetArg( args, "--penumbra-root" ) is { } modFolder && Directory.Exists( modFolder ) ) VfxEditor.Standalone.Core.PenumbraLibrary.Override = modFolder; // (self-test)
        if( args.Contains( "--library" ) ) {
            // A folder of its own instead of Penumbra's (self-test)
            if( GetArg( args, "--library" ) is { } root && Directory.Exists( root ) ) VfxEditor.Standalone.Core.PenumbraLibrary.Override = root;
            Ui.OpenLibrary();
        }
        if( args.Contains( "--export" ) ) Ui.OpenExport( GetArg( args, "--export" ) is { } target && target.EndsWith( ".pmp" ) ? target : null );
        if( GetArg( args, "--pack" ) is { } packing ) { // brought in one after another, then written (self-test)
            Ui.UseWorkspace( 4 );
            Ui.OpenPack().Pack.Test( packing.Split( '|', StringSplitOptions.RemoveEmptyEntries ), GetArg( args, "--pack-export" ) );
        }
        if( GetArg( args, "--slotfx" ) is { } slot ) { Ui.UseWorkspace( 4 ); Ui.OpenPack().Slot.OpenProject( slot ); }
        var capturePath = GetArg( args, "--capture" );
        var captureFrames = int.TryParse( GetArg( args, "--frames" ), out var cf ) ? cf : 90;
        var frame = 0;
        InputScript.Drop = OpenDropped;
        var script = GetArg( args, "--input" ) is { } input ? new InputScript( input ) : null;
        Scripted = script != null;
        Ui.WatchMods();
        if( capturePath == null || Projects.Testing != null ) Ui.Projects.StartKeeping();
        if( args.Contains( "--outliner" ) ) Ui.ToggleOutliner();
        if( args.Contains( "--graph" ) ) Ui.OpenGraph();
        if( args.Contains( "--curves" ) ) Ui.OpenCurves();

        var hasStartupTarget = droppedAny || opening > 0
            || args.Contains( "--workspace" ) || args.Contains( "--show-source" ) || args.Contains( "--materials" )
            || args.Contains( "--templates" ) || args.Contains( "--skill" ) || args.Contains( "--replace" ) || args.Contains( "--swap" ) || args.Contains( "--blender" ) || args.Contains( "--lesson" ) || args.Contains( "--spec" )
            || args.Contains( "--lights" ) || args.Contains( "--pose" ) || args.Contains( "--arrange" )
            || args.Contains( "--library" ) || args.Contains( "--export" ) || args.Contains( "--input" )
            || args.Contains( "--pack" ) || args.Contains( "--slotfx" ) || args.Contains( "--outliner" ) || args.Contains( "--graph" ) || args.Contains( "--curves" );
        Ui.ConfigureStartupHub( hasStartupTarget, args.Contains( "--start-page" ), args.Contains( "--first-run" ) );

        Win32.ShowWindow( Hwnd, fixedSize == null ? Win32.SW_SHOWMAXIMIZED : Win32.SW_SHOW );
        Win32.UpdateWindow( Hwnd );

        FrameProfile.On = args.Contains( "--profile" );
        while( Running ) {
            FrameProfile.Frame();
            while( Win32.PeekMessage( out var msg, 0, 0, 0, Win32.PM_REMOVE ) ) {
                Win32.TranslateMessage( msg );
                Win32.DispatchMessage( msg );
                if( msg.message == Win32.WM_QUIT ) Running = false;
            }
            if( !Running ) break;
            Ui.Shared.Work();

            if( Win32.IsIconic( Hwnd ) ) {
                Thread.Sleep( 50 );
                continue;
            }
            if( PendingWidth > 0 && PendingHeight > 0 && ResizeSwapChain( PendingWidth, PendingHeight ) ) PendingWidth = PendingHeight = 0;

            ImGuiImplD3D11.NewFrame();
            ImGuiImplWin32.NewFrame();
            script?.Play( frame );
            ImGui.NewFrame();
            if( Win32.GetForegroundWindow() is var front && Win32.Ours( front ) ) Win32.UseInputMethod( front, ImGui.GetIO().WantTextInput );

            Dalamud.Framework.Tick();
            if( DroppedFiles.Count > 0 ) {
                foreach( var file in DroppedFiles ) OpenDropped( file );
                DroppedFiles.Clear();
            }
            Ui.Draw();

            var imgui = FrameProfile.Now;
            ImGui.Render();
            var ctx = Device.ImmediateContext;
            ctx.OutputMerger.SetRenderTargets( BackBufferView );
            ctx.ClearRenderTargetView( BackBufferView, new SharpDX.Mathematics.Interop.RawColor4( 0.09f, 0.09f, 0.1f, 1f ) );
            ImGuiImplD3D11.RenderDrawData( ImGui.GetDrawData() );
            if( ( ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable ) != 0 ) {
                ImGui.UpdatePlatformWindows();
                ref var windows = ref ImGui.GetPlatformIO().Viewports;
                for( var i = 1; i < windows.Size; i++ ) {
                    var vh = ( nint )windows.Data[i].PlatformHandleRaw;
                    Win32.DarkTitle( vh );
                    Win32.TakeText( vh );
                    Win32.ApplyAppIcon( vh );
                }
                ImGui.RenderPlatformWindowsDefault();
            }
            if( capturePath != null && ++frame == captureFrames ) {
                using( var backBuffer = SwapChain.GetBackBuffer<Texture2D>( 0 ) ) FrameCapture.SavePng( Device, backBuffer, capturePath );
                Running = false;
            }
            FrameProfile.Add( "ImGui render", imgui );
            var present = FrameProfile.Now;
            SwapChain.Present( Environment.GetEnvironmentVariable( "VFX_NOVSYNC" ) == "1" ? 0 : 1, PresentFlags.None );
            FrameProfile.Add( "Present (GPU wait)", present );

            if( Ui.QuitRequested ) Running = false;
        }
        if( FrameProfile.On ) Dalamud.Log( "Profile" + Environment.NewLine + FrameProfile.Report() );

        Ui.Projects.Close();
        Ui.Blender?.Dispose();
        Ui.Shared.Dispose();
        Plugin.Shutdown();
        ImGuiImplD3D11.Shutdown();
        ImGuiImplWin32.Shutdown();
        ImGui.DestroyContext();
        BackBufferView?.Dispose();
        SwapChain?.Dispose();
        Win32.DestroyWindow( Hwnd );
    }

    private static string GetArg( string[] args, string name ) {
        var i = Array.IndexOf( args, name );
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>--size 1920x1080: a window of exactly that size, larger than the screen if need be (self-test).</summary>
    private static (int Width, int Height)? WindowSize( string[] args ) =>
        GetArg( args, "--size" )?.Split( 'x' ) is [var w, var h] && int.TryParse( w, out var width ) && int.TryParse( h, out var height ) && width >= 320 && height >= 240 ? (width, height) : null;

    private static void OpenDropped( string path ) {
        Ui.DismissStartPage();
        if( Ui.DropOnLibrary( path ) ) return;
        if( path.EndsWith( ".pmp", StringComparison.OrdinalIgnoreCase ) ) Ui.OpenMod( path );
        else if( path.EndsWith( ".vfxproj", StringComparison.OrdinalIgnoreCase ) ) Ui.Projects.Open( path );
        else if( path.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) ) Ui.OpenSpec( path );
        else if( new[] { ".wav", ".ogg", ".mp3", ".flac" }.Any( e => path.EndsWith( e, StringComparison.OrdinalIgnoreCase ) ) ) VfxEditor.Standalone.ScdQuick.Drop( path ); // a sound: into the .scd in front
        else if( path.EndsWith( ".gif", StringComparison.OrdinalIgnoreCase ) ) Ui.DropGif( path ); // frames to a sprite sheet on the selected particles
        else if( new[] { ".png", ".dds", ".atex", ".tex" }.Any( e => path.EndsWith( e, StringComparison.OrdinalIgnoreCase ) ) ) {
            if( Ui.DropTextureImage( path ) ) return;
            if( HostUi.IsTexture( path ) ) Ui.OpenTexture( path );
        }
        else Ui.OpenLocalFile( path );
    }

    private static void CreateWindow( (int Width, int Height)? size ) {
        WndProcDelegate = WndProc;
        var instance = Win32.GetModuleHandle( null );
        var className = Marshal.StringToHGlobalUni( "VfxEditorStandalone" );
        var (bigIcon, smallIcon) = Win32.LoadAppIcons();
        var wc = new Win32.WNDCLASSEX {
            cbSize = ( uint )sizeof( Win32.WNDCLASSEX ),
            style = Win32.CS_CLASSDC,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate( WndProcDelegate ),
            hInstance = instance,
            hIcon = bigIcon,
            hIconSm = smallIcon,
            hCursor = Win32.LoadCursor( 0, Win32.IDC_ARROW ),
            lpszClassName = className,
        };
        if( Win32.RegisterClassEx( ref wc ) == 0 ) throw new InvalidOperationException( "RegisterClassEx failed" );
        // A window without a frame is not held to the size of the screen
        Hwnd = size is { } fixedSize
            ? Win32.CreateWindowEx( 0, "VfxEditorStandalone", "XIV-VFXStudio", Win32.WS_POPUP, 0, 0, fixedSize.Width, fixedSize.Height, 0, 0, instance, 0 )
            : Win32.CreateWindowEx( 0, "VfxEditorStandalone", "XIV-VFXStudio", Win32.WS_OVERLAPPEDWINDOW,
                Win32.CW_USEDEFAULT, Win32.CW_USEDEFAULT, 1600, 960, 0, 0, instance, 0 );
        if( Hwnd == 0 ) throw new InvalidOperationException( "CreateWindowEx failed" );
        Win32.ApplyAppIcon( Hwnd );
        Win32.DragAcceptFiles( Hwnd, true );
        Win32.DarkTitle( Hwnd );
    }

    private static void CreateDevice() {
        var desc = new SwapChainDescription {
            BufferCount = 2,
            ModeDescription = new ModeDescription( 0, 0, new Rational( 60, 1 ), Format.R8G8B8A8_UNorm ),
            Usage = Usage.RenderTargetOutput,
            OutputHandle = Hwnd,
            SampleDescription = new SampleDescription( 1, 0 ),
            IsWindowed = true,
            SwapEffect = SwapEffect.Discard,
            Flags = SwapChainFlags.AllowModeSwitch,
        };
        Device.CreateWithSwapChain( DriverType.Hardware, DeviceCreationFlags.BgraSupport, desc, out Device, out SwapChain );
        try {
            using var dxgi = Device.QueryInterface<SharpDX.DXGI.Device>();
            using var adapter = dxgi.Adapter;
            var info = adapter.Description;
            GpuName = $"{info.Description.Trim()} ({info.DedicatedVideoMemory / ( 1024 * 1024 )} MB), {Device.FeatureLevel}";
        }
        catch( Exception e ) { GpuName = $"? ({e.Message})"; }
        using var factory = SwapChain.GetParent<Factory>();
        factory.MakeWindowAssociation( Hwnd, WindowAssociationFlags.IgnoreAltEnter );
        CreateBackBufferView();
    }

    private static void CreateBackBufferView() {
        using var backBuffer = SwapChain.GetBackBuffer<Texture2D>( 0 );
        BackBufferView = new RenderTargetView( Device, backBuffer );
    }

    /// <summary>
    /// The window's new size. Nothing may still point at the old back buffer (the render target bound last frame
    /// included), or DXGI refuses with InvalidCall; then the next frame tries again instead of the program stopping.
    /// </summary>
    private static bool ResizeSwapChain( int width, int height ) {
        var context = Device.ImmediateContext;
        context.OutputMerger.SetRenderTargets( ( SharpDX.Direct3D11.RenderTargetView )null );
        context.ClearState();
        context.Flush();
        BackBufferView?.Dispose();
        BackBufferView = null;
        try {
            SwapChain.ResizeBuffers( 0, width, height, Format.Unknown, SwapChainFlags.None );
            return true;
        }
        catch( SharpDX.SharpDXException e ) {
            Dalamud.Error( $"Resize to {width}x{height} failed, trying again: {e.Message}" );
            return false;
        }
        finally { CreateBackBufferView(); }
    }

    private static bool Scripted; // a self-test is at the controls

    private static nint WndProc( nint hWnd, uint msg, nuint wParam, nint lParam ) {
        if( !Scripted && ImGui.GetCurrentContext().Handle != null && ImGuiImplWin32.WndProcHandler( hWnd, msg, wParam, lParam ) != 0 ) return 1;

        switch( msg ) {
            case Win32.WM_SIZE:
                if( ( uint )wParam != 1 ) { // SIZE_MINIMIZED
                    PendingWidth = Win32.LoWord( lParam );
                    PendingHeight = Win32.HiWord( lParam );
                }
                return 0;
            case Win32.WM_SYSCOMMAND:
                if( ( ( uint )wParam & 0xFFF0 ) == Win32.SC_KEYMENU ) return 0; // no Alt menu
                break;
            case Win32.WM_DROPFILES: {
                var count = Win32.DragQueryFile( lParam == 0 ? ( nint )wParam : ( nint )wParam, 0xFFFFFFFF, null, 0 );
                var buffer = stackalloc char[1024];
                for( uint i = 0; i < count; i++ ) {
                    var len = Win32.DragQueryFile( ( nint )wParam, i, buffer, 1024 );
                    DroppedFiles.Add( new string( buffer, 0, ( int )len ) );
                }
                Win32.DragFinish( ( nint )wParam );
                return 0;
            }
            case Win32.WM_CLOSE:
                Running = false;
                return 0;
            case Win32.WM_DESTROY:
                Win32.PostQuitMessage( 0 );
                return 0;
        }
        return Win32.DefWindowProc( hWnd, msg, wParam, lParam );
    }
}
