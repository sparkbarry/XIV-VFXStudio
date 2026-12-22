using Lumina.Excel.Sheets;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli {
    /// <summary>
    /// The mods to look at in the game, each made the way a user's model is: a glTF file turned into a .mdl. The first is a box on the
    /// head bone; the second a garment of the game, taken out to glTF and made anew, on another garment's place. Both need the game's files.
    /// </summary>
    internal static class ModelTestMod {
        private static bool Exists( string path ) => global::VfxEditor.Dalamud.GameFileExists( path );
        private static string OwnModel( ModelSwap.Thing t ) => ModelSwap.ModelsFor( t, "c0101" ).FirstOrDefault( p => Path.GetFileName( p ).StartsWith( "c0101" ) );
        private static string OwnMaterial( ModelSwap.Thing t ) => ModelSwap.Parts( t ).FirstOrDefault( p => p.Role == "material" && p.Data != null )?.Name;

        /// <summary>Plain gear that every race, sex and job can wear, the easiest to come by first.</summary>
        private static IEnumerable<ModelSwap.Thing> Easy( string kind ) {
            var items = global::VfxEditor.Dalamud.DataManager.GetExcelSheet<Item>();
            return ModelSwap.All().Where( t => t.Kind == kind ).Select( t => (Thing: t, Item: items.GetRow( t.Id )) )
                .Where( x => x.Item is { EquipRestriction.RowId: 1, ClassJobCategory.RowId: 1, LevelEquip: 1, PriceMid: > 0 } )
                .OrderBy( x => x.Item.PriceMid ).Select( x => x.Thing ).DistinctBy( t => t.Key ).Where( t => OwnModel( t ) != null && OwnMaterial( t ) != null );
        }

        public static int Run( string output, string item, bool garment ) {
            if( global::VfxEditor.Dalamud.DataManager == null ) throw new InvalidOperationException( "要在装了游戏的电脑上生成¦This has to be made where the game is installed" );
            var kind = garment ? "body" : "head";
            var target = item != null ? ModelSwap.Find( kind, item ) : Easy( kind ).FirstOrDefault() ?? throw new InvalidOperationException( "没有找到合适的装备，请用 --item 指定一件¦No fitting gear found; name one with --item" );
            // Named for the race whose skeleton it is made on; the game reshapes it for the others
            var folder = Directory.CreateDirectory( Path.Combine( StudioPaths.WorkTempDir, $"model-test-{Guid.NewGuid():N}" ) ).FullName;
            var glb = Path.Combine( folder, garment ? "c0101_garment.glb" : "c0101_box.glb" );
            string about;
            if( garment ) {
                var source = Easy( kind ).FirstOrDefault( t => t.Model != target.Model ) ?? throw new InvalidOperationException( "没有第二件合适的衣服¦No second garment" );
                var path = OwnModel( source );
                ModelGltf.Export( global::VfxEditor.Dalamud.DataManager.GetFile( path ).Data, path, glb );
                about = $"路线图 6.2：衣服先导出成 glTF，再重新生成 .mdl。\n穿上：{target.Name}（身体）。\n应看到：外观变成{source.Name}，和游戏里真正的{source.Name}一样。做 /dance、/sit、/stretch，肩、肘、腰弯得自然。\n不对时：看不见，是文件没被游戏接受；尖刺或拉到远处，是骨骼权重写错；明暗反了，是法线或副法线写错；全黑或花掉，是材质没有接上。";
            }
            else {
                var skeleton = CharacterSetup.LoadSkeleton( "c0101", vanilla: true );
                ModelBuild.Box( glb, "j_kao", new( 0, 0.35f, 0 ), 0.2f, skeleton );
                about = $"路线图 6.1：从 glTF 生成的方块，绑在头部骨骼 j_kao 上。\n穿上：{target.Name}（头部），不要隐藏头部装备。\n应看到：头顶上方浮着一个边长 20 厘米的方块，正面有一个小凸起，角色左手一侧有一个更小的凸起。做 /yes、/no，方块像粘在头上一样跟着动。表面的花纹来自原装备，不用管。\n不对时：没有方块，是文件没被游戏接受；方块在脚下或不跟着头动，是骨骼写错；凸起在背后或右手一侧，是方向反了；能看穿正面、只见到里面，是面的朝向反了；全黑，是法线或材质的问题。";
            }
            var model = ModelCommands.ForSwap( target, glb, null );
            foreach( var note in ModelSwap.Apply( target, model ).Notes ) Console.WriteLine( "  ! " + note );
            var result = ModExport.Export( output, new( garment ? "实测：从 glTF 重新生成的衣服" : "实测：从 glTF 生成的方块", "XIV-VFXStudio", UpdateService.CurrentVersion, about ), SkillReplace.Items( [] ), false, true );
            foreach( var issue in result.Issues ) Console.WriteLine( $"  {issue}" );
            if( !result.Ok ) return 2;
            Console.WriteLine( $"wrote {result.Output}\n{about}" );
            return 0;
        }
    }
}
