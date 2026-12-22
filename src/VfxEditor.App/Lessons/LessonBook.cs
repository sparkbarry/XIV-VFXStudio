using System.Numerics;
using Dalamud.Interface;

namespace VfxEditor.App;

/// <summary>The lessons, in the order they are meant to be taken. To add one, add it here; the windows show whatever is in the list.</summary>
internal static class LessonBook {
    /// <summary>Open the lesson about new gear once a model made here was seen in the game (roadmap 6.1).</summary>
    private const bool GearShown = false;

    public static readonly Lesson[] All = [First(), Skill(), Pack(), Mesh(), Gear()];

    public static IEnumerable<Lesson> Shown => All.Where( l => !l.Hidden );
    public static Lesson? Find( string id ) => All.FirstOrDefault( l => l.Id == id );
    /// <summary>The next one a user can see.</summary>
    public static Lesson? After( Lesson lesson ) => Shown.SkipWhile( l => l != lesson ).Skip( 1 ).FirstOrDefault();

    private static Lesson First() => new( "first-effect", FontAwesomeIcon.Magic, "用模板做第一个特效¦Your first effect",
        "选一个现成的特效，换成自己的颜色和大小，再细改其中一部分¦Pick a ready-made effect, give it your own colours and size, then change one part of it", 5, [
        new( "打开特效模板¦Open the templates", "点左上角的“打开”，选“从模板新建特效…”。¦Click “Open” at the top left and choose “New effect from a template…”." ) {
            At = ["open.template", "open"], Done = ( now, _ ) => now.TemplatesOpen, Help = ("替我打开¦Open it for me", ui => ui.OpenTemplates()),
        },
        new( "选一个，生成特效¦Pick one and make it", "点一张喜欢的图。右边的“主色”“辅色”是两个色块，点开就能换颜色。然后点“用这个模板生成”。¦Click a picture you like. “Main colour” and “Second colour” on the right are two colour boxes: click one to change it. Then click “Make this effect”." ) {
            At = ["template.make"], Done = ( now, then ) => now.Made > then.Made, Help = ("打开模板窗口¦Open the templates", ui => ui.OpenTemplates()), Helps = now => !now.TemplatesOpen,
        },
        new( "在预览里看看它¦Look at it", "在预览里按住左键拖动，换个角度看；滚轮拉近拉远；空格播放和暂停。¦In the preview, drag with the left button to turn, use the wheel to come closer, and press Space to play or pause." ) {
            At = [PreviewWindow.Title],
        },
        new( "换个颜色再来一次¦Try other colours", "模板窗口移到了旁边。改一下颜色、“大小”或时长，点“按现在的设置重做”，刚才那个就会换成新的。¦The template window has moved to the side. Change the colours, “Size” or length and click “Make it again like this”: the new one takes the place of the old." ) {
            At = ["template.make"], Done = ( now, then ) => now.Made > then.Made, Help = ("打开模板窗口¦Open the templates", ui => ui.OpenTemplates()), Helps = now => !now.TemplatesOpen,
        },
        new( "细改其中一部分¦Change one part", "特效由很多粒子组成。在预览里点一下特效，或在左边大纲里点一个粒子，右边就是它的属性。改一个数值或颜色，预览马上变。改错了按 Ctrl+Z。¦An effect is made of many particles. Click the effect in the preview, or a particle in the outline on the left, and its settings are on the right. Change a number or a colour and the preview follows at once. Ctrl+Z takes it back." ) {
            At = [OutlinerWindow.Title], Begin = ui => ui.PutTemplatesAway(), Done = ( now, then ) => now.Edits > then.Edits,
        },
        new( "存成工程¦Save your work", "按 Ctrl+S，选个地方保存。工程文件（.vfxproj）能随时打开接着改。¦Press Ctrl+S and choose where. The project file (.vfxproj) can be opened later to go on." ) {
            Done = ( now, then ) => now.Saves > then.Saves,
        },
    ] ) {
        DemoHelp = "用“地面法阵”模板生成一个冰蓝色的特效并打开¦Makes an ice blue effect from the “Magic circle” template and opens it",
        Demo = ui => ui.DemoEffect( "magic_circle", new( 0.35f, 0.75f, 1 ), new( 0.8f, 0.95f, 1 ) ),
    };

    private static Lesson Skill() => new( "skill-effect", FontAwesomeIcon.Film, "换掉一个技能的特效¦Another effect for a skill",
        "选一个游戏里的技能，把它的特效换成别的，马上看到放出来的样子¦Choose a skill of the game, put another effect in place of its own and see it cast at once", 6, [
        new( "去技能工作区¦Go to the skill workspace", "点顶栏中间的“技能与模组”（窗口窄时只写“技能”）。¦Click “Skill & Mod” in the middle of the top bar (“Skill” when the window is narrow)." ) {
            At = ["workspace.3"], Done = ( now, _ ) => now.Workspace == 3, Help = ("带我去¦Take me there", ui => ui.UseWorkspace( 3 )),
        },
        new( "选一个技能¦Choose a skill", "在左边搜技能名，或按职业找，点一下就会播放。第一次可以用动作简单的，比如白魔法师的飞石。¦Search for a skill on the left or find it by job; a click plays it. A simple one is best at first, such as the white mage's Stone." ) {
            At = [SkillList.Title], Done = ( now, then ) => now.Skill.Length > 0 && now.Skill != then.Skill,
        },
        new( "点它的特效¦Click its effect", "下面排着这个技能的动作、特效和声音。点特效那一轨上的一条，右边就会显示它。¦Below are the skill's motions, effects and sounds. Click a bar in the effects' track and it is shown on the right." ) {
            At = [ArrangeWindow.Title], Done = ( now, _ ) => now.EffectPicked,
        },
        new( "换成别的特效¦Put another in its place", "点右边的“换成别的…”。做过第一课、特效还开着的话，它就在“正在编辑的”下面；也可以搜另一个技能的名字，点它的特效。¦Click “Another instead…” on the right. The effect of the first lesson, if still open, is under “Open in the editor”; or search for another skill and click its effect." ) {
            At = ["skill.another", SkillEvent.Title], Done = ( now, then ) => now.Swapped > then.Swapped,
        },
        new( "看看效果¦See how it looks", "按空格播放。时间、位置、大小和颜色都能在右边接着调。不满意就按 Ctrl+Z；显示了“恢复原来的”时，也可以点它。¦Press Space to play. Its time, place, size and colour can be changed on the right. If you do not like it, press Ctrl+Z, or click “Put back” when it is shown." ) {
            At = [PreviewWindow.Title],
        },
    ] ) {
        DemoHelp = "用“命中”模板生成一个特效，换掉飞石的命中特效并播放。只在编辑器里换，不改游戏文件¦Makes an effect from the “Hit” template, puts it in place of the one Stone hits with and plays it. Only in the editor: the game's files stay as they are",
        Demo = ui => ui.DemoSkill(),
    };

    private static Lesson Pack() => new( "pack-mod", FontAwesomeIcon.BoxOpen, "打包放进游戏¦Pack it for the game",
        "把改好的特效存成带选项的模组，装进 Penumbra¦Keep what you changed as a mod with options and install it in Penumbra", 6, [
        new( "准备好要打包的改动¦Have something to pack", "做过第二课就已经有了。只做过第一课的话，点右边最上面一行的“替换到”，选它在游戏里要替换的特效。¦After the second lesson you have it. After only the first, click “Replaces” in the top line on the right and choose the game's effect it is to replace." ) {
            Done = ( now, _ ) => now.Packable, Help = ("用现成的例子¦Use an example", ui => ui.TryDemo( Find( "skill-effect" )! )),
        },
        new( "存为选项¦Save it as an option", "点右上角的“存为选项”，起个名字，比如 蓝色，点“存好，继续编辑”。¦Click “Save option” at the top right, name it, for instance Blue, and click “Save and go on”." ) {
            At = ["option.save", "option"], Done = ( now, then ) => now.Options > then.Options,
        },
        new( "再做一种（可跳过）¦Make another (optional)", "改个颜色，再存一个选项。装模组的人可以在几种里面选。只要一种就点“下一步”。¦Change a colour and save another option. Whoever installs the mod can choose between them. If one is enough, click “Next”." ) {
            At = ["option.save", "option"], Done = ( now, then ) => now.Options > then.Options || now.Workspace == 4 && then.Workspace != 4,
        },
        new( "去打包¦Go to the pack", "点顶栏的“打包”。左边是模组里的选项，点一个，预览里就是换上它的样子。再点“模组信息”，给模组起个好找的名字。¦Click “Pack” in the top bar. The mod's options are on the left; click one and the preview shows it in place. Then click “About the mod” and give it a name you will find again." ) {
            At = ["workspace.4"], Done = ( now, _ ) => now.Workspace == 4, Help = ("带我去¦Take me there", ui => ui.UseWorkspace( 4 )),
        },
        new( "装进 Penumbra¦Install it", "点右上角的“导出”，选“装进 Penumbra”。没有装 Penumbra，或要发给别人，就选“模组 (.pmp)…”存成一个文件。¦Click “Export” at the top right and choose “Install in Penumbra”. Without Penumbra, or to give it to others, choose “Mod (.pmp)…” to save a file." ) {
            At = ["export.install", "export"], Done = ( now, then ) => now.Delivered > then.Delivered,
        },
        new( "在游戏里打开它¦Switch it on in the game", "在游戏里打开 Penumbra（输入 /penumbra），找到这个模组，勾选启用，再选一个选项。没看到它，就在 Penumbra 里重新扫描模组。放一次被换掉的技能就能看到。以后改了，再点一次“更新到 Penumbra”。¦In the game open Penumbra (type /penumbra), find the mod, enable it and choose an option. If it is not there, rediscover the mods in Penumbra. Cast the skill you changed to see it. After later changes, click “Update in Penumbra”." ),
    ] ) {
        DemoHelp = "生成一个带蓝、金两种颜色的模组，放在“打包”里。现在的模组要先是空的¦Makes a mod with a blue and a gold version in “Pack”. The mod there must be empty first",
        Demo = ui => ui.DemoPack(),
    };

    private static Lesson Mesh() => new( "effect-model", FontAwesomeIcon.Cube, "用 Blender 改特效模型¦Change an effect's model",
        "把特效发到 Blender，改掉其中的模型，再发回来¦Send an effect to Blender, change a model in it and send it back", 10, [
        new( "连上 Blender¦Link Blender", "点右上角的“导出”，选“Blender 插件…”，按提示安装。然后打开 Blender，会自动连上。¦Click “Export” at the top right, choose “Blender add-on…” and install it as shown there. Then open Blender: it links up by itself." ) {
            At = ["export.blender", "export"], Done = ( now, _ ) => now.BlenderLinked, Help = ("打开插件窗口¦Open the add-on window", ui => ui.OpenBlender()),
        },
        new( "打开一个有模型的特效¦Open an effect with a model", "模板里的“冰刺”就有冰晶模型。用它生成一个，或打开自己的特效。¦The “Ice spikes” template has crystal models in it. Make one from it, or open an effect of your own." ) {
            Done = ( now, _ ) => now.EffectOpen, Help = ("生成冰刺¦Make the ice spikes", ui => ui.TryDemo( Find( "effect-model" )! )),
        },
        new( "发到 Blender¦Send it to Blender", "按 Ctrl+B。只想发其中几个，就先在左边大纲里选中它们。¦Press Ctrl+B. To send only some parts, select them in the outline on the left first." ) {
            At = ["export"], Done = ( now, then ) => now.Sent > then.Sent, Help = ("替我发送¦Send it for me", ui => ui.SendToBlender()),
        },
        new( "在 Blender 里改形状¦Change its shape in Blender", "点一块冰晶，按 Tab 进入编辑，拖动顶点或加新的面，再按 Tab 退出。在 3D 视图按 N 打开侧栏，选 FFXIV 页，点“发送回编辑器”。¦Click a crystal, press Tab to edit, move its vertices or add faces, and press Tab again. Press N in the 3D view for the sidebar, choose the FFXIV tab and click “Send to editor”." ) {
            Done = ( now, then ) => now.Returned > then.Returned,
        },
        new( "看看改后的样子¦See the change", "特效已经换成改过的。在 Blender 里接着改、再发一次，这里会跟着更新。满意后按 Ctrl+S 保存。¦The effect is now the changed one. Change more in Blender and send it again, and it is updated here. Press Ctrl+S when you are happy with it." ) {
            At = [PreviewWindow.Title],
        },
    ] ) {
        Needs = "Blender 4.2 或更新¦Blender 4.2 or newer",
        DemoHelp = "用“冰刺”模板生成一个带模型的特效，可以直接发到 Blender¦Makes an effect with models from the “Ice spikes” template, ready to send to Blender",
        Demo = ui => ui.DemoEffect( "ice", null, null ),
    };

    private static Lesson Gear() => new( "new-gear", FontAwesomeIcon.Tshirt, "做一件新装备¦Make a new piece of gear",
        "把 Blender 里做好的衣服换到一件装备上，存成模组¦Put clothes made in Blender on a piece of gear and keep them as a mod", 15, [
        new( "连上 Blender¦Link Blender", "点右上角的“导出”，选“Blender 插件…”，按提示安装。然后打开 Blender，会自动连上。¦Click “Export” at the top right, choose “Blender add-on…” and install it as shown there. Then open Blender: it links up by itself." ) {
            At = ["export.blender", "export"], Done = ( now, _ ) => now.BlenderLinked, Help = ("打开插件窗口¦Open the add-on window", ui => ui.OpenBlender()),
        },
        new( "发送做好的衣服¦Send the clothes", "衣服要绑在骨架上。在 Blender 里选中它，在侧栏的 FFXIV 页点“发送新模型”。¦The clothes must be weighted to an armature. Select them in Blender and click “Send new model” in the FFXIV tab of the sidebar." ) {
            Done = ( now, then ) => now.Models > then.Models,
        },
        new( "选要换的装备¦Choose the gear", "在列表里选一件装备，新模型会穿在它的位置上。它的材质和贴图也列在这里，图片可以直接拖到格子上。看完提示，点“换上去”。¦Choose a piece of gear in the list; the new model takes its place. Its materials and textures are listed too, and pictures can be dropped on their places. Read what it says and click “Put it on”." ) {
            At = [ModelSwapWindow.Title], Done = ( now, then ) => now.Dressed > then.Dressed, Help = ("打开装备与材质¦Open the gear workspace", ui => { ui.UseWorkspace( 2 ); ui.OpenSwap( front: true ); }),
        },
        new( "转一圈检查¦Look it over", "在预览里转着看，播放一个动作，留意有没有穿模和拉扯。要改就回 Blender 改好再发一次。¦Turn it in the preview and play a motion; look for parts that poke through or stretch. To fix them, change it in Blender and send it again." ) {
            At = [PreviewWindow.Title],
        },
        new( "存为选项¦Save it as an option", "点右上角的“存为选项”，后面和“打包放进游戏”一课一样。¦Click “Save option” at the top right; the rest is as in the lesson “Pack it for the game”." ) {
            At = ["option.save", "option"], Done = ( now, then ) => now.Options > then.Options,
        },
    ] ) {
        Hidden = !GearShown,
        Needs = "Blender 4.2 或更新，和一件绑好骨架的衣服¦Blender 4.2 or newer, and clothes weighted to an armature",
    };
}
