using Hexa.NET.ImGui;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Dalamud.Interface.Windowing {
    public interface IWindow {
        string WindowName { get; }
        bool IsOpen { get; set; }
        void DrawInternal();
    }

    /// <summary>Minimal standalone replacement for Dalamud's Window, covering the members VFXEditor uses.</summary>
    public abstract class Window : IWindow {
        public struct WindowSizeConstraints {
            public Vector2 MinimumSize;
            public Vector2 MaximumSize;
        }

        protected Window( string name, ImGuiWindowFlags flags = ImGuiWindowFlags.None, bool forceMainWindow = false ) {
            WindowName = name;
            Flags = flags;
        }

        public string WindowName { get; set; }
        public bool IsOpen { get; set; }
        public bool IsFocused { get; private set; }
        public bool RespectCloseHotkey { get; set; } = true;
        public bool DisableWindowSounds { get; set; }
        public bool ShowCloseButton { get; set; } = true;
        public bool AllowPinning { get; set; }
        public bool AllowClickthrough { get; set; }
        public Vector2? Position { get; set; }
        public ImGuiCond PositionCondition { get; set; }
        public Vector2? Size { get; set; }
        public ImGuiCond SizeCondition { get; set; }
        public WindowSizeConstraints? SizeConstraints { get; set; }
        public bool? Collapsed { get; set; }
        public ImGuiCond CollapsedCondition { get; set; }
        public ImGuiWindowFlags Flags { get; set; }
        public float? BgAlpha { get; set; }
        private int BringToFrontFrames;

        /// <summary>The dock a window starts in (0 = none left); null for windows that stay free.</summary>
        public static Func<Window, uint?> DockTo { get; set; } = _ => null;

        public virtual void Toggle() => IsOpen = !IsOpen;
        public virtual void BringToFront() => BringToFrontFrames = VfxEditor.Standalone.Gui.Modern ? 3 : 1; // a new tab joins its dock a frame late
        public virtual bool DrawConditions() => true;
        public virtual void PreOpenCheck() { }
        public virtual void PreDraw() { }
        public virtual void PostDraw() { }
        public abstract void Draw();
        public virtual void OnOpen() { }
        public virtual void OnClose() { }
        public virtual void Update() { }

        private bool WasOpen;

        public void DrawInternal() {
            PreOpenCheck();
            if( !IsOpen ) {
                if( WasOpen ) { WasOpen = false; OnClose(); }
                return;
            }
            Update();
            if( !DrawConditions() ) return;
            if( !WasOpen ) { WasOpen = true; OnOpen(); }

            PreDraw();
            var dock = VfxEditor.Standalone.Gui.Modern ? DockTo( this ) : null;
            if( dock is > 0 ) ImGui.SetNextWindowDockID( dock.Value, ImGuiCond.FirstUseEver );
            if( dock == null && Position.HasValue ) ImGui.SetNextWindowPos( Position.Value, PositionCondition );
            if( dock == null && Size.HasValue ) ImGui.SetNextWindowSize( Size.Value, SizeCondition );
            if( Collapsed.HasValue ) ImGui.SetNextWindowCollapsed( Collapsed.Value, CollapsedCondition );
            if( SizeConstraints.HasValue ) ImGui.SetNextWindowSizeConstraints( SizeConstraints.Value.MinimumSize, SizeConstraints.Value.MaximumSize );
            if( BgAlpha.HasValue ) ImGui.SetNextWindowBgAlpha( BgAlpha.Value );
            if( BringToFrontFrames > 0 && !VfxEditor.Standalone.Gui.Clicking ) { ImGui.SetNextWindowFocus(); BringToFrontFrames--; }

            var open = IsOpen;
            var name = VfxEditor.Standalone.Gui.Window( WindowName );
            var flags = dock == null ? VfxEditor.Standalone.Gui.Apart( Flags ) : Flags & ~ImGuiWindowFlags.NoDocking;
            VfxEditor.Standalone.Gui.BeforeWindow( WindowName );
            var visible = ShowCloseButton ? ImGui.Begin( name, ref open, flags ) : ImGui.Begin( name, flags );
            VfxEditor.Standalone.Gui.CanClose = ShowCloseButton;
            VfxEditor.Standalone.Gui.AfterWindow( WindowName );
            VfxEditor.Standalone.Gui.CanClose = false;
            if( VfxEditor.Standalone.Gui.ClosedTab == WindowName ) { open = false; VfxEditor.Standalone.Gui.ClosedTab = null; }
            IsFocused = ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows );
            try {
                // Docks can be narrower than the editors' fixed columns, which must not become negative.
                if( visible && ( !ImGui.IsWindowDocked() || ImGui.GetContentRegionAvail().X > 330 ) ) VfxEditor.Standalone.Safely.Draw( WindowName, Draw );
            }
            finally {
                ImGui.End();
            }
            IsOpen = IsOpen && open; // a window that closed itself while drawing (Hide()) stays closed
            PostDraw();
        }
    }

    public class WindowSystem {
        private readonly List<IWindow> windows = [];
        public string Namespace { get; set; }
        public IReadOnlyList<IWindow> Windows => windows;

        public WindowSystem( string imNamespace = null ) { Namespace = imNamespace; }

        public void AddWindow( IWindow window ) {
            if( windows.Exists( x => x.WindowName == window.WindowName ) ) throw new ArgumentException( "A window with this name already exists: " + window.WindowName );
            windows.Add( window );
        }

        public void RemoveWindow( IWindow window ) => windows.Remove( window );
        public void RemoveAllWindows() => windows.Clear();

        public void Draw() {
            foreach( var window in windows.ToArray() ) window.DrawInternal();
        }
    }
}
