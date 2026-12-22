using System.Numerics;
using Hexa.NET.ImGui;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The list of keys (F1).</summary>
internal static class ShortcutWindow {
    public static bool IsOpen;

    private static readonly (string Where, (string Keys, string What)[] Keys)[] Groups = [
        ("预览¦Preview", [
            ("左键点击 / Shift+点击", "选择 / 加选¦Select, add"), ("右键点击", "菜单：挑选鼠标下重叠的内容、按类型选择等¦Menu: pick among what overlaps, select alike"), ("B", "框选（Shift 加选，Ctrl 减选）¦Box select"), ("G  R  S", "移动 / 旋转 / 缩放¦Move, rotate, scale"),
            ("　其中 X Y Z / Shift+X", "锁定一个轴 / 排除一个轴，再输入数字¦One axis, all but one"), ("左键拖动 或 中键拖动", "转动视角¦Orbit"), ("Shift+中键 或 右键拖动", "平移¦Pan"), ("滚轮 / Ctrl+中键", "缩放¦Zoom"),
            ("1  3  7（Ctrl 为反面）", "正面 / 侧面 / 顶部¦Front, side, top"), (".", "对准选中¦Look at selection"), ("Home", "重置视角¦Reset view"), ("J（装备模型）", "高亮选中的颜色行¦Mark the chosen colour row"),
            ("空格", "播放 / 暂停¦Play, pause"), ("← →", "前后一帧¦One frame"), ("Shift+← →", "开头 / 结尾¦Start, end"), ("F11 / Esc", "全屏 / 退出全屏¦Full screen, leave it")]),
        ("预览、大纲和节点图¦Preview, outliner, graph", [
            ("A / Alt+A / Ctrl+I", "全选 / 取消 / 反选¦All, none, invert"), ("Shift+D", "复制（预览里接着移动）¦Duplicate"), ("X 或 Delete", "删除¦Delete"),
            ("H / Shift+H / Alt+H", "隐藏 / 只留选中 / 全部显示¦Hide, isolate, show all"), ("Ctrl+Z / Ctrl+Shift+Z", "撤销 / 重做¦Undo, redo"), ("右键点击", "选择菜单¦Selection menu"), ("N", "打开或关闭大纲¦Toggle outliner"), ("F2（大纲）", "重命名¦Rename"), ("拖动选中的（大纲）", "换上级（Ctrl 保留原来的）¦New parent (Ctrl keeps the old)")]),
        ("节点图（预览里按 Tab 打开）¦Node graph (Tab in the preview)", [
            ("从右侧圆点拖到节点", "连接；拖到空白处可直接新建¦Connect, or add where dropped"), ("右键", "菜单：添加、连接、断开¦Menu: add, connect, cut"), ("Ctrl+右键拖动", "剪断连线¦Cut links"), ("Shift+A", "添加节点¦Add"), ("F", "连接选中的两个¦Join two"),
            ("拖动空白处 / G", "框选 / 移动¦Box select, move"), ("中键 / 滚轮 / Home", "平移 / 缩放 / 显示全部¦Pan, zoom, fit"), ("双击", "在特效编辑器里打开¦Open in the editor")]),
        ("曲线¦Curves", [
            ("左键拖动空白处", "框选关键帧¦Box select"), ("中键拖动", "平移¦Pan"), ("滚轮 / Ctrl+滚轮 / Shift+滚轮", "缩放 / 只缩放时间 / 只缩放数值¦Zoom, time only, values only"), ("Ctrl+中键拖动", "两个轴各自缩放¦Zoom each axis"), ("I / K", "在鼠标处 / 当前帧给所有轴加帧¦Key every axis at the mouse, at the playhead"), ("Ctrl+C / V / X", "复制 / 粘贴到鼠标处 / 剪切¦Copy, paste at the mouse, cut"), ("拖动选中帧的手柄", "改弧度¦Bend the curve"), ("G / S", "移动 / 缩放关键帧（X、Y 锁定）¦Move, scale keys"), ("O", "偏移：关键帧在循环里整体前后移动¦Offset keys round the loop"), ("T", "切换插值类型¦Interpolation"),
            ("A / Alt+A", "全选 / 取消¦All, none"), ("Shift+D / X", "复制 / 删除¦Duplicate, delete"), ("Home", "显示全部¦Fit")]),
        ("物理（打开 .phyb）¦Physics (.phyb)", [("点骨链、碰撞体或骨骼（Ctrl 多选）", "选中，列表和属性跟着走¦Choose; the list and the settings follow (Ctrl: several)"), ("F", "转过去看选中的¦Look at what is chosen"), ("右键骨骼", "创建骨链或碰撞体¦Make a chain or collision shape"), ("拖动碰撞体 / 黄点", "移动 / 改粗细¦Move, resize"), ("拖动骨链", "拉扯试手感¦Pull at it"), ("Ctrl+C / Ctrl+V", "复制 / 粘贴数值¦Copy, paste values"), ("M / X", "镜像到另一侧 / 删除¦Mirror, delete")]),
        ("时间轴¦Timeline", [("拖动标尺", "预览跟着走¦Move the preview"), ("[  /  ]", "开始 / 结束改到当前帧¦Start, end at the playhead"), ("Ctrl+滚轮 / 中键 / Home", "缩放 / 平移 / 显示全部¦Zoom, pan, fit"), ("Ctrl 或 Shift+点击", "多选，拖动时一起移动¦Select several, drag together"), ("Ctrl+C / V / X 或右键", "复制 / 粘贴 / 剪切，可以贴到别的时间轴¦Copy, paste, cut, also between timelines"), ("A / Shift+D / X / H", "全选 / 复制 / 删除 / 开关¦All, duplicate, delete, toggle")]),
        ("全局¦Global", [("Ctrl+S / Ctrl+Shift+S", "保存工程 / 另存为¦Save project"), ("Ctrl+D", "把改动存成模组选项¦Save the changes as a mod option"), ("Ctrl+O / Ctrl+G", "打开本地 / 游戏文件¦Open"), ("Ctrl+E", "导出模组¦Export"), ("Alt+← / Alt+→", "回到刚才的对象 / 再往前，跨工作区也有效¦Back to the last object, forward again, in any workspace"), ("F1", "这个列表¦This list")]),
    ];

    public static void Draw() {
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 620, 720 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( "快捷键¦Shortcuts###Shortcuts", ref IsOpen, Gui.Apart( 0 ) ) ) {
            foreach( var (where, keys) in Groups ) {
                Gui.SeparatorText( where );
                if( !ImGui.BeginTable( where, 2 ) ) continue;
                Gui.TableSetupColumn( "keys", ImGuiTableColumnFlags.WidthFixed, 240 * ImGuiHelpers.GlobalScale );
                foreach( var (key, what) in keys ) {
                    ImGui.TableNextColumn();
                    Gui.TextColored( new Vector4( 1, 0.75f, 0.35f, 1 ), key );
                    ImGui.TableNextColumn();
                    Gui.TextWrapped( what );
                }
                ImGui.EndTable();
            }
        }
        ImGui.End();
    }
}
