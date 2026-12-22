using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using VfxEditor.AvfxFormat;
using VfxEditor.Parsing;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Every value of an effect at one moment. Changes that write straight into a file (<see cref="EffectAdjust"/>) become one undo step
    /// with it: take one before, change, and put the difference on the stack. Nodes added or taken away are not covered.
    /// </summary>
    public sealed class EffectState {
        private readonly Dictionary<object, object> Values = new( ReferenceEqualityComparer.Instance );

        public EffectState( AvfxFile file ) => Visit( file.Main );

        /// <summary>Runs a change on an open effect as one undo step; a change that fails leaves the effect as it was.</summary>
        public static bool Change( AvfxFile file, Action change ) {
            var before = new EffectState( file );
            try { change(); }
            catch {
                Put( before.Values );
                throw;
            }
            var after = new EffectState( file );
            var step = new Step( Different( before, after ), Different( after, before ) );
            if( step.Empty ) return false;
            file.Command.AddAndExecute( step ); // done already: the stack only keeps it
            return true;
        }

        private sealed class Step( Dictionary<object, object> before, Dictionary<object, object> after ) : ICommand {
            public bool Empty => before.Count == 0 && after.Count == 0;
            public void Undo() => Put( before );
            public void Redo() => Put( after );
        }

        private static Dictionary<object, object> Different( EffectState from, EffectState to ) => from.Values
            .Where( v => !to.Values.TryGetValue( v.Key, out var other ) || !Same( v.Value, other ) ).ToDictionary( v => v.Key, v => v.Value, ( IEqualityComparer<object> )ReferenceEqualityComparer.Instance );

        private static bool Same( object a, object b ) => a is Array x && b is Array y ? x.Length == y.Length && Enumerable.Range( 0, x.Length ).All( i => x.GetValue( i ) is var v && ( x.GetType().GetElementType()!.IsValueType ? Equals( v, y.GetValue( i ) ) : ReferenceEquals( v, y.GetValue( i ) ) ) ) : Equals( a, b );

        private static void Put( Dictionary<object, object> values ) {
            foreach( var (owner, value) in values ) switch( owner ) {
                case AvfxBase part: part.SetAssigned( ( bool )value ); break;
                case ParsedBase when value != null: ValueOf( owner.GetType() )!.SetValue( owner, value ); break;
                case List<AvfxCurveKey> keys:
                    keys.Clear();
                    keys.AddRange( ( AvfxCurveKey[] )value );
                    break;
                case AvfxVertex vertex: ( ( int[] )value ).CopyTo( vertex.Color, 0 ); break;
            }
        }

        // ===== What there is =====

        private static readonly Dictionary<Type, FieldInfo> ValueFields = [];
        private static readonly Dictionary<Type, FieldInfo[]> Inside = [];

        /// <summary>Where a plain value is kept; null for parts made of others.</summary>
        private static FieldInfo ValueOf( Type type ) {
            if( ValueFields.TryGetValue( type, out var known ) ) return known;
            FieldInfo found = null;
            for( var t = type; t != null && found == null; t = t.BaseType ) if( t.IsGenericType && t.GetGenericTypeDefinition() == typeof( ParsedSimpleBase<> ) ) found = t.GetField( "Value" );
            return ValueFields[type] = found;
        }

        private static bool Holds( Type type ) => typeof( AvfxBase ).IsAssignableFrom( type ) || typeof( ParsedBase ).IsAssignableFrom( type ) || typeof( GenericItem ).IsAssignableFrom( type ) || type == typeof( AvfxSchedulerItem ) || type == typeof( AvfxCurveKey ) || type == typeof( AvfxVertex ) || type == typeof( UiEmitVertex ) || type == typeof( AvfxEmitVertex );

        private static FieldInfo[] FieldsOf( Type type ) {
            if( Inside.TryGetValue( type, out var known ) ) return known;
            var fields = new List<FieldInfo>();
            for( var t = type; t != null && t != typeof( object ); t = t.BaseType )
                fields.AddRange( t.GetFields( BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly ).Where( f => Holds( f.FieldType ) || f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof( List<> ) && Holds( f.FieldType.GetGenericArguments()[0] ) ) );
            return Inside[type] = [.. fields];
        }

        private void Visit( object first ) {
            var waiting = new Stack<object>();
            waiting.Push( first );
            while( waiting.TryPop( out var at ) ) {
                if( Values.ContainsKey( at ) ) continue;
                Values[at] = at switch {
                    AvfxBase part => part.IsAssigned(),
                    ParsedBase when ValueOf( at.GetType() ) is { } value => value.GetValue( at ),
                    List<AvfxCurveKey> keys => keys.ToArray(),
                    AvfxVertex vertex => ( int[] )vertex.Color.Clone(),
                    _ => null,
                };
                if( at is AvfxVertex || at is ParsedBase && ValueOf( at.GetType() ) != null ) continue;
                if( at is IList list ) {
                    foreach( var item in list ) if( item != null ) waiting.Push( item );
                    continue;
                }
                foreach( var field in FieldsOf( at.GetType() ) ) if( field.GetValue( at ) is { } inner ) waiting.Push( inner );
            }
        }
    }
}
