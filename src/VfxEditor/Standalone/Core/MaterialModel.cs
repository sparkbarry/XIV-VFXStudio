using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VfxEditor.Formats.MdlFormat;
using VfxEditor.Formats.MdlFormat.Vertex;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>Whether the model that wears a material has the vertex data a shader reads.</summary>
    public static class MaterialModel {
        private static readonly Dictionary<string, HashSet<string>> Known = new( StringComparer.OrdinalIgnoreCase );

        /// <summary>What is missing, in words; empty when nothing is, or when the model is not there to ask.</summary>
        /// <param name="material">The material's game path.</param>
        public static List<string> Lacking( ShaderFacts facts, IEnumerable<(uint Id, uint Value)> keys, string material ) {
            if( Has( material ) is not { Count: > 0 } has ) return [];
            return [.. facts.VertexInputs( keys ).Except( has ).Order( StringComparer.Ordinal ).Select( Words )];
        }

        /// <summary>The vertex data every mesh with this material has, by the names shaders use; null when there is no model to be found.</summary>
        private static HashSet<string> Has( string material ) {
            if( string.IsNullOrEmpty( material ) || MdlMaterials.ModelForMaterial( material ) is not { } model ) return null;
            var local = EffectMod.Resolve( model ) ?? GameOverlay.Resolve( model );
            var key = $"{material}|{local ?? model}|{( local == null ? 0 : File.GetLastWriteTimeUtc( local ).Ticks )}";
            if( Known.TryGetValue( key, out var known ) ) return known;
            try {
                var file = ( MdlFile )FormatRegistry.Parse( local != null ? File.ReadAllBytes( local ) : Dalamud.DataManager.GetFile( model ).Data, model, verify: false );
                var name = Path.GetFileName( material );
                var all = ModelGltf.Meshes( file ); // of the most detailed level: the others leave things out
                var meshes = all.Where( m => Path.GetFileName( m.MaterialName ?? "" ).Equals( name, StringComparison.OrdinalIgnoreCase ) ).ToList();
                foreach( var mesh in meshes.Count > 0 ? meshes : all ) {
                    var own = mesh.Format.Elements.Where( e => !e.NoData ).Select( e => Semantic( e.Usage ) + e.UsageIndex );
                    if( known == null ) known = [.. own];
                    else known.IntersectWith( own );
                }
                file.Dispose();
            }
            catch( Exception e ) { Dalamud.Error( e, $"Could not read model {model}" ); }
            return Known[key] = known;
        }

        private static string Semantic( VertexUsage usage ) => usage switch {
            VertexUsage.Position => "POSITION", VertexUsage.BlendWeights => "BLENDWEIGHT", VertexUsage.BlendIndices => "BLENDINDICES", VertexUsage.Normal => "NORMAL",
            VertexUsage.UV => "TEXCOORD", VertexUsage.Tangent2 => "TANGENT", VertexUsage.Tangent1 => "BINORMAL", VertexUsage.Color => "COLOR", _ => usage.ToString().ToUpperInvariant(),
        };

        private static string Words( string semantic ) {
            var (name, index) = (semantic.TrimEnd( '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' ), int.Parse( semantic[semantic.TrimEnd( '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' ).Length..] ) + 1);
            var words = name switch {
                "COLOR" => ("顶点色", "vertex colour"), "TEXCOORD" => ("贴图坐标", "texture coordinates"), "BLENDWEIGHT" => ("骨骼权重", "bone weights"), "BLENDINDICES" => ("骨骼编号", "bone indices"),
                "NORMAL" => ("法线", "normals"), "TANGENT" or "BINORMAL" => ("切线", "tangents"), _ => (name, name),
            };
            return index == 1 ? $"{words.Item1}¦{words.Item2}" : $"第 {index} 组{words.Item1}¦{words.Item2} {index}";
        }
    }
}
