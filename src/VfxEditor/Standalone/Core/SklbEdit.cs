using System;
using System.Collections.Generic;
using System.Linq;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Interop.Havok;
using VfxEditor.Parsing;
using VfxEditor.SklbFormat;
using VfxEditor.SklbFormat.Bones;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Adds, removes and moves the bones of a skeleton file. The layers name bones by number, so they are counted again with every
    /// change of the list; the game wants parents before their children, so a bone that gets a later parent moves behind it. Each call is one undo step.
    /// </summary>
    public sealed class SklbEdit( SklbFile file ) {
        private List<SklbBone> Bones => file.Bones.Bones;

        public static string Free( IEnumerable<SklbBone> bones, string name ) {
            var used = bones.Select( b => b.Name.Value ).ToHashSet();
            var free = name;
            for( var i = 2; used.Contains( free ); i++ ) free = $"{name}_{i}";
            return free;
        }

        /// <summary>A bone and everything that hangs on it.</summary>
        public List<SklbBone> Under( SklbBone bone ) => [.. Bones.Where( b => b == bone || b.IsChildOf( bone ) )];

        public SklbBone Add( SklbBone parent ) {
            var made = new SklbBone( HavokBones.NEW_BONE_ID );
            made.Name.Value = Free( Bones, "j_ex_new" );
            made.Parent = parent;
            file.Command.ExecuteAutomation( () => Order( Bones.Append( made ) ) );
            return made;
        }

        /// <returns>How many bones went.</returns>
        public int Delete( SklbBone bone ) {
            var gone = Under( bone );
            if( gone.Count == Bones.Count ) throw new InvalidOperationException( "骨架里至少要留一根骨骼¦A skeleton needs at least one bone" );
            file.Command.ExecuteAutomation( () => Order( Bones.Except( gone ) ) );
            return gone.Count;
        }

        public void Rename( SklbBone bone, string name ) {
            if( name == bone.Name.Value ) return;
            if( name.Length == 0 ) throw new InvalidOperationException( "骨骼要有名字¦A bone needs a name" );
            if( Bones.Any( b => b != bone && b.Name.Value == name ) ) throw new InvalidOperationException( $"已经有叫 {name} 的骨骼¦There is a bone called {name} already" );
            file.Command.ExecuteAutomation( () => CommandManager.Add( new ParsedSimpleCommand<string>( bone.Name, name ) ) );
        }

        /// <summary>Hangs a bone on another one, or on none. Its own numbers stay, so it goes along with the new parent.</summary>
        /// <returns>Whether bones had to change their order (animations count bones by it).</returns>
        public bool SetParent( SklbBone bone, SklbBone parent ) {
            if( parent == bone.Parent ) return false;
            if( parent == bone || parent?.IsChildOf( bone ) == true ) throw new InvalidOperationException( "不能挂到自己或自己下面的骨骼上¦A bone cannot hang on itself or on one below it" );
            var late = parent != null && Bones.IndexOf( parent ) > Bones.IndexOf( bone );
            file.Command.ExecuteAutomation( () => {
                CommandManager.Add( new SklbBoneParentCommand( bone, parent ) );
                if( !late ) return;
                var moved = Under( bone );
                var rest = Bones.Except( moved ).ToList();
                rest.InsertRange( rest.IndexOf( parent ) + 1, moved );
                Order( rest );
            } );
            return late;
        }

        /// <summary>Puts a bone somewhere else in the list. Its parent stays before it, what hangs on it after it.</summary>
        public void Move( SklbBone bone, int to ) {
            var next = Bones.ToList();
            next.Remove( bone );
            next.Insert( Math.Clamp( to, 0, next.Count ), bone );
            if( next.Select( ( b, i ) => b.Parent != null && next.IndexOf( b.Parent ) > i ).Any( late => late ) ) throw new InvalidOperationException( "骨骼要排在父骨骼后面、子骨骼前面¦A bone comes after its parent and before the bones on it" );
            file.Command.ExecuteAutomation( () => Order( next ) );
        }

        private void Order( IEnumerable<SklbBone> next ) {
            var before = Bones.ToList();
            CommandManager.Add( new ListSetCommand<SklbBone>( Bones, next ) );
            var numbers = Bones.Select( ( b, i ) => (b, i) ).ToDictionary( x => x.b, x => x.i );
            foreach( var layer in file.Layers.All ) {
                var gone = layer.Bones.Where( l => l.Bone.Value >= 0 && l.Bone.Value < before.Count && !numbers.ContainsKey( before[l.Bone.Value] ) ).ToList();
                if( gone.Count > 0 ) CommandManager.Add( new ListSetCommand<VfxEditor.SklbFormat.Layers.SklbLayerBone>( layer.Bones, layer.Bones.Except( gone ) ) );
                foreach( var l in layer.Bones ) if( l.Bone.Value >= 0 && l.Bone.Value < before.Count && numbers[before[l.Bone.Value]] is var now && now != l.Bone.Value )
                    CommandManager.Add( new ParsedSimpleCommand<int>( l.Bone, now ) );
            }
        }
    }
}
