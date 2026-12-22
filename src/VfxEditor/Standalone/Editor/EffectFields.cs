using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface;
using VfxEditor.AvfxFormat;
using VfxEditor.Formats.AvfxFormat.Curve;
using VfxEditor.Localization;
using VfxEditor.Standalone.Core;
using VFXEditor.Formats.AvfxFormat.Curve;

namespace VfxEditor.Standalone.Editor;

/// <summary>
/// Every setting of a particle, emitter or any other part of an effect in one flat list, sorted by what it is for. The list is made by walking the part itself,
/// so nothing in the file is left out; the table only says where a setting goes, what it is called and what it does.
/// </summary>
public static class EffectFields {
    public enum Kind { Numbers, Choice, Switch, Curve, Colour, Texture, Models, Block, SimpleColour, Link, Clip, Named, Rgb, Other }

    /// <param name="Items">The parts of the setting in each selected particle: one, or one an axis.</param>
    public sealed record Field( string Path, string Group, string Sub, string Name, string English, Kind Kind, AvfxBase[] Items, Note Note, AvfxBase Random = null, int Index = 0 ) {
        /// <summary>The same setting in the other selected particles, this one first.</summary>
        public List<Field> Same = [];
        public string Search = "";
        /// <summary>For Kind.Link: what chooses the other part of the effect.</summary>
        public AvfxNodeSelect Link;
        /// <summary>Other values that always become the same as this one.</summary>
        public AvfxBase[] Together = [];
        /// <summary>The list entry it belongs to.</summary>
        public string Entry = "";
        public bool Common => Note.Common;
    }

    public sealed record Note( string Group, bool Common, bool Unknown, double? Usual, string Unit, string Name, string Help );

    /// <summary>The groups, in order.</summary>
    public static readonly (string Id, string Name, FontAwesomeIcon Icon)[] Groups = [
        ("emit", "发射¦Emission", FontAwesomeIcon.Bullseye),
        ("bind", "绑定¦Binding", FontAwesomeIcon.Link),
        ("place", "整体位置与大小¦Placement of the whole effect", FontAwesomeIcon.ArrowsAlt),
        ("draw", "绘制与光照¦Drawing and light", FontAwesomeIcon.Lightbulb),
        ("clip", "可见范围与淡出¦Visible range and fading", FontAwesomeIcon.Eye),
        ("look", "外观¦Look", FontAwesomeIcon.Palette),
        ("tex", "贴图¦Textures", FontAwesomeIcon.Image),
        ("shape", "形状¦Shape", FontAwesomeIcon.Shapes),
        ("move", "变换¦Transform", FontAwesomeIcon.ArrowsAlt),
        ("life", "寿命与物理¦Life and physics", FontAwesomeIcon.Wind),
        ("sound", "声音¦Sound", FontAwesomeIcon.VolumeUp),
        ("item", "条目¦Item", FontAwesomeIcon.List),
        ("simple", "简单动画¦Simple animation", FontAwesomeIcon.Magic),
        ("more", "高级¦Advanced", FontAwesomeIcon.Cog),
    ];

    // Path | group | c = common, ? = meaning not confirmed | the value it usually has | unit | name | what it does.
    // Usual values and what is common are counted from the 34918 particles in the game's own effects.
    // "Sub/" paths apply to every texture layer (TC1, TC2...); a missing group means the one its parent is in.
    private const string Table = """
        PrVT|look|c||||粒子画成什么：平面、模型、光带、圆盘等。换类型会换掉“形状”里的参数¦What the particle is drawn as. Another type has other settings under Shape
        RMT|look|c|0|||和背后画面怎么混合：“正常”适合普通贴图，“添加”会发亮，适合火焰和光效¦How it mixes with what is behind it: Blend for ordinary pictures, Add for fire and light
        Col|look|c||||粒子的颜色，和贴图相乘¦The particle's colour, multiplied with its texture
        Col/A|look|c||||0 完全透明，1 不透明¦0 is invisible, 1 is solid
        Col/Bri|look|c||||大于 1 会更亮，发光效果常用¦Above 1 is brighter; glowing effects use it
        DsSp|look|c|0|||碰到地面或角色的地方逐渐变淡，不会切出硬边¦Fades where it meets the ground or a character instead of cutting off
        CulT|look|c|0|||哪一面不画¦Which side is not drawn
        DwPr|look||1|||和其他粒子的绘制先后¦When it is drawn among other particles
        DsDt|look||1|||关闭后会画在挡住它的东西前面¦Off: drawn even where something is in front of it
        DsDw|look||0|||打开后会挡住后画的东西¦On: hides what is drawn later behind it
        bATM|look||1|||
        bAFg|look||0|||
        Pos|move|c|||位置（米）¦Position (m)|相对发射它的发射器¦Relative to the emitter that makes it
        Rot|move|c||||
        Scl|move|c||||1 是原始大小¦1 is its own size
        RBDT|move|c|2|||粒子朝哪边：固定方向，或一直朝向镜头¦Which way it faces: a fixed direction, or always to the camera
        RoOT|move||2|||
        CCOT|move||0|||
        VRX|move|||||
        VRY|move|||||
        VRZ|move|||||
        Life/Val|life|c|-1|帧¦frames|寿命¦Life|存在多少帧，30 帧是 1 秒；-1 不会自己消失¦Frames it exists, 30 to a second; -1 never ends by itself
        Life/ValR|life||0|帧¦frames|寿命随机¦Life random|每个粒子的寿命在这个范围内不同¦How much lives differ between particles
        Life/Type|life||0||寿命随机方式¦Life random type|
        LpSt|life|c|0|帧¦frames||循环播放时回到的帧¦The frame a loop goes back to
        LpEd|life|c|0|帧¦frames||循环播放到这一帧就回到起点，0 不循环¦The frame a loop ends at; 0 does not loop
        Gra|life|c||||让粒子越落越快¦Makes the particle fall faster and faster
        ARs|life|c||||速度还剩多少：1 不减速，越小停得越快¦How much of its speed is left: 1 does not slow down, less stops it sooner
        bSCt|simple|c|0|||一次放出很多小粒子，用下面这组参数控制，不用逐条 K 帧¦Many small particles at once, controlled by the settings below instead of keys
        Smpl/CCnt||c|1||每次数量¦Count|一次放出多少个¦How many come out at once
        Smpl/CrI||c|1|帧¦frames|发射间隔¦Interval|
        Smpl/CrIL||c|0|帧¦frames|发射持续¦Emitting time|
        Smpl/CrIC|||1|||
        Smpl/CrAX||c|0|米¦m|生成范围¦Area|
        Smpl/VMin||c|0||最小速度¦Slowest|
        Smpl/VMax||c|0||最大速度¦Fastest|
        Smpl/SBX||c|0||起始大小¦Size at the start|
        Smpl/SEX||c|0||结束大小¦Size at the end|
        Smpl/SRX0|||1||大小随机 X¦Size random X|
        Smpl/SRY0|||1||大小随机 Y¦Size random Y|
        Smpl/SC|||1|||
        Smpl/CAX|||1||坐标精度¦Coord accuracy|
        Smpl/CGX||c|0||重力¦Gravity|
        Smpl/RIX|||0|弧度¦rad|起始旋转¦Rotation at the start|
        Smpl/RAX|||0||旋转增量¦Rotation add|
        Smpl/RBX|||0|弧度¦rad|旋转基准¦Rotation base|
        Smpl/RVX||c|0||旋转速度¦Rotation speed|
        Smpl/PvtX|||0||中心点¦Pivot|
        Smpl/UvCU||c|1||贴图格子¦Texture cells|序列图横竖各有几格¦Columns and rows of a sprite sheet
        Smpl/UvIv|||1|||
        Smpl/SIPT|||0|||
        Smpl/SIDT|||1|||
        Smpl/FltR|||1|||
        Smpl/FltS|||0.0033|||
        Smpl/IRD0|||0||径向发射方向¦Radial direction|
        Smpl/BlkN|||1|||
        Smpl/LLin|||0.1||线条长度¦Line length|最短和最长¦Shortest and longest
        Smpl/bSRL|||1|||
        Smpl/PolT||?|1|||
        Smpl/IJMN|||-1|||
        Smpl/VBMN|||-1|||
        Smpl/Cols||c||||粒子一生中依次经过的四个颜色¦The four colours a particle goes through in its life
        Sub/bEna|tex|c|0|||
        Sub/TxNo|tex|c|-1|||
        Sub/TLst|tex|c||||
        Sub/UvSN|tex|c|0||使用的 UV 组¦UV set used|用下面哪一组 UV 的缩放和滚动¦Which of the UV sets below scales and scrolls it
        Sub/TCCT|tex|c||||颜色怎么和上一层合并¦How its colour joins the layer before
        Sub/TCAT|tex|c||||透明度怎么和上一层合并¦How its opacity joins the layer before
        Sub/bC2A|tex||0|||用贴图的明暗当透明度¦Uses the picture's brightness as opacity
        Sub/bUSC|tex||0|||
        Sub/bPFC|tex||0|||
        Sub/TFT|tex||1|||
        Sub/TBUT|tex||1||横向边缘¦Border, across|贴图边缘以外怎么填¦What lies past the picture's edge
        Sub/TBVT|tex||1||纵向边缘¦Border, down|贴图边缘以外怎么填¦What lies past the picture's edge
        Sub/TBT|tex||0|||
        Sub/bUOS|tex||0|||
        Sub/bT1|tex|c|0||扭曲贴图层 1¦Distort layer 1|
        Sub/bT2|tex|c|0||扭曲贴图层 2¦Distort layer 2|
        Sub/bT3|tex||0||扭曲贴图层 3¦Distort layer 3|
        Sub/bT4|tex||0||扭曲贴图层 4¦Distort layer 4|
        Sub/DPow|tex|c||||扭曲得多厉害¦How strongly it distorts
        Sub/NPow|tex|c||||
        Sub/POff|tex|c||||
        Sub/Rate|tex|c||||
        UvSt/CUvT|tex||0|||
        UvSt/Scl|tex|c|||贴图缩放¦Texture scale|1 显示整张；0.5 只显示一半¦1 shows the whole picture, 0.5 half of it
        UvSt/Scr|tex|c|||贴图滚动¦Texture scroll|加关键帧就能让贴图流动¦Key it to make the picture flow
        UvSt/Rot|tex|c|||贴图旋转¦Texture rotation|
        EnvT|more||0|||
        DirT|more||0|||
        EvAR|more||0|%||
        DlAR|more||0|%||
        LBAR|more||0|%||
        UVPT|more||0|||
        DOTy|more||0|||
        DpOf|more||0|||前后挪一点，避免和别的面闪烁¦Moves it nearer or farther when deciding what covers what, against flicker
        bNea|more||0|||离镜头太近时淡出¦Fades when too near the camera
        NeSt|more||0|米¦m|近处裁剪范围¦Clip near range|
        bFar|more||0|||离镜头太远时淡出¦Fades when too far from the camera
        FaSt|more||50|米¦m|远处裁剪范围¦Clip far range|
        FaBP|more||0|||
        Coll|more|?|-1|||
        bS11|more|?|0|||
        ShUT|more|?|0|||
        ShR|more|?|0|||
        ShT|more|?|0|||
        UniV|more|?|0|||
        HybV|more|?|0|||
        bE24|more|?|0|||
        Data/MdNo|shape|c||||
        Data/MNO|shape|c||||
        Data/FrsT|shape|c|1|||边缘比中间更亮或更暗，按这里选的方向算¦Edges brighter or darker than the middle, seen from the direction chosen here
        Data/bLgt|shape||0|||
        Data/bShp|shape||0|||打开后才能用“形变”曲线¦Needed for the Morph curve
        Data/MNRv|shape||0|||
        Data/MNRt|shape||0|||
        Data/MNRi|shape||0|||
        Data/DLT|shape||0|||
        Data/PLT|shape||0|||
        Data/LgtT|shape||1|||
        Data/CnOf|shape||0.5|||
        Data/bMV|shape||0|||
        Data/bLoc|shape||0|||
        Data/SS|shape||1|||
        Data/RF|shape|c|1|||
        Data/PrtC|shape||1|||
        Data/PIFU|shape||0|||
        Data/BWpT|shape||0|||
        Data/BdWp|shape||0|||
        Data/TagN|shape||0|||
        Data/PnED|shape||0|||
        Data/bCtg|shape||1|||
        Data/bCtr|shape||1|||
        Data/bLcl|shape||0|||
        Data/bNtB|shape||0|||
        Data/DDTT|shape|?||||
        Data/BST|shape|?||||
        Data/NPT|shape|?||||
        Data/EroR|shape|?||||
        Data/bCM|shape|?||||
        Data/CF|shape|?||||
        Data/SEM|shape|?||||
        Data/EEM|shape|?||||
        Data/NBBA|shape|?|2|||
        """;

    // The other parts of an effect, with the same columns. What they share with particles takes its group and name from above.
    // E emitter, I what an emitter makes, T timeline, L timeline entry, S scheduler entry, B binder, X effector, M the whole effect.
    private const string Others = """
        E:EVT|emit|c||||从什么形状上放出：一个点、圆锥，或模型表面。换形状会换掉下面的“发射形状”¦What it emits from: a point, a cone, or a model's surface. Another shape has other settings below
        E:CrC|emit|c|||每次数量¦Count|每次放出多少个¦How many come out at once
        E:CrI|emit|c||帧¦frames|发射间隔¦Interval|隔多少帧放一次¦Frames from one emission to the next
        E:ClCn|emit|c|||同时存在上限¦Most at once|
        E:IAX|emit|c|||发射角度 X¦Injection angle X|
        E:IAY|emit|c|||发射角度 Y¦Injection angle Y|
        E:IAZ|emit|c|||发射角度 Z¦Injection angle Z|
        E:bAD|emit||||任意方向¦Any direction|
        E:SdNm|sound|c|||声音文件¦Sound file|发射时播放的 .scd 声音¦The .scd sound played with it
        E:SdNo|sound|c|||声音编号¦Sound number|.scd 里的第几个声音¦Which sound of the .scd
        E:EfNo|more||||效果器¦Effector|
        E:ROT|move|||||
        I:TgtB|item|c|||放出¦Makes|
        I:bEnb|item|c|||启用¦Enabled|
        I:CrCn|item|c|||数量¦Count|
        I:CrPr|item|c||%|概率¦Chance|100 每次都放出¦100 makes it every time
        I:CrTm|item|c||帧¦frames|开始时间¦Start|
        I:PICd|item|c|||跟随发射器¦Follows the emitter|放出后是否跟着发射器移动¦Whether it goes on moving with the emitter
        I:PICo|item||||颜色跟随¦Takes its colour|
        I:ICbS|item||||跟随缩放¦Follows scale|
        I:ICbR|item||||跟随旋转¦Follows rotation|
        I:ICbP|item||||跟随位置¦Follows position|
        I:ICbB|item||||跟随绑定点位置¦Follows the binder|
        I:ICSK|item||||脱离程度¦Unstickiness|
        I:IPbV|item||||继承速度¦Inherits velocity|
        I:IPbL|item||||继承寿命¦Inherits life|
        I:bOvr|item||||改用下面的寿命¦Use the life below|
        I:OvrV|item|||帧¦frames|寿命 / 随机¦Life / random|
        I:PrLk|item|?|||参数链接¦Parameter link|
        I:StFr|item|||帧¦frames|从第几帧开始播放¦Plays from frame|
        I:bStN|item|?||||
        I:BIAX|item|||弧度¦rad|按发射角度偏转¦Turn by injection angle|
        I:GenD|item|||帧¦frames|延迟¦Delay|
        I:bGD|item||||逐个延迟¦Delay one by one|
        I:LoDr|item|?|||局部方向¦Local direction|
        T:BnNo|bind|c|||绑定点¦Binder|整条时间轴跟着哪个绑定点¦The binder the whole timeline goes with
        L:EmNo|item|c|||发射器¦Emitter|
        L:BdNo|item|c|||绑定点¦Binder|
        L:EfNo|item|c|||效果器¦Effector|
        L:bEna|item|c|||启用¦Enabled|
        L:StTm|item|c||帧¦frames|开始¦Start|
        L:EdTm|item|c||帧¦frames|结束¦End|-1 不会停¦-1 never stops
        L:Plfm|item|?|||平台¦Platform|
        L:ClNo|item|c|||片段¦Clip|到时间时执行的动作，例如停止或淡入¦What happens at that time, such as a stop or a fade in
        S:TlNo|item|c|||时间轴¦Timeline|
        S:bEna|item|c|||启用¦Enabled|
        S:StTm|item|c||帧¦frames|开始¦Start|
        B:BnVr|bind|c|||绑定方式¦Kind|贴在一个点上，或在两个点之间连线¦Stays at one point, or goes from one point to another
        B:RoTp|bind|c|||旋转方式¦Rotation|
        B:bFTO|bind|c|||跟随目标朝向¦Turns with the target|
        B:Life|bind|c||帧¦frames|跟随时间¦Follows for|-1 一直跟随¦-1 follows always
        B:bStG|bind||||起始用世界方向¦Starts in world direction|
        B:bVSc|bind||||随目标大小缩放¦Scales with the target|
        B:bVSb|bind||||缩放偏差¦Scale bias|
        B:bVSd|bind|||||
        B:bVSi|bind|||||
        B:bTSc|bind|||||
        B:bTSd|bind|||||
        B:bTSi|bind|||||
        B:bDSE|bind|||||
        B:bATS|bind||||适应屏幕¦Fits the screen|
        B:bIFY|bind|?||||
        B:bBET|bind|?||||
        B:Prp/BPT|bind|c|||绑在谁身上¦On whom|
        B:Prp/BPTP|bind|c|||绑在哪里¦Where|
        B:Prp/BPID|bind|c|||身体位置¦Place on the body|
        B:Prp/Name|bind|c|||绑定点名称¦Bind point name|“按名称”时使用¦Used when bound by name
        B:Prp/Pos|bind|c|||偏移¦Offset|
        B:Prp/GenD|bind|||帧¦frames|延迟¦Delay|
        B:Prp/CoUF|bind|||帧¦frames|位置更新到¦Follows until|
        B:Prp/bRng|bind|||||
        B:Prp/RnPT|bind|||帧¦frames|环绕时间¦Ring time|
        B:Prp/RnPX|bind||||环绕位置¦Ring position|
        B:Prp/RnRd|bind||||环绕半径¦Ring radius|
        B:Prp/BCT|bind|?||||
        X:EfVT|look|c|||效果类型¦Kind|点光源、镜头震动、模糊等。换类型会换掉下面的“效果参数”¦A light, camera shake, blur and so on. Another kind has other settings below
        X:bAGm|look|c|||影响游戏画面¦Affects the game|
        X:bAOV|look|c|||影响其他特效¦Affects other effects|
        M:RvPx|place|c||米¦m|位置¦Position|没有绑定点的特效才有效¦Only works on effects without a binder
        M:RvRx|place|c|||旋转¦Rotation|没有绑定点的特效才有效¦Only works on effects without a binder
        M:RvS|place|c|||整体缩放¦Scale of all|三个轴一起改¦Changes all three axes
        M:RvSx|place|c|||缩放¦Scale|没有绑定点的特效才有效¦Only works on effects without a binder
        M:RvR|place|c|||颜色倍率¦Colour|所有粒子的颜色都乘上它¦Every particle's colour is multiplied by it
        M:DwLy|draw|c|||绘制层¦Draw layer|
        M:DwOT|draw|c|||绘制顺序¦Draw order|
        M:SKO|draw||||排序偏移¦Sort offset|
        M:DLST|draw|c|||平行光来源¦Directional light|
        M:PL1S|draw||||点光源 1¦Point light 1|
        M:PL2S|draw||||点光源 2¦Point light 2|
        M:bFEL|draw||||完整环境光¦Full environment light|
        M:bCmS|draw|c|||固定在镜头上¦Fixed to the camera|
        M:SPFR|draw|c|||柔和粒子范围¦Soft particle range|
        M:bGFE|draw||||受雾影响¦Takes fog|
        M:GFIM|draw||||雾的强度¦Fog strength|
        M:ZBMs|draw||||深度偏移上限¦Depth bias limit|
        M:ZBMd|draw||||深度偏移距离¦Depth bias distance|
        M:bCBC|clip||||镜头外不画¦Skipped out of view|
        M:bCul|clip|c|||使用可见范围盒¦Use a visibility box|盒子在画面外时整个特效不画¦The effect is not drawn when the box is out of view
        M:CBPx|clip||||盒子位置¦Box position|
        M:CBSx|clip||||盒子大小¦Box size|
        M:bOSt|clip||||单独设置远近裁剪¦Its own near and far clip|
        M:NCB|clip|||米¦m|近处淡出¦Fade near|
        M:FCB|clip|||米¦m|远处淡出¦Fade far|
        M:AFXe|clip||||左右淡出¦Fade in X|
        M:AFXi|clip||||左右范围 内/外¦X range in/out|
        M:AFYe|clip||||上下淡出¦Fade in Y|
        M:AFYi|clip||||上下范围 内/外¦Y range in/out|
        M:AFZe|clip||||前后淡出¦Fade in Z|
        M:AFZi|clip||||前后范围 内/外¦Z range in/out|
        M:bFG|more|c|||贴合地面¦Follows the ground|
        M:bASH|more||||隐藏时全部停止¦Stops all when hidden|
        M:bTS|more||||跳过变换¦Skips the transform|
        M:bDFP|more||||延迟快速粒子¦Delays fast particles|
        M:Ver|more||||文件版本¦File version|
        M:bOSE|more|?||||
        M:bLTS|more|?||||
        M:bAGS|more|?||||
        M:APri|more|?||||
        M:DPri|more|?||||
        M:bSAB|more|?||||
        M:bSBV|more|?||||
        M:SBVa|more|?||||
        M:bSSV|more|?||||
        M:SSVa|more|?||||
        M:SPHP|more|?||||
        """;

    private static readonly Dictionary<string, Note> Notes = ( Table + "\n" + Others ).Split( '\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries ).Select( line => line.Split( '|', 7 ) ).ToDictionary( p => p[0],
        p => new Note( p[1], p[2].Contains( 'c' ), p[2].Contains( '?' ), p[3].Length == 0 ? null : double.Parse( p[3], System.Globalization.CultureInfo.InvariantCulture ), p[4], p[5], p[6] ) );

    /// <summary>Values stored one by one that are one setting: the first, then the rest.</summary>
    private static readonly Dictionary<string, string[]> Joined = new() {
        ["NeSt"] = ["NeEd"], ["FaSt"] = ["FaEd"], ["CrAX"] = ["CrAY", "CrAZ"], ["CAX"] = ["CAY", "CAZ"], ["CGX"] = ["CGY", "CGZ"], ["SBX"] = ["SBY"], ["SEX"] = ["SEY"], ["SRX0"] = ["SRX1"], ["SRY0"] = ["SRY1"],
        ["RIX"] = ["RIY", "RIZ"], ["RAX"] = ["RAY", "RAZ"], ["RBX"] = ["RBY", "RBZ"], ["RVX"] = ["RVY", "RVZ"], ["PvtX"] = ["PvtY"], ["IRD0"] = ["IRD1"], ["LLin"] = ["LLax"], ["UvCU"] = ["UvCV"],
        ["RvPx"] = ["RvPy", "RvPz"], ["RvRx"] = ["RvRy", "RvRz"], ["RvSx"] = ["RvSy", "RvSz"], ["RvR"] = ["RvG", "RvB"], ["CBPx"] = ["CBPy", "CBPz"], ["CBSx"] = ["CBSy", "CBSz"], ["NCB"] = ["NCE"], ["FCB"] = ["FCE"],
        ["AFXi"] = ["AFXo"], ["AFYi"] = ["AFYo"], ["AFZi"] = ["AFZo"], ["OvrV"] = ["OvrR"], ["BIAX"] = ["BIAY", "BIAZ"], ["RnPX"] = ["RnPY", "RnPZ"],
    };

    public static AvfxParticleAttribute[] Layers( AvfxParticle p ) => [p.TC1, p.TC2, p.TC3, p.TC4, p.TN, p.TR, p.TD, p.TP];

    // ===== Which kind of part =====

    /// <summary>The letter of its lines in the table; none for particles.</summary>
    private static string LetterOf( AvfxBase part ) => part switch { AvfxEmitter => "E:", AvfxTimeline => "T:", AvfxBinder => "B:", AvfxEffector => "X:", AvfxMain => "M:", AvfxScheduler => "S:", _ => "" };

    /// <summary>What is counted when the file is written.</summary>
    private static bool Counted( AvfxBase owner, AvfxBase item ) => owner switch {
        AvfxParticle p => ReferenceEquals( item, p.UvSetCount ),
        AvfxEmitter e => ReferenceEquals( item, e.ParticleCount ) || ReferenceEquals( item, e.EmitterCount ),
        AvfxTimeline t => ReferenceEquals( item, t.TimelineCount ) || ReferenceEquals( item, t.ClipCount ),
        AvfxScheduler s => ReferenceEquals( item, s.ItemCount ) || ReferenceEquals( item, s.TriggerCount ),
        _ => false,
    };

    /// <summary>The settings of an entry in a part's list: what an emitter makes, what a timeline plays, what a scheduler starts.</summary>
    public static List<Field> OfEntry( AvfxNode owner, object entry, string above ) {
        var (letter, parts) = entry switch { AvfxEmitterItem i => ("I:", i.Settings), AvfxTimelineItem i => ("L:", i.Settings), AvfxSchedulerItem i => ("S:", i.Settings), _ => ("", []) };
        var list = new List<Field>();
        Add( list, parts, "", "item", "", letter, owner );
        foreach( var field in list ) { field.Same.Add( field ); field.Entry = above; }
        return Sorted( list, letter );
    }

    /// <summary>The settings of the selected parts, all of one kind. With several, those they all have; the first one's come first in each.</summary>
    public static List<Field> Of( IReadOnlyList<AvfxBase> particles ) {
        var first = Of( particles[0] );
        foreach( var field in first ) field.Same.Add( field );
        foreach( var other in particles.Skip( 1 ) ) {
            var there = Of( other ).ToDictionary( f => f.Path );
            foreach( var field in first ) if( there.TryGetValue( field.Path, out var same ) && same.Kind == field.Kind ) field.Same.Add( same );
        }
        first.RemoveAll( f => f.Same.Count < particles.Count );
        return first;
    }

    private static List<Field> Of( AvfxBase p ) {
        var list = new List<Field>();
        var letter = LetterOf( p );
        var owner = p as AvfxNode;
        var rest = new List<AvfxBase>();
        foreach( var item in Children( p ) ) {
            var tag = item.GetAvfxName();
            if( Counted( p, item ) ) continue;
            if( item is AvfxLife life ) Add( list, Children( life ), "Life/", "life", "", letter, owner );
            else if( item is AvfxBinderProperties point ) {
                var name = Gui.T( tag switch { "PrpS" => "起点¦Start", "Prp1" => "点 1¦Point 1", "Prp2" => "点 2¦Point 2", _ => "终点¦Goal" } );
                list.Add( Make( tag, "bind", name, point.Name, Kind.Block, [point], new( "bind", true, false, null, "", name, "" ) ) );
                Add( list, Children( point ), tag + "/", "bind", name, letter, owner );
            }
            else if( item is AvfxParticleSimple simple ) Add( list, Children( simple ), "Smpl/", "simple", "" );
            else if( item is AvfxParticleAttribute layer ) {
                var name = UiText.Text( layer.GetDefaultText() );
                list.Add( Make( $"{tag}", "tex", name, layer.GetDefaultText(), Kind.Texture, [layer], new( "tex", true, false, null, "", "", "" ) ) );
                Add( list, Children( layer ).Where( c => c.GetAvfxName() is not ("bEna" or "TxNo" or "TLst") ), tag + "/", "tex", name );
            }
            else if( item is AvfxData data ) {
                if( data.Optional ) list.Add( Make( "Data", "shape", "", "Enable Data", Kind.Block, [data], new( "shape", true, false, null, "", "启用形状参数¦Use shape settings", "" ) ) );
                Add( list, Children( data ), "Data/", "shape", "", letter, owner );
            }
            else if( letter.Length > 0 ) rest.Add( item ); // together, as some are one setting
            else Add( list, [item], "", "more", "" );
        }
        Add( list, rest, "", "more", "", letter, owner );
        if( p is AvfxMain main ) list.Add( Make( "RvS", "place", "", "Revised Scale (Combined)", Kind.Numbers, [main.RevisedValuesScaleX], NoteOf( "RvS", "place", null, letter ) ) with { Together = [main.RevisedValuesScaleY, main.RevisedValuesScaleZ] } );
        if( p is AvfxParticle particle ) for( var i = 0; i < particle.UvSets.Count; i++ ) Add( list, Children( particle.UvSets[i] ), $"UvSt{i}/", "tex", Gui.T( $"UV 组 {i}¦UV set {i}" ) );
        return Sorted( list, letter );
    }

    private static List<Field> Sorted( List<Field> list, string letter ) {
        // In the table's order: what is used most comes first
        var order = Notes.Keys.Select( ( k, i ) => (k, i) ).ToDictionary( x => x.k, x => x.i );
        int Place( Field f ) => f.Group == "tex" ? 0 : f.Path.StartsWith( "Prp" ) && f.Path.Length >= 4 ? 10000 + 1000 * "S12G".IndexOf( f.Path[3] ) + ( f.Path.Length == 4 ? 0 : 1 + order.GetValueOrDefault( letter + Key( f.Path ), 900 ) ) : order.GetValueOrDefault( letter + Key( f.Path ), f.Group == "more" ? 999 : 500 );
        return [.. list.OrderBy( Place )];
    }

    public static IEnumerable<AvfxBase> Children( AvfxBase item ) => EffectBatch.Children( item );

    private static string Key( string path ) {
        var slash = path.IndexOf( '/' );
        if( slash < 0 ) return path;
        var above = path[..slash];
        return ( above.Length == 4 && above.StartsWith( "Prp" ) ? "Prp" : above.StartsWith( "UvSt" ) ? "UvSt" : above.Length == 3 && above[0] == 'T' || above is "TN" or "TR" or "TD" or "TP" ? "Sub" : above ) + path[slash..];
    }

    private static Note NoteOf( string path, string group, AvfxBase item, string letter = "" ) {
        if( letter.Length > 0 ) {
            if( Notes.TryGetValue( letter + Key( path ), out var own ) ) return own;
            // Shared with particles: the same place and name; what is said of particles, and their usual value, are not
            var plain = !path.StartsWith( "Data/" ) && Notes.TryGetValue( Key( path ), out var shared ) ? shared with { Help = "", Usual = null, Unknown = false } : null;
            return plain ?? new( group, group == "shape", false, null, "", "", "" );
        }
        if( Notes.TryGetValue( Key( path ), out var note ) ) return note.Group.Length == 0 ? note with { Group = group } : note;
        return new( group, group == "shape", false, null, "", "", "" );
    }

    private static Field Make( string path, string group, string sub, string english, Kind kind, AvfxBase[] items, Note note, AvfxBase random = null, int index = 0, string prefix = "" ) {
        var name = note.Name.Length > 0 ? Gui.T( note.Name ) : UiText.Text( english );
        if( prefix.Length > 0 ) name = $"{prefix} · {name}";
        var field = new Field( path, note.Group, sub, name, english, kind, items, note, random, index );
        field.Search = $"{name} {english} {path} {sub} {UiText.Text( english )} {( path == "RMT" ? "混合 blend" : "" )} {Gui.T( Groups.First( g => g.Id == note.Group ).Name )} {string.Join( ' ', items.Select( i => i?.GetAvfxName() ) )}".ToLowerInvariant();
        return field;
    }

    private static void Add( List<Field> list, IEnumerable<AvfxBase> children, string above, string group, string sub, string letter = "", AvfxNode owner = null ) {
        var items = children.ToList();
        var taken = new HashSet<AvfxBase>( ReferenceEqualityComparer.Instance );
        foreach( var item in items ) {
            if( !taken.Add( item ) ) continue;
            var tag = item.GetAvfxName();
            var path = above + tag;
            var note = NoteOf( path, group, item, letter );
            void One( Kind kind, AvfxBase[] parts, string english, AvfxBase random = null ) => list.Add( Make( path, group, sub, english, kind, parts, note, random ) );
            if( letter.Length > 0 && item is AvfxInt number ) {
                if( owner?.Selectors.Find( s => ReferenceEquals( s.Target, item ) ) is { } link ) { One( Kind.Link, [item], number.DisplayName ); list[^1].Link = link; continue; }
                if( letter == "L:" && tag == "ClNo" ) { One( Kind.Clip, [item], number.DisplayName ); continue; }
                if( tag == "BPID" ) { One( Kind.Named, [item], number.DisplayName ); continue; }
            }
            switch( item ) {
                case AvfxCurveColor colour:
                    list.Add( Make( path, group, sub, colour.Name, Kind.Colour, [colour], note ) );
                    var prefix = tag == "Col" ? "" : UiText.Text( colour.Name );
                    foreach( var (part, random) in new[] { (colour.A, colour.RanA), (colour.Bri, colour.RBri), (colour.SclR, colour.RanR), (colour.SclG, colour.RanG), (colour.SclB, colour.RanB), (colour.SclA, null) } ) {
                        var at = $"{path}/{part.GetAvfxName()}";
                        var about = Notes.GetValueOrDefault( at ) ?? new Note( note.Group, false, false, null, "", "", "" );
                        about = about with { Name = part.GetAvfxName() switch { "A" => "透明度¦Opacity", "Bri" => "亮度¦Brightness", "SclR" => "红色倍率¦Red scale", "SclG" => "绿色倍率¦Green scale", "SclB" => "蓝色倍率¦Blue scale", _ => "透明度倍率¦Opacity scale" } };
                        list.Add( Make( at, note.Group, sub, part.Name, Kind.Curve, [colour, part], about, random, 0, prefix ) );
                    }
                    break;
                case AvfxCurve3Axis or AvfxCurve2Axis: One( Kind.Curve, [item], ( ( AvfxCurveBase )item ).Name ); break;
                case AvfxCurveData { IsColor: false } curve: {
                    var random = items.OfType<AvfxCurveData>().FirstOrDefault( c => c.Name == curve.Name + " Random" );
                    if( random != null ) taken.Add( random );
                    One( Kind.Curve, [curve, curve], curve.Name, random );
                    break;
                }
                case AvfxSimpleColors colours when items.OfType<AvfxSimpleFrames>().FirstOrDefault() is { } frames:
                    taken.Add( frames );
                    for( var i = 0; i < 4; i++ ) list.Add( Make( $"{path}/{i}", group, sub, $"Color {i + 1}", Kind.SimpleColour, [colours, frames], note with { Name = $"颜色 {i + 1}¦Color {i + 1}" }, null, i ) );
                    break;
                case AvfxIntList or AvfxInt when tag is "MdNo" or "MNO" && above == "Data/": One( Kind.Models, [item], "Model" ); break;
                default:
                    var held = item.HeldType;
                    if( held == null ) One( Kind.Other, [item], item.DisplayName ?? tag );
                    else if( held.IsEnum ) One( item.GetType().Name.StartsWith( "AvfxFlag" ) ? Kind.Other : Kind.Choice, [item], item.DisplayName );
                    else if( held == typeof( bool? ) ) One( Kind.Switch, [item], item.DisplayName );
                    else if( held == typeof( int ) || held == typeof( float ) ) {
                        AvfxBase[] parts = [item, .. Joined.GetValueOrDefault( tag, [] ).Select( t => items.FirstOrDefault( i => i.GetAvfxName() == t ) ).Where( i => i != null )];
                        foreach( var part in parts ) taken.Add( part );
                        One( tag == "RvR" ? Kind.Rgb : Kind.Numbers, parts, item.DisplayName );
                    }
                    else One( Kind.Other, [item], item.DisplayName ?? tag );
                    break;
            }
        }
    }

    // ===== Values =====

    public static AvfxCurveData[] Axes( AvfxBase curve ) => curve switch { AvfxCurve3Axis c => [c.X, c.Y, c.Z], AvfxCurve2Axis c => [c.X, c.Y], AvfxCurveData c => [c], _ => [] };
    public static AvfxCurveData[] RandomAxes( AvfxBase curve ) => curve switch { AvfxCurve3Axis c => [c.RX, c.RY, c.RZ], AvfxCurve2Axis c => [c.RX, c.RY], _ => [] };

    /// <summary>The setting that says which axes follow which.</summary>
    public static AvfxBase ConnectOf( AvfxBase curve ) => curve switch { AvfxCurve3Axis c => c.AxisConnectType, AvfxCurve2Axis c => c.AxisConnectType, _ => null };

    /// <summary>The axis another takes its value from: itself, unless it is joined to one ("X_YZ": Y and Z follow X).</summary>
    public static int DriverOf( AvfxBase curve, int axis ) {
        var name = ConnectOf( curve ) is { } connect && connect.IsAssigned() ? connect.Held.ToString() : "";
        return name.Length > 2 && name[1] == '_' && name[2..].Contains( "XYZ"[axis] ) ? "XYZ".IndexOf( name[0] ) : axis;
    }

    /// <summary>What a curve is worth without keys: 1 for sizes, opacity and brightness, 0 for the rest.</summary>
    public static float RestOf( Field field, AvfxCurveData part ) => field.Items[0] is AvfxCurveColor || field.Path == "ARs" || field.English.Contains( "Scale" ) || field.English.Contains( "Scaling" ) ? 1 : 0;

    /// <summary>Whether its value without keys is certain, so it can be shown as a number to change.</summary>
    public static bool RestKnown( Field field ) => field.Items[0] is AvfxCurveColor || Key( field.Path ) is "Pos" or "Prp/Pos" or "Rot" or "Scl" or "Gra" or "ARs" or "UvSt/Scl" or "UvSt/Scr" or "UvSt/Rot";

    public static bool Keyed( AvfxCurveData curve ) => VfxEditor.Standalone.Preview.CurveEval.Has( curve );

    /// <summary>Whether a setting differs from what it usually is.</summary>
    public static bool Changed( Field field ) {
        switch( field.Kind ) {
            case Kind.Choice or Kind.Numbers or Kind.Switch or Kind.Named or Kind.Rgb:
                if( field.Path is "PrVT" or "EVT" or "BnVr" or "EfVT" or "RvS" or "Ver" ) return false;
                for( var i = 0; i < field.Items.Length; i++ ) {
                    var item = field.Items[i];
                    if( item.IsAssigned() && Math.Abs( Number( item.Held ) - Usual( field, i ) ) > 1e-4 ) return true;
                }
                return false;
            case Kind.Curve: {
                var axes = field.Items.Length > 1 ? [( AvfxCurveData )field.Items[1]] : Axes( field.Items[0] );
                if( !field.Items[0].IsAssigned() ) return false;
                AvfxCurveData[] random = [.. RandomAxes( field.Items[0] ), .. field.Random is AvfxCurveData r ? [r] : Array.Empty<AvfxCurveData>()];
                return axes.Any( a => Keyed( a ) && ( a.Keys.Count > 1 || MathF.Abs( a.Keys[0].Data.Value.Z - RestOf( field, a ) ) > 1e-4f ) ) || random.Any( a => Keyed( a ) && a.Keys.Any( k => k.Data.Value.Z != 0 ) );
            }
            case Kind.Colour: return field.Items[0] is AvfxCurveColor c && c.IsAssigned() && Keyed( c.RGB ) && ( c.RGB.Keys.Count > 1 || c.RGB.Keys[0].Data.Value != System.Numerics.Vector3.One );
            case Kind.Texture: return Used( ( AvfxParticleAttribute )field.Items[0] );
            case Kind.Link: return field.Link?.Choice != null;
            case Kind.Block: return field.Items[0].IsAssigned();
            case Kind.SimpleColour or Kind.Models: return field.Items[0].IsAssigned();
            default: return field.Items[0].IsAssigned() && !field.Items[0].AtDefault;
        }
    }

    /// <summary>The usual value of a part. Of joined values the table gives the first; the far clip, radial direction and line length end elsewhere.</summary>
    public static double Usual( Field field, int part ) => field.Items[part].GetAvfxName() switch {
        "FaEd" => 60, "NeEd" => 1, "IRD1" => Math.PI, "LLax" => 0.5,
        _ => field.Note.Usual ?? Number( DefaultOf( field.Items[part] ) ),
    };

    private static object DefaultOf( AvfxBase item ) => item.GetType().GetField( "Default" )?.GetValue( item );

    public static double Number( object held ) => held switch { bool on => on ? 1 : 0, int i => i, float f => f, Enum e => Convert.ToInt32( e ), _ => 0 };

    /// <summary>Whether a texture layer does anything: switched on, or with a picture chosen.</summary>
    public static bool Used( AvfxParticleAttribute layer ) => layer.IsAssigned() && ( On( layer )?.Held is true || TexturesOf( layer ).Any( t => t != null ) );
    public static AvfxBase On( AvfxParticleAttribute layer ) => Children( layer ).FirstOrDefault( c => c.GetAvfxName() == "bEna" );
    public static IEnumerable<AvfxTexture> TexturesOf( AvfxParticleAttribute layer ) => layer.NodeSelects.SelectMany( s => s switch {
        AvfxNodeSelect<AvfxTexture> one => [one.Selected], AvfxNodeSelectList<AvfxTexture> many => many.Selected, _ => Enumerable.Empty<AvfxTexture>(),
    } );

    // ===== Self-test =====

    /// <summary>What the lists leave out, have twice, or do not undo cleanly in this effect.</summary>
    public static IEnumerable<string> Check( AvfxFile file, HashSet<string> seen ) {
        var before = file.ToBytes();
        List<AvfxBase> parts = [file.Main, .. EffectBatch.All( file ).Where( n => n is not (AvfxTexture or AvfxModel) )];
        foreach( var p in parts ) {
            var name = ( p as AvfxNode )?.GetText() ?? "the effect";
            var fields = Of( [p] );
            foreach( var f in fields ) seen.Add( LetterOf( p ) + Key( f.Path ) );
            foreach( var twice in fields.GroupBy( f => f.Path ).Where( g => g.Count() > 1 ) ) yield return $"{name}: {twice.Key} is there {twice.Count()} times";
            // Curves count with all they hold: their keys are in the timeline, their looping in the row's menu
            var shown = new HashSet<AvfxBase>( ReferenceEqualityComparer.Instance );
            void Take( AvfxBase item, bool deep ) { if( item != null && shown.Add( item ) && deep ) foreach( var c in Children( item ) ) Take( c, true ); }
            foreach( var c in Children( p ) ) if( Counted( p, c ) ) Take( c, false );
            foreach( var f in fields ) {
                foreach( var item in f.Items ) Take( item, f.Kind is Kind.Curve or Kind.Colour );
                Take( f.Random, true );
                if( f.Kind == Kind.Texture ) foreach( var c in Children( f.Items[0] ).Where( c => c.GetAvfxName() is "bEna" or "TxNo" or "TLst" ) ) Take( c, false );
            }
            var left = new List<string>();
            void Look( AvfxBase item, string at ) {
                foreach( var c in Children( item ) ) {
                    if( shown.Contains( c ) && c is not (AvfxParticleAttribute or AvfxData or AvfxLife or AvfxBinderProperties) ) continue;
                    if( Children( c ).Any() ) Look( c, $"{at}{c.GetAvfxName()}/" );
                    else if( !shown.Contains( c ) ) left.Add( at + c.GetAvfxName() );
                }
            }
            Look( p, "" );
            if( p is AvfxParticle particle ) foreach( var uv in particle.UvSets ) Look( uv, "UvSt/" );
            // The entries of its lists
            List<Field> entries = [];
            foreach( var (entry, settings) in Entries( p ) ) {
                var own = OfEntry( ( AvfxNode )p, entry, "" );
                foreach( var f in own ) seen.Add( ( entry is AvfxEmitterItem ? "I:" : entry is AvfxTimelineItem ? "L:" : "S:" ) + f.Path );
                foreach( var s in settings ) if( own.Count( f => f.Items.Contains( s ) ) != 1 ) left.Add( $"entry/{s.GetAvfxName()}" );
                entries.AddRange( own );
            }
            foreach( var at in left ) yield return $"{name}: {at} is not in the list";

            // Everything changed in one drag, then undone in one step
            var plain = fields.Concat( entries ).Where( f => f.Kind is Kind.Numbers or Kind.Switch or Kind.Named or Kind.Rgb && f.Items.All( i => i.HeldType != null ) ).ToList();
            var curves = p is AvfxNode ? fields.Where( f => f.Kind == Kind.Curve && f.Items.Length == 1 && ConnectOf( f.Items[0] ) == null ).ToList() : [];
            if( plain.Count + curves.Count == 0 ) continue;
            file.Command.Gesture = new();
            for( var round = 0; round < 2; round++ ) file.Command.ExecuteAutomation( () => {
                foreach( var f in plain ) foreach( var item in f.Items ) item.Hold( item.Held switch { int i => i + 1, float x => x + 1, bool on => !on, _ => ( object )true } );
            } );
            foreach( var f in curves ) new EffectBatch( file, [] ).AddToCurves( [(( AvfxNode )p, f.Items[0], ( AvfxCurveData )f.Items[0], 0)], 1 );
            file.Command.Gesture = null;
            if( file.ToBytes().AsSpan().SequenceEqual( before ) ) yield return $"{name}: the changes were not written";
            file.Command.TryUndo();
            if( !file.ToBytes().AsSpan().SequenceEqual( before ) ) yield return $"{name}: undo did not give the same file back";
        }
    }

    private static IEnumerable<(object Entry, IReadOnlyList<AvfxBase> Settings)> Entries( AvfxBase part ) => part switch {
        AvfxEmitter e => e.Particles.Concat( e.Emitters ).Select( i => (( object )i, i.Settings) ),
        AvfxTimeline t => t.Items.Select( i => (( object )i, i.Settings) ),
        AvfxScheduler s => s.Items.Concat( s.Triggers ).Select( i => (( object )i, i.Settings) ),
        _ => [],
    };
}
