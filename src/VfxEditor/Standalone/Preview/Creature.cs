using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>A monster, demihuman or weapon with its own skeleton. Codes are like the races': m0001, d0001, w0201.</summary>
    public sealed class Creature {
        public string Code;
        public HavokSkeleton Skeleton;
        public CharacterModel Model;
        public string EidPath;

        private static readonly Dictionary<string, Creature> Known = [];

        /// <summary>The code for what a .pap says it was made for.</summary>
        public static string CodeOf( int type, int id ) => $"{( type is >= 0 and < 4 ? "cmdw"[type] : 'c' )}{id:0000}";
        public static string CodeOf( byte[] pap ) => CodeOf( pap[12], BitConverter.ToUInt16( pap, 10 ) );
        public static bool IsHuman( string code ) => code.StartsWith( 'c' );

        private static string Root( string code ) => $"chara/{code[0] switch { 'm' => "monster", 'd' => "demihuman", 'w' => "weapon", _ => "human" }}/{code}";

        public static string SkeletonPath( string code ) => $"{Root( code )}/skeleton/base/b0001/skl_{code}b0001.sklb";

        public static HavokSkeleton LoadSkeleton( string code ) {
            if( StandInBody.On ) return StandInBody.MakeCreature( code );
            var path = SkeletonPath( code );
            return Read( path ) is { } data ? HavokSkeleton.FromSklb( data, path ) : throw new FileNotFoundException( $"{code} 没有骨架 / no skeleton" );
        }

        /// <summary>Replaced files count, so that a swapped creature shows as it will look.</summary>
        private static byte[] Read( string path ) => CharacterSetup.ReadCharacterFile( path );

        /// <summary>Which body a creature shows with; several share a skeleton.</summary>
        private static readonly Dictionary<string, int> Bodies = [];
        public static void Wear( string code, int body ) {
            Bodies[code] = body;
            Known.Remove( code );
        }
        public static void Forget() => Known.Clear();

        public static Creature Load( string code ) {
            var number = Bodies.GetValueOrDefault( code, 1 );
            if( Known.TryGetValue( code, out var known ) ) return known;
            var skeleton = LoadSkeleton( code );
            var rest = skeleton.WorldMatrices();
            var parts = new List<(CharacterModel, (Matrix4x4, int)[])>();
            var paths = code[0] == 'd' ? new[] { "met", "top", "glv", "dwn", "sho" }.Select( s => $"{Root( code )}/obj/equipment/e{number:0000}/model/{code}e{number:0000}_{s}.mdl" ) : [$"{Root( code )}/obj/body/b{number:0000}/model/{code}b{number:0000}.mdl"];
            foreach( var path in paths ) {
                if( Read( path ) is not { } data ) continue;
                var part = MdlGeometry.FromBytes( data, path );
                parts.Add( (part, [.. part.SkinBones.DefaultIfEmpty( skeleton.Names[0] ).Select( n => skeleton.IndexOf( n ) ).Select( i => (i >= 0 && Matrix4x4.Invert( rest[i], out var inverse ) ? inverse : Matrix4x4.Identity, i) )]) );
            }
            return Known[code] = new Creature {
                Code = code, Skeleton = skeleton, Model = CharacterModel.Assemble( parts, rest, [] ), EidPath = $"{Root( code )}/skeleton/base/b0001/eid_{code}b0001.eid",
            };
        }
    }
}
