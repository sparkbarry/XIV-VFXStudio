using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using VfxEditor.Parsing.String;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Collision.Capsule;
using VfxEditor.PhybFormat.Collision.Ellipsoid;
using VfxEditor.PhybFormat.Collision.NormalPlane;
using VfxEditor.PhybFormat.Collision.Sphere;
using VfxEditor.PhybFormat.Collision.ThreePointPlane;
using VfxEditor.PhybFormat.Simulator;
using VfxEditor.PhybFormat.Simulator.Attract;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.PhybFormat.Simulator.Connector;
using VfxEditor.PhybFormat.Simulator.Pin;
using VfxEditor.PhybFormat.Simulator.PostAlignment;
using VfxEditor.PhybFormat.Simulator.Spring;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Everything in a physics file as one flat list: what moves (chains), what is in its way (collision shapes of every kind),
    /// and the rest. The left and right of a pair are one row.
    /// </summary>
    public static class PhybParts {
        public enum Shape { None, Capsule, Sphere, Ellipsoid, NormalPlane, ThreePointPlane }

        /// <summary>One line of the list. Twin: the same on the other side of the body, or null.</summary>
        public sealed record Row( object Part, object Twin, string Name, string Area ) {
            public bool Holds( object part ) => part != null && ( ReferenceEquals( Part, part ) || ReferenceEquals( Twin, part ) );
        }

        public static readonly (Shape Shape, string Name)[] Kinds = [
            (Shape.Capsule, "胶囊¦Capsule"), (Shape.Sphere, "球¦Sphere"), (Shape.Ellipsoid, "椭球¦Ellipsoid"), (Shape.NormalPlane, "平面¦Plane"), (Shape.ThreePointPlane, "三点平面¦Three-point plane"),
        ];

        public static Shape ShapeOf( object part ) => part switch {
            PhybCapsule => Shape.Capsule, PhybSphere => Shape.Sphere, PhybEllipsoid => Shape.Ellipsoid, PhybNormalPlane => Shape.NormalPlane, PhybThreePointPlane => Shape.ThreePointPlane, _ => Shape.None,
        };

        /// <summary>Parts of the body, in the order they are listed, by how the bones are called.</summary>
        private static readonly (string Name, string Pattern)[] Areas = [
            ("头发¦Hair", @"^j_kami|^j_ex_h\d"), ("耳朵¦Ears", @"^j_mimi|^j_zera|^n_ear"), ("头饰¦Headgear", @"^j_ex_met"), ("脸¦Face", @"^j_f_|^j_ago"), ("胸部¦Chest", @"^j_mune"),
            ("裙摆¦Skirt", @"^j_sk_"), ("尾巴¦Tail", @"^n_sippo|^j_sippo"), ("上衣¦Top", @"^j_ex_top"), ("武器¦Weapon", @"buki"),
        ];
        public const string Elsewhere = "其他部位¦Elsewhere";

        public static string AreaOf( string bone ) => Areas.FirstOrDefault( a => Regex.IsMatch( bone ?? "", a.Pattern, RegexOptions.IgnoreCase ) ).Name ?? Elsewhere;

        private static readonly Regex Side = new( "_([lr])(?=$|_)" );
        /// <summary>The name on the other side of the body; the same name when it has no side.</summary>
        public static string Opposite( string name ) => Side.Replace( name ?? "", m => m.Groups[1].Value == "l" ? "_r" : "_l" );
        private static string Both( string name ) => Side.Replace( name, "_l/r" );

        /// <summary>The names of the bones a shape hangs on (the start and the end of a capsule).</summary>
        public static ParsedPaddedString[] Bones( object part ) => part switch {
            PhybCapsule c => [c.StartBone, c.EndBone], PhybSphere s => [s.Bone], PhybEllipsoid e => [e.Bone], PhybNormalPlane p => [p.Bone], PhybThreePointPlane p => [p.Bone],
            PhybChain c => [.. c.Nodes.Select( n => n.BoneName )], PhybAttract a => [a.BoneName], PhybPin p => [p.BoneName], _ => [],
        };

        public static ParsedPaddedString NameField( object part ) => part switch {
            PhybCapsule c => c.Name, PhybSphere s => s.Name, PhybEllipsoid e => e.Name, PhybNormalPlane p => p.Name, PhybThreePointPlane p => p.Name, _ => null,
        };

        public static string NameOf( object part ) => part is PhybChain chain ? chain.Nodes.FirstOrDefault()?.BoneName.Value is { Length: > 0 } root ? root : "（空骨链）¦(empty chain)" : NameField( part )?.Value ?? "";

        // ===== The rows =====

        public static IEnumerable<object> ShapesOf( PhybFile file ) => file.Collision.Capsules.Cast<object>().Concat( file.Collision.Spheres ).Concat( file.Collision.Ellipsoids ).Concat( file.Collision.NormalPlanes ).Concat( file.Collision.ThreePointPlanes );
        public static IEnumerable<PhybChain> ChainsOf( PhybFile file ) => file.Simulation.Simulators.SelectMany( s => s.Chains );

        private static bool Paired( object a, object b ) {
            if( ReferenceEquals( a, b ) || a.GetType() != b.GetType() ) return false;
            var bones = Bones( a ).Select( x => x.Value ).ToList();
            var there = Bones( b ).Select( x => x.Value ).ToList();
            // A chain that hangs in the middle has no other side
            return bones.Count > 0 && bones.Any( x => Opposite( x ) != x ) && bones.Select( Opposite ).SequenceEqual( there );
        }

        /// <summary>Pairs up left and right. Several shapes may hang on the same bones, so shapes also go by their names.</summary>
        private static List<Row> Pair( IEnumerable<object> parts, Func<object, string> area ) {
            var all = parts.ToList();
            var done = new HashSet<object>( ReferenceEqualityComparer.Instance );
            var rows = new List<Row>();
            foreach( var part in all ) {
                if( done.Contains( part ) ) continue;
                var name = NameOf( part );
                var others = all.Where( o => !done.Contains( o ) && Paired( part, o ) ).ToList();
                var twin = others.Find( o => NameOf( o ) == Opposite( name ) );
                // Named without a side: only when there is no doubt which one it is
                if( twin == null && others.Count == 1 && all.Count( o => Paired( others[0], o ) ) == 1 ) twin = others[0];
                done.Add( part );
                if( twin != null ) done.Add( twin );
                // The left one stands for both
                var (first, second) = twin != null && Side.Match( Bones( part ).Select( b => b.Value ).FirstOrDefault( b => Opposite( b ) != b ) ?? "" ).Groups[1].Value == "r" ? (twin, part) : (part, twin);
                rows.Add( new( first, second, twin != null && Opposite( name ) == NameOf( twin ) && name != NameOf( twin ) ? Both( name ) : NameOf( first ), area( first ) ) );
            }
            return rows;
        }

        public static List<Row> Chains( PhybFile file ) {
            var rows = Pair( ChainsOf( file ), c => AreaOf( NameOf( c ) ) );
            var order = Areas.Select( a => a.Name ).Append( Elsewhere ).ToList();
            return [.. rows.OrderBy( r => order.IndexOf( r.Area ) )];
        }

        public static List<Row> Shapes( PhybFile file ) => Pair( ShapesOf( file ), _ => "" );

        public static object TwinOf( PhybFile file, object part ) => ( part is PhybChain ? Chains( file ) : Shapes( file ) ).Find( r => r.Holds( part ) ) is { Twin: not null } row ? ReferenceEquals( row.Part, part ) ? row.Twin : row.Part : null;

        // ===== What there is little of =====

        public enum Extra { Simulator, Connector, Spring, Attract, Pin, PostAlignment, Extended, Header }

        public static readonly (Extra Kind, string Name)[] Extras = [
            (Extra.Simulator, "模拟器¦Simulator"), (Extra.Connector, "连接器¦Connector"), (Extra.Spring, "弹簧¦Spring"), (Extra.Attract, "吸引¦Attract"), (Extra.Pin, "固定点¦Pin"), (Extra.PostAlignment, "后对齐¦Post alignment"),
            (Extra.Extended, "扩展物理 Ephb¦Extended physics (Ephb)"), (Extra.Header, "文件头¦File header"),
        ];

        /// <summary>The rest of the file: its simulators, what joins and holds chains, the extended block, the header.</summary>
        public static List<(Extra Kind, object Part, string Name)> Others( PhybFile file ) {
            var found = new List<(Extra, object, string)>();
            var simulators = file.Simulation.Simulators;
            for( var i = 0; i < simulators.Count; i++ ) {
                var s = simulators[i];
                var number = simulators.Count > 1 ? $" {i + 1}" : "";
                string Point( int chain, int node ) => $"{( chain >= 0 && chain < s.Chains.Count ? NameOf( s.Chains[chain] ) : $"? {chain}" )} · {node}";
                found.Add( (Extra.Simulator, s, $"模拟器{number}（{s.Chains.Count} 条骨链）¦Simulator{number} ({s.Chains.Count} chains)") );
                found.AddRange( s.Connectors.Select( c => (Extra.Connector, ( object )c, $"{Point( c.ChainId1.Value, c.NodeId1.Value )} — {Point( c.ChainId2.Value, c.NodeId2.Value )}") ) );
                found.AddRange( s.Springs.Select( c => (Extra.Spring, ( object )c, $"{Point( c.ChainId1.Value, c.NodeId1.Value )} — {Point( c.ChainId2.Value, c.NodeId2.Value )}") ) );
                found.AddRange( s.Attracts.Select( c => (Extra.Attract, ( object )c, $"{Point( c.ChainId.Value, c.NodeId.Value )} → {c.BoneName.Value}") ) );
                found.AddRange( s.Pins.Select( c => (Extra.Pin, ( object )c, $"{Point( c.ChainId.Value, c.NodeId.Value )} → {c.BoneName.Value}") ) );
                found.AddRange( s.PostAlignments.Select( c => (Extra.PostAlignment, ( object )c, $"{Point( c.ChainId.Value, c.NodeId.Value )} · {c.CollisionName.Value}") ) );
            }
            if( file.Extended?.Table != null ) found.Add( (Extra.Extended, file.Extended, "扩展物理 Ephb¦Extended physics (Ephb)") );
            found.Add( (Extra.Header, file, "文件头：版本和类型¦File header: version and type") );
            return found;
        }

        /// <summary>The simulator a part belongs to.</summary>
        public static PhybSimulator SimulatorOf( object part ) => part switch {
            PhybSimulator s => s, PhybChain c => c.Simulator, PhybConnector c => c.Simulator, PhybSpring c => c.Simulator, PhybAttract c => c.Simulator, PhybPin c => c.Simulator, PhybPostAlignment c => c.Simulator, _ => null,
        };

        public static bool Contains( PhybFile file, object part ) => part switch {
            null => false, PhybChain c => ChainsOf( file ).Contains( c ), _ when ShapeOf( part ) != Shape.None => file.Collision.Holds( part ), _ => Others( file ).Exists( o => ReferenceEquals( o.Part, part ) ),
        };

        // ===== Who keeps off what =====

        /// <summary>The names of the shapes a chain keeps off.</summary>
        public static IEnumerable<string> AvoidedBy( PhybChain chain ) => chain.Simulator.CollisionObjects.Take( 32 ).Where( ( _, i ) => chain.Nodes.Exists( n => ( n.CollisionFlag.Value & 1u << i ) != 0 ) ).Select( c => c.CollisionName.Value );

        /// <summary>What lights up with a part: the shapes a chain keeps off, or the chains that keep off a shape.</summary>
        public static HashSet<object> Related( PhybFile file, object part ) {
            var found = new HashSet<object>( ReferenceEqualityComparer.Instance );
            if( part is PhybChain chain ) {
                var names = AvoidedBy( chain ).ToHashSet();
                foreach( var shape in ShapesOf( file ) ) if( names.Contains( NameOf( shape ) ) ) found.Add( shape );
            }
            else if( ShapeOf( part ) != Shape.None ) {
                foreach( var c in ChainsOf( file ) ) if( AvoidedBy( c ).Contains( NameOf( part ) ) ) found.Add( c );
            }
            return found;
        }
    }
}
