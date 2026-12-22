using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli.GameTest;

/// <summary>The second round: what came after 0.4, the most important first, so that a tester can stop anywhere.</summary>
public sealed partial class GameTestCommand {
    private void Second() {
        var next = 0;
        void Item( string title, Func<TestStep> make ) => Test( $"{++next}", title, make );

        Item( "第一轮的问题复测", () => Step( ["对照第一轮里标了“有问题”的项目，重新看一遍。第一轮没有问题，就选“没测”。"], "之前的问题都没有了。", "写下第几项、现在是什么样。" ) );

        // ----- plays through the plugin -----
        var place = false;
        Item( "特效放在自己、目标和地面", () => {
            Effects.MakePlace();
            place = true;
            return Step( ["双击“播放特效”，输入 1 回车，走几步。", "选中一个木人或 NPC，输入 2 回车，然后取消选中。", "输入 3 回车，走开几步，看一分钟。", "输入 0 回车。"],
                "1：蓝色魔法阵在自己脚下，跟着走。2：在目标脚下，取消选中后还在。3：留在原来的地面上，放完一遍就重来，不越叠越多。0：马上消失，不再出现。",
                "写下是 1、2、3、0 里的哪一个，以及黑色窗口里的提示。" );
        } );
        Item( "循环播放时传送", () => !place ? throw new InvalidOperationException( "要用上一项的魔法阵，它没有做出来" ) : Step(
            ["双击“播放特效”，输入 3 回车，让它一直循环。", "传送到另一张地图。", "落地后输入 4 回车，再传送一次。"],
            "两次传送游戏都不崩溃，落地后没有残留的特效。", "崩溃的话写下是哪一次，并把 %AppData%\\XIVLauncherCN\\dalamud.log（国际服是 XIVLauncher）另外发来。" ) );

        // ----- new models -----
        Item( "从零做的模型：小方块", () => {
            var gear = Cube == null ? AddModelTest( "小方块" ) : Gear( Add( Cube ) );
            return Step( [$"头上戴{gear}，不要隐藏头部装备。", "做 /yes 和 /no。"],
                "头顶上方浮着一个 20 厘米的方块，正面有一个小凸起，角色左手一侧有一个更小的凸起；方块像粘在头上一样跟着动。表面的花纹来自原装备，不用管。",
                "正面截一张，低头或摇头时再截一张，并写下是哪一种：没有方块、在脚下、不跟着头动、凸起在背后或右手一侧、能看穿正面，还是全黑。" );
        } );
        Item( "从零做的模型：衣服", () => {
            var gear = AddModelTest( "重新生成的衣服", "--garment" );
            return Step( [$"身上穿{gear}，看它变成了另一件衣服。", "做 /dance 和 /sit。"], "和游戏里真正的衣服一样，肩、肘、腰弯得自然。", "截图，并写下是哪一种：没变、消失、有尖刺或部件拉到远处、明暗反了，还是全黑或花掉。" );
        } );

        // ----- movement: a different emote for each -----
        List<GameTestMaker.Emote> emotes = null;
        GameTestMaker.Emote OnEmote( string title, Func<GameTestMaker.Emote, GameTestMaker.Made> make ) {
            emotes ??= Maker.Emotes();
            // The next emote is tried when one has no bones that this can move
            Exception last = new InvalidOperationException( "没有能用的情感动作" );
            foreach( var emote in emotes.Take( 6 ).ToList() ) {
                try {
                    Put( Pack, Checks(), title, make( emote ) );
                    emotes.Remove( emote );
                    return emote;
                }
                catch( Exception e ) { last = e; }
            }
            throw last;
        }
        static string Do( GameTestMaker.Emote e ) => $"“{e.Name}”（{e.Command}）";

        Item( "导入的动作", () => {
            var emote = OnEmote( "导入的动作", Maker.Imported );
            return Step( [$"站着做{Do( emote )}。"], "手臂从身侧开始，左手举过头顶，右手向右平伸，同时抬起左膝，停两秒后回到站立。右脚一直踩在地上不滑，手指和脸正常。", "录一小段，并写下：没有变、左右反了、身体扭曲、脚在滑或陷进地里，还是动作放到一半就断了。" );
        } );

        // ----- looks -----
        Item( "颜色行画在哪里", () => {
            var worn = new[] { "body", "legs", "feet", "hands", "head" }.Select( k => Worn.Of( k ) ).Where( p => p != null ).ToList();
            var made = Maker.ColourRow( worn, out var gear, out var picture );
            Put( Pack, Checks(), "颜色行", made );
            return Step( [$"看身上的“{gear}”，和下面的图对比（左边是正面，右边是背面）。"], "发红光的地方和图里一样，其他地方颜色没变。", "正面和背面各截一张，并写下是红在别的地方、整件都红，还是没有红。", picture );
        } );
        Item( "一排新效果", () => {
            var picture = Effects.MakeFields();
            return Step( ["站在平地上，镜头转到角色正面。双击“播放特效”，输入 5 回车，会显示 10 秒。", "趁显示时截一张图。"],
                "和下面的图一样，从左到右是：带浅黄线条的橙色球、花纹往上流的蓝色圆筒、边缘被扭动的绿色格子、从中间往外黄、粉、紫的圆、一直飞出的粉色花瓣。亮度略有差别没关系。", "写下是第几个，以及是没有、不动，还是样子不同。", picture );
        } );
        Item( "改过颜色和大小的游戏特效", () => {
            var picture = Effects.MakeChanged();
            return Step( ["双击“播放特效”，输入 6 回车看原版，再输入 7 回车看改过的，最后输入 0。"], "改过的和原版形状一样，颜色变成绿色，大小约为一倍半。", "两个各截一张，并写下是颜色没变、部分没变，还是大小不对。", picture );
        } );
        Item( "飞行拖尾", () => {
            Put( Pack, Checks(), "飞行拖尾", Maker.Trail( out var skills ) );
            return Step( ["选中一个木人，站到 10 米以外。", $"放你当前职业的这个技能：{string.Join( "、", skills.Select( s => $"{s.Job}“{s.Skill}”" ) )}。"], "一团绿色光弹拖着尾巴从自己手上飞向木人，到达时爆开。", "录一小段，并写下职业和技能，以及光弹是没出现、留在原地，还是飞错了方向。" );
        } );

        // ----- posed and baked -----
        Item( "物理、风和刚体", () => {
            var todo = new List<string> { "换一件有裙摆的衣服，依次做下面的动作。" };
            var expect = new List<string>();
            var reasons = new List<string>();
            foreach( var (what, name, looks) in new[] {
                (GameTestMaker.Physics.Sway, "摆动", "头发和裙摆自然地摆动，不抖"),
                (GameTestMaker.Physics.Wind, "风", "头发和裙摆一直被风吹向角色的左边"),
                (GameTestMaker.Physics.LimpArm, "刚体", "左臂像没力气一样垂着晃，身体其他部分正常"),
            } ) {
                try {
                    todo.Add( $"{name}：{Do( OnEmote( $"烘焙{name}", e => Maker.Baked( e, what ) ) )}。" );
                    expect.Add( $"{name}：{looks}。" );
                }
                catch( Exception e ) { reasons.Add( $"{name}没有做出来：{e.Message.Split( '¦' )[0]}" ); }
            }
            foreach( var reason in reasons ) Console.WriteLine( "  " + reason );
            return expect.Count > 0 ? Step( [.. todo, .. reasons], string.Join( "", expect ), "录一小段，并写下是哪一个动作，以及是没有区别、抖动、穿模，还是整个人变形。" ) : throw new InvalidOperationException( string.Join( "；", reasons ) );
        } );
        Item( "写回 pap 按钮", () => Step(
            ["双击“打开编辑器-摆姿势”，在动作窗口里选中头，转大约 30°。", "展开“写入游戏动作 (pap)”，点“写入动作”。", "点预览工具栏上的“发送到游戏”，在游戏里鞠躬（/bow）。"],
            "游戏里鞠躬时头是歪的，身体其他部分和平时一样。", "写下是哪一步没反应，以及编辑器的提示。" ) );

        Item( "坐骑替换和骑乘姿势", () => {
            if( Worn.Of( "mount" ) == null ) Worn.Use( "mount", "1", Worn.Race ); // everyone has the first one
            var piece = Need( "坐骑", "mount" );
            Put( Pack, Checks(), "替换坐骑", GameTestMaker.Swapped( piece, out var from ) );
            return Step( [$"骑上“{piece.Thing.Name}”，站着看、跑一圈，能飞的话飞起来。"], $"坐骑变成了“{from}”，人坐在合适的位置，手脚不穿进坐骑里。", "从侧面截图，并写下是人的位置不对、姿势不对，还是坐骑的动作不对。" );
        } );

        // ----- the editor by hand; the game can be closed -----
        Item( "编辑器：换骨架和分屏（可以关掉游戏）", () => Step(
            ["双击“打开编辑器-摆姿势”。点左上角写着种族和“原版骨架”的按钮，选“武器”，记下列表几秒出来；再选“怪物”，随便选一只。", "点预览上方的“分屏”，选“一大两小”，在每一格里拖动转一转。"],
            "列表几秒内出来，选中的怪物站在预览里做待机动作。分屏里每格各转各的，画面流畅。", "写下等了几秒、选的是哪一只，或哪一步卡住、报错。" ) );
        Item( "编辑器：拖贴图和预设", () => {
            var part = Worn.Pieces.Where( p => p.Thing.Kind is "body" or "legs" or "feet" or "head" or "hands" ).Select( p => (p.Thing, Part: GameTestMaker.TextureOf( p.Thing )) ).FirstOrDefault( p => p.Part != null );
            if( part.Part == null ) throw new InvalidOperationException( "身上没有能画条纹的贴图，请换一件再生成" );
            Maker.Striped( part.Thing, part.Part, "拖放用", (255, 0, 0), ( x, _ ) => x % 2 == 0 );
            return Step( [$"双击“打开编辑器-装备”，左边搜索“{part.Thing.Name}”并选中。", "把测试文件夹里“素材\\拖放用”中的图片，从资源管理器拖到左边对应的贴图上。", "切到“特效”工作区，从模板做一个特效，用“存为我的预设”存下来；在“我的预设”的“…”里导出全部，删掉这个预设，再导入回来。"],
                "拖上去后预览里的装备出现红色竖条。导出、导入都弹出正常的 Windows 文件窗口，导入后预设又回来了。", "写下是哪一步没反应，以及编辑器的提示。" );
        } );

        // ----- need something more -----
        Item( "可选：Brio 实时姿势同步", () => Step(
            ["装好 Brio，输入 /gpose 进集体动作，选中自己的角色。", "在“打开编辑器-摆姿势”打开的动作窗口里点“同步”，转动手臂。", "再点一次“同步”关掉。"],
            "游戏里的手臂马上跟着动，关掉后恢复原样。", "写下动作窗口的提示，以及是不动、动得不对，还是关掉后没恢复。" ) );
        if( SlotFxMod != null ) Item( "可选：SlotFX 成品放进选项组", () => {
            var group = Pack.AddGroup( "SlotFX 成品", false );
            ModPack.AddOption( group, "关" );
            var option = Pack.AddAsOption( ModPack.Open( SlotFxMod, [] ), group, "开", out _ );
            var triggers = option.Files.Select( f => SlotFx.Trigger( f.GamePath ) ).OfType<string>().Distinct().ToList();
            return Step( [$"戴上触发它的装备{( triggers.Count > 0 ? $"（{string.Join( "、", triggers )}）" : "" )}。", "在 Penumbra 里把“SlotFX 成品”选成“开”，再选回“关”，每次输入 /penumbra redraw。"], "选“开”时特效正常显示，选“关”时消失。", NotShown );
        } );
        else Console.WriteLine( "没有 SlotFX 这一项：要测的话加上 -SlotFx <SlotFX Studio 导出的 .pmp>。" );
    }
}
