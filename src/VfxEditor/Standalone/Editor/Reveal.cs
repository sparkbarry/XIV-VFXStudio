using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;

namespace VfxEditor.Standalone {
    /// <summary>
    /// Something picked in the preview (a physics chain, a collision shape, a bone), for the editor to go to: for a few frames
    /// the tabs that hold it open themselves and the lists that hold it choose it.
    /// </summary>
    public static class Reveal {
        public static object Target { get; private set; }
        private static int Until;

        public static void Show( object target ) {
            Target = target;
            Until = ImGui.GetFrameCount() + 30;
        }

        /// <summary>The other way round: something was clicked in an editor's list, for the preview to mark.</summary>
        public static event Action<object> Clicked;
        public static void Click( object item ) => Clicked?.Invoke( item );

        public static bool Active => Target != null && ImGui.GetFrameCount() <= Until;

        /// <summary>Opens a tab that holds the target.</summary>
        public static ImGuiTabItemFlags Tab( bool holds ) => Active && holds ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

        public static bool Wants( object item ) => Active && item != null && ReferenceEquals( item, Target );

        /// <summary>Chooses the target in a list that holds it.</summary>
        public static bool Choose<T>( List<T> items, ref T selected ) where T : class {
            if( !Active || Target is not T target || !items.Contains( target ) || selected == target ) return false;
            selected = target;
            return true;
        }
    }
}
