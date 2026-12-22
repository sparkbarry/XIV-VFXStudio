using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Full-window AE Dark Start Page & Project Hub faithfully matching Figma Artboard 11 (启动页与工程中心):
/// quick actions, 8 exportable blank-file creators, 4 task workspace cards, unified multi-format recent files list,
/// first-launch device language selector, MIT License viewer, and a persistent "show on launch" toggle.
/// </summary>
internal sealed class StartPage( HostUi ui ) {
    public const string ProjectUrl = "https://github.com/sparkbarry/XIV-VFXStudio";
    public const string IssuesUrl = "https://github.com/sparkbarry/XIV-VFXStudio/issues";
    public const string QqGroup = "1136618652";

    public bool IsOpen;
    public bool ShowFirstRunLanguage;
    public bool ShowLicenseModal;

    private List<(string Name, string Path)>? Templates;
    private int RecentFilter; // 0=All, 1=Projects&Mods, 2=VFX, 3=Pose&Rig, 4=Material&Shader, 5=Skill&Audio
    private Language PendingLanguage = Language.Chinese;
    private bool PendingInit;
    private static global::Dalamud.Interface.Textures.ISharedImmediateTexture? BrandIconTex;
    private static bool BrandIconTried;

    /// <summary>Draws the official Figma AE-indigo "Vfx" app icon at the given screen rectangle.</summary>
    public static unsafe void DrawBrandIcon( ImDrawListPtr draw, Vector2 pos, float size ) {
        if( !BrandIconTried ) {
            BrandIconTried = true;
            var iconPath = Path.Combine( AppContext.BaseDirectory, "Assets", "app_icon.png" );
            if( File.Exists( iconPath ) ) BrandIconTex = Dalamud.TextureProvider?.GetFromFile( iconPath );
        }
        var wrap = BrandIconTex?.GetWrapOrDefault();
        if( wrap != null && wrap.Handle.Handle != 0 ) {
            draw.AddImage( new ImTextureRef( null, wrap.Handle ), pos, pos + new Vector2( size, size ) );
            return;
        }
        // Exact AE-indigo + lavender "Vfx" vector fallback
        var r = MathF.Max( 3f, size * 0.21f );
        draw.AddRectFilled( pos, pos + new Vector2( size, size ), 0xFF381010, r );
        draw.AddRect( pos, pos + new Vector2( size, size ), 0xFFEB8A88, r, 0, MathF.Max( 1.2f, size * 0.06f ) );
        var txt = "Vfx";
        var sz = ImGui.CalcTextSize( txt );
        draw.AddText( pos + ( new Vector2( size, size ) - sz ) * 0.5f, 0xFFFFB4B5, txt );
    }

    private const string MitLicenseText = """
MIT License

Copyright (c) 2026 XIV-VFXStudio Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

------------------------------------------------------------------------
Third-Party Attribution:
- Core format parsers & editor foundations derived from FFXIV VFXEditor (MIT License).
""";

    /// <summary>The example effects that come with the editor: every description (.json) in examples/, found above the program.</summary>
    private static List<(string Name, string Path)> FindTemplates() {
        for( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir != null; dir = dir.Parent ) {
            var examples = Path.Combine( dir.FullName, "examples" );
            if( !Directory.Exists( examples ) ) continue;
            return [.. Directory.GetDirectories( examples ).OrderBy( d => d )
                .SelectMany( d => Directory.GetFiles( d, "*.json" ).OrderBy( f => f ).Select( f => ($"{Path.GetFileName( d )} / {Path.GetFileNameWithoutExtension( f )}", f) ) )];
        }
        return [];
    }

    public void Dismiss() => IsOpen = false;

    public void Open() {
        IsOpen = true;
    }

    /// <summary>Full-canvas Figma Start Page overlay covering the workbench area (toggleable & closeable).</summary>
    public unsafe void DrawOverlay( float statusBarHeight ) {
        if( ShowLicenseModal ) DrawLicenseWindow();

        if( !IsOpen && !ShowFirstRunLanguage ) return;

        var viewport = ImGui.GetMainViewport();
        var scale = ImGuiHelpers.GlobalScale;
        var areaPos = viewport.WorkPos;
        var areaSize = new Vector2( viewport.WorkSize.X, MathF.Max( 200, viewport.WorkSize.Y - statusBarHeight ) );

        if( IsOpen ) {
            ImGui.SetNextWindowViewport( viewport.ID );
            ImGui.SetNextWindowPos( areaPos );
            ImGui.SetNextWindowSize( areaSize );
            ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, Vector2.Zero );
            ImGui.PushStyleVar( ImGuiStyleVar.WindowRounding, 0 );
            ImGui.PushStyleVar( ImGuiStyleVar.WindowBorderSize, 0 );
            ImGui.PushStyleColor( ImGuiCol.WindowBg, new Vector4( 0.086f, 0.086f, 0.090f, 1f ) ); // #161617 AE backdrop

            var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize
                | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollbar;
            if( ImGui.Begin( "##StudioStartPage", flags ) ) {
                if( !ShowFirstRunLanguage && !ShowLicenseModal && ImGui.IsKeyPressed( ImGuiKey.Escape ) ) Dismiss();

                var headerH = 52 * scale;
                var footerH = 40 * scale;
                DrawHeader( areaPos, areaSize.X, headerH, scale );

                // Centered responsive main body
                var bodyPadX = MathF.Max( 20 * scale, ( areaSize.X - 1260 * scale ) * 0.5f );
                var bodyH = MathF.Max( 120, areaSize.Y - headerH - footerH );
                ImGui.SetCursorPos( new Vector2( bodyPadX, headerH ) );
                ImGui.BeginChild( "##StartBody", new Vector2( areaSize.X - bodyPadX * 2, bodyH ), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar );
                DrawMainGrid( areaSize.X - bodyPadX * 2, bodyH, scale );
                ImGui.EndChild();

                DrawFooter( areaPos + new Vector2( 0, headerH + bodyH ), areaSize.X, footerH, scale );
            }
            ImGui.End();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar( 3 );
        }

        if( ShowFirstRunLanguage ) DrawFirstRunLanguageOverlay( areaPos, areaSize, scale );
    }

    private void DrawHeader( Vector2 origin, float width, float height, float scale ) {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( origin, origin + new Vector2( width, height ), 0xFF1D1D1D );
        draw.AddLine( origin + new Vector2( 0, height - 1 ), origin + new Vector2( width, height - 1 ), 0xFF323232 );

        var padX = 20 * scale;
        // Official Figma AE-indigo "Vfx" app icon
        var badgeSize = 28 * scale;
        var badgePos = origin + new Vector2( padX, ( height - badgeSize ) * 0.5f );
        DrawBrandIcon( draw, badgePos, badgeSize );

        // Title + subtitle
        var textX = padX + badgeSize + 10 * scale;
        var lineY = ( height - ImGui.GetTextLineHeight() ) * 0.5f;
        draw.AddText( origin + new Vector2( textX, lineY ), 0xFFF2F2F2, "XIV-VFXStudio" );
        var titleW = ImGui.CalcTextSize( "XIV-VFXStudio" ).X;
        var ver = ui.GameVersionText;
        var sub = string.IsNullOrEmpty( ver )
            ? Gui.T( "独立桌面创作套件¦Standalone Desktop Suite" )
            : $"{Gui.T( "独立桌面创作套件¦Standalone Desktop Suite" )} · FFXIV {ver}";
        draw.AddText( origin + new Vector2( textX + titleW + 10 * scale, lineY ), 0xFF8C8C8C, sub );

        // Right status pills & buttons
        ImGui.SetCursorPos( new Vector2( padX, ( height - ImGui.GetFrameHeight() ) * 0.5f ) );
        var gameOk = ui.HasGameInstall;
        var gameText = gameOk
            ? Gui.T( "游戏数据已就绪¦Game Data Ready" ) + ( string.IsNullOrEmpty( ver ) ? "" : $" [{ver}]" )
            : Gui.T( "仅本地文件模式¦Local Files Only" );
        var blenderText = ui.BlenderConnected
            ? Gui.T( "Blender 已连接¦Blender Connected" )
            : Gui.T( "Blender 插件待命¦Blender Standby" );
        var settingsLabel = $"{FontAwesomeIcon.Cog.ToIconString()} {Gui.T( "设置与快捷键¦Settings & Keys" )}";
        var closeLabel = $"{FontAwesomeIcon.Times.ToIconString()} {Gui.T( "进入工作区¦Workspace" )}";

        var style = ImGui.GetStyle();
        var btnPad = style.FramePadding.X * 2;
        var pillW1 = ImGui.CalcTextSize( gameText ).X + 24 * scale;
        var pillW2 = ImGui.CalcTextSize( blenderText ).X + 24 * scale;
        var settingsW = ImGui.CalcTextSize( settingsLabel ).X + btnPad + 6 * scale;
        var closeW = ImGui.CalcTextSize( closeLabel ).X + btnPad + 6 * scale;
        var totalRight = pillW1 + pillW2 + settingsW + closeW + 34 * scale;
        var rightStart = MathF.Max( textX + titleW + 260 * scale, width - padX - totalRight );

        // Status pill 1: Game data
        var pillH = 24 * scale;
        var pillY = origin.Y + ( height - pillH ) * 0.5f;
        var p1 = new Vector2( origin.X + rightStart, pillY );
        draw.AddCircleFilled( p1 + new Vector2( 8 * scale, pillH * 0.5f ), 4 * scale, gameOk ? 0xFF68C962u : 0xFF4FB3E8u );
        draw.AddText( p1 + new Vector2( 16 * scale, ( pillH - ImGui.GetTextLineHeight() ) * 0.5f ), gameOk ? 0xFF7EDB78u : 0xFF90C8F0u, gameText );

        // Status pill 2: Blender
        var p2 = new Vector2( p1.X + pillW1 + 8 * scale, pillY );
        draw.AddCircleFilled( p2 + new Vector2( 8 * scale, pillH * 0.5f ), 4 * scale, ui.BlenderConnected ? 0xFF68C962u : 0xFF707070u );
        draw.AddText( p2 + new Vector2( 16 * scale, ( pillH - ImGui.GetTextLineHeight() ) * 0.5f ), ui.BlenderConnected ? 0xFF7EDB78u : 0xFF909090u, blenderText );

        // Buttons
        ImGui.SetCursorPos( new Vector2( rightStart + pillW1 + pillW2 + 18 * scale, ( height - ImGui.GetFrameHeight() ) * 0.5f ) );
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 5 * scale );
        ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.16f, 0.16f, 0.17f, 1f ) );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.22f, 0.22f, 0.24f, 1f ) );
        if( ImGui.Button( settingsLabel + "##StartSettings", new Vector2( settingsW, 0 ) ) ) ShortcutWindow.IsOpen = true;
        ImGui.SameLine( 0, 8 * scale );
        if( ImGui.Button( closeLabel + "##StartClose", new Vector2( closeW, 0 ) ) ) Dismiss();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "关闭启动页并进入主工作区（Esc）¦Close Start Page and enter workspace (Esc)" );
        ImGui.PopStyleColor( 2 );
        ImGui.PopStyleVar();
    }

    private void DrawMainGrid( float availW, float availH, float scale ) {
        var gap = 18 * scale;
        var padY = 18 * scale;
        var leftW = Math.Clamp( availW * 0.26f, 260 * scale, 330 * scale );
        var rightW = MathF.Max( 300 * scale, availW - leftW - gap );
        var innerH = MathF.Max( 120, availH - padY * 2 );

        ImGui.SetCursorPos( new Vector2( 0, padY ) );
        ImGui.BeginChild( "##StartLeft", new Vector2( leftW, innerH ), ImGuiChildFlags.None );
        DrawLeftColumn( leftW, scale );
        ImGui.EndChild();

        ImGui.SetCursorPos( new Vector2( leftW + gap, padY ) );
        ImGui.BeginChild( "##StartRight", new Vector2( rightW, innerH ), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar );
        DrawRightColumn( rightW, scale );
        ImGui.EndChild();
    }

    private void DrawLeftColumn( float width, float scale ) {
        // ===== Card 1: Start Creating =====
        ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 0.125f, 0.125f, 0.130f, 1f ) ); // #202021
        ImGui.PushStyleColor( ImGuiCol.Border, new Vector4( 0.20f, 0.20f, 0.21f, 1f ) );
        ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 8 * scale );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 16, 14 ) * scale );

        var btnH = 34 * scale;
        if( ImGui.BeginChild( "##CardCreate", new Vector2( width, 0 ), ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar ) ) {
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.95f, 0.95f, 0.96f, 1f ) );
            Gui.TextUnformatted( "开始创作¦Start Creating" );
            ImGui.PopStyleColor();
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.56f, 0.56f, 0.59f, 1f ) );
            ImGui.TextWrapped( Gui.T( "支持直接拖入 .vfxproj / .pmp / .avfx / .pap / .tmb / .png 到任意位置¦Drag & drop .vfxproj, .pmp, .avfx, .pap, .tmb, .png anywhere to open" ) );
            ImGui.PopStyleColor();
            ImGui.Dummy( new Vector2( 0, 6 * scale ) );

            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 5 * scale );

            // Primary blue CTA
            ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
            ImGui.PushStyleColor( ImGuiCol.ButtonActive, Gui.AeBlueActive );
            if( ImGui.Button( $"{FontAwesomeIcon.Plus.ToIconString()}  {Gui.T( "新建空白工程 (.avfx)¦New Blank Project (.avfx)" )}##StartNewProj", new Vector2( innerW, btnH ) ) ) {
                ui.NewEffect();
                Dismiss();
            }
            ImGui.PopStyleColor( 3 );

            ImGui.Dummy( new Vector2( 0, 3 * scale ) );
            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.165f, 0.165f, 0.175f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.22f, 0.22f, 0.24f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonActive, new Vector4( 0.25f, 0.25f, 0.28f, 1f ) );

            if( ImGui.Button( $"{FontAwesomeIcon.Magic.ToIconString()}  {Gui.T( "从特效模板开始…¦Start From a Template…" )}##StartTemplate", new Vector2( innerW, btnH ) ) ) ui.OpenTemplates();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "刀光、法阵、落雷、护盾、火焰、羽翼等现成效果：选好颜色和大小直接生成¦Slashes, circles, lightning, shields, flames, wings and more: choose colours and size" );

            ImGui.Dummy( new Vector2( 0, 3 * scale ) );
            if( ImGui.Button( $"{FontAwesomeIcon.FolderOpen.ToIconString()}  {Gui.T( "打开本地文件或工程…¦Open Local File or Project…" )}##StartOpenLocal", new Vector2( innerW, btnH ) ) ) {
                if( ui.OpenLocalFileDialog() ) Dismiss();
            }

            ImGui.Dummy( new Vector2( 0, 3 * scale ) );
            ImGui.BeginDisabled( !ui.HasGameInstall );
            if( ImGui.Button( $"{FontAwesomeIcon.Search.ToIconString()}  {Gui.T( "从游戏数据搜索文件 (Ctrl+G)¦Browse Game Files (Ctrl+G)" )}##StartOpenGame", new Vector2( innerW, btnH ) ) ) {
                Dismiss();
                ui.OpenGameDialog = true;
            }
            ImGui.Dummy( new Vector2( 0, 3 * scale ) );
            if( ImGui.Button( $"{FontAwesomeIcon.ExchangeAlt.ToIconString()}  {Gui.T( "替换装备、宠物、坐骑模型…¦Replace a Gear, Minion or Mount Model…" )}##StartSwap", new Vector2( innerW, btnH ) ) ) {
                Dismiss();
                ui.UseWorkspace( 2 );
                ui.OpenSwap( front: true );
            }
            ImGui.EndDisabled();
            if( !ui.HasGameInstall && ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) )
                Gui.SetTooltip( "未安装游戏或未检测到游戏目录时，仍可打开本地文件和工程；读取游戏数据需要有效的 FFXIV 安装目录。¦You can still open local files and projects without a game install. Reading game data requires a valid FFXIV install." );

            ImGui.Dummy( new Vector2( 0, 3 * scale ) );
            if( ImGui.Button( $"{FontAwesomeIcon.BoxOpen.ToIconString()}  {Gui.T( "导入 Penumbra 模组包 (.pmp)¦Import Penumbra Mod (.pmp)" )}##StartOpenMod", new Vector2( innerW, btnH ) ) ) {
                if( ui.OpenModDialog() ) Dismiss();
            }

            ImGui.PopStyleColor( 3 );
            ImGui.PopStyleVar();
        }
        ImGui.EndChild();

        ImGui.Dummy( new Vector2( 0, 14 * scale ) );

        // ===== Card 2: Quick Blank Files (2x4 grid, matching Figma) =====
        if( ImGui.BeginChild( "##CardBlank", new Vector2( width, 0 ), ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar ) ) {
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.90f, 0.90f, 0.92f, 1f ) );
            Gui.TextUnformatted( "一键新建文件（支持单独导出）¦Quick New File (Exportable)" );
            ImGui.PopStyleColor();
            ImGui.Dummy( new Vector2( 0, 6 * scale ) );

            var items = new (string Ext, string Label, uint Dot, int Workspace)[] {
                ("avfx", ".avfx 特效¦.avfx VFX", 0xFFEB8026u, 0),
                ("pap",  ".pap 动作¦.pap Anim",  0xFFE8A84Fu, 1),
                ("tmb",  ".tmb 技能轨¦.tmb Skill", 0xFF5A9FE0u, 3),
                ("scd",  ".scd 音效¦.scd Audio", 0xFF7EB338u, 3),
                ("phyb", ".phyb 物理¦.phyb Phys", 0xFF6BC98Cu, 1),
                ("sklb", ".sklb 骨骼¦.sklb Rig",  0xFFE88C8Fu, 1),
                ("shpk", ".shpk 着色¦.shpk Shdr", 0xFFCE6BC7u, 2),
                ("mtrl", ".mtrl 材质¦.mtrl Mtrl", 0xFFE09F4Fu, 2),
            };

            var availX = ImGui.GetContentRegionAvail().X;
            var colGap = 8 * scale;
            var cellW = ( availX - colGap ) * 0.5f;
            var cellH = 32 * scale;
            var draw = ImGui.GetWindowDrawList();

            for( var i = 0; i < items.Length; i++ ) {
                var (ext, label, dot, ws) = items[i];
                if( i % 2 == 1 ) ImGui.SameLine( 0, colGap );
                var pos = ImGui.GetCursorScreenPos();
                var clicked = ImGui.InvisibleButton( $"##blank_{ext}", new Vector2( cellW, cellH ) );
                var hovered = ImGui.IsItemHovered();
                var bg = hovered ? 0xFF2D2E32u : 0xFF232325u;
                var border = hovered ? dot : 0xFF343438u;
                draw.AddRectFilled( pos, pos + new Vector2( cellW, cellH ), bg, 5 * scale );
                draw.AddRect( pos, pos + new Vector2( cellW, cellH ), border, 5 * scale );
                var dotS = 7 * scale;
                draw.AddRectFilled( pos + new Vector2( 10 * scale, ( cellH - dotS ) * 0.5f ), pos + new Vector2( 10 * scale + dotS, ( cellH + dotS ) * 0.5f ), dot, 2 * scale );
                var textColor = !global::VfxEditor.Standalone.Core.BlankFiles.Available( ext ) ? 0xFF6E6E72u : hovered ? 0xFFFFFFFFu : 0xFFDADADCu;
                draw.AddText( pos + new Vector2( 24 * scale, ( cellH - ImGui.GetTextLineHeight() ) * 0.5f ), textColor, Gui.T( label ) );
                var available = global::VfxEditor.Standalone.Core.BlankFiles.Available( ext );
                if( hovered ) Gui.SetTooltip( global::VfxEditor.Standalone.Core.BlankFiles.NewTooltip( ext ) );
                if( clicked && available ) {
                    ui.UseWorkspace( ws );
                    ui.CreateBlankByExtension( ext );
                    Dismiss();
                }
            }
        }
        ImGui.EndChild();

        ImGui.Dummy( new Vector2( 0, 14 * scale ) );

        // ===== Card 3: Community & Feedback (QQ Group + GitHub Repo / Issues) =====
        if( ImGui.BeginChild( "##CardCommunity", new Vector2( width, 0 ), ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar ) ) {
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.90f, 0.90f, 0.92f, 1f ) );
            Gui.TextUnformatted( "社区交流与问题反馈¦Community & Feedback" );
            ImGui.PopStyleColor();
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.62f, 0.64f, 0.68f, 1f ) );
            ImGui.TextWrapped( Gui.T( "使用问题、Bug 或建议可通过 QQ 群或 GitHub Issues 反馈。¦Report bugs or submit feedback via QQ Group or GitHub Issues." ) );
            ImGui.PopStyleColor();
            ImGui.Dummy( new Vector2( 0, 4 * scale ) );

            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 5 * scale );

            // QQ Group row (click to copy)
            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.14f, 0.21f, 0.28f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.18f, 0.28f, 0.38f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.72f, 0.88f, 1f, 1f ) );
            if( ImGui.Button( $"{FontAwesomeIcon.Users.ToIconString()}  {Gui.T( $"讨论 QQ 群：{QqGroup}（点击复制）¦QQ Group: {QqGroup} (Click to copy)" )}##StartQq", new Vector2( innerW, 28 * scale ) ) ) {
                ImGui.SetClipboardText( QqGroup );
                ui.Notify( $"已复制讨论 QQ 群号：{QqGroup}¦Copied QQ Group: {QqGroup}" );
            }
            ImGui.PopStyleColor( 3 );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"点击复制讨论 QQ 群号 {QqGroup}¦Click to copy QQ Group {QqGroup}" );

            ImGui.Dummy( new Vector2( 0, 3 * scale ) );

            // GitHub Repo & Issues buttons side by side
            var gap = 6 * scale;
            var halfW = ( innerW - gap ) * 0.5f;
            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.165f, 0.165f, 0.18f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.23f, 0.23f, 0.26f, 1f ) );
            if( ImGui.Button( $"{FontAwesomeIcon.Globe.ToIconString()} {Gui.T( "项目地址¦GitHub Repo" )}##StartRepo", new Vector2( halfW, 28 * scale ) ) ) {
                UpdateService.OpenReleasesPage( ProjectUrl );
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( ProjectUrl );
            ImGui.SameLine( 0, gap );
            if( ImGui.Button( $"{FontAwesomeIcon.Bug.ToIconString()} {Gui.T( "Issues 反馈¦Issues" )}##StartIssues", new Vector2( halfW, 28 * scale ) ) ) {
                UpdateService.OpenReleasesPage( IssuesUrl );
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( IssuesUrl );
            ImGui.PopStyleColor( 2 );
            ImGui.PopStyleVar();
        }
        ImGui.EndChild();

        ImGui.PopStyleVar( 2 );
        ImGui.PopStyleColor( 2 );
    }

    private void DrawRightColumn( float width, float scale ) {
        // ===== Top Row: Workspace Mode Cards (matching Figma) =====
        var cardGap = 12 * scale;
        var cardH = 74 * scale;
        var cards = new (FontAwesomeIcon Icon, string Title, string Sub, uint Border, uint TintBg, int Index)[] {
            (FontAwesomeIcon.Magic,   "特效工作区¦VFX Studio",      "AVFX / ATEX / 时间轴¦AVFX / ATEX / Timeline",  0xFFEB8026u, 0xFF241D18u, 0),
            (FontAwesomeIcon.Bone,    "动作与骨骼¦Pose & Rig",      "PAP / SKLB / 物理¦PAP / SKLB / Physics",  0xFFE8A040u, 0xFF231F1Au, 1),
            (FontAwesomeIcon.Palette, "材质与着色器¦Material",      "MTRL / SHPK / MDL¦MTRL / SHPK / MDL",       0xFFCE6BC7u, 0xFF241B23u, 2),
            (FontAwesomeIcon.Film,    "技能与模组¦Skill & Mod",     "TMB / SCD / ULD¦TMB / SCD / ULD",   0xFF5A9FE0u, 0xFF1D2126u, 3),
            (FontAwesomeIcon.BoxOpen, "打包与 SlotFX¦Pack & SlotFX", "选项组 / PMP / 装备特效¦Options / PMP / Gear effects",          0xFF6BC78Au, 0xFF1C2420u, 4),
        };
        var cardW = ( width - cardGap * ( cards.Length - 1 ) ) / cards.Length;

        var draw = ImGui.GetWindowDrawList();
        for( var i = 0; i < cards.Length; i++ ) {
            var c = cards[i];
            if( i > 0 ) ImGui.SameLine( 0, cardGap );
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton( $"##wsCard_{i}", new Vector2( cardW, cardH ) );
            var hovered = ImGui.IsItemHovered();
            draw.AddRectFilled( pos, pos + new Vector2( cardW, cardH ), hovered ? c.TintBg : 0xFF1E1E20u, 8 * scale );
            draw.AddRect( pos, pos + new Vector2( cardW, cardH ), hovered ? c.Border : ( ( c.Border & 0x00FFFFFFu ) | 0x88000000u ), 8 * scale, 0, hovered ? 1.8f : 1.1f );

            draw.PushClipRect( pos + new Vector2( 12 * scale, 8 * scale ), pos + new Vector2( cardW - 10 * scale, cardH - 8 * scale ), true );
            var title = $"{c.Icon.ToIconString()}  {Gui.T( c.Title )}";
            draw.AddText( pos + new Vector2( 14 * scale, 16 * scale ), 0xFFF4F4F4u, title );
            draw.AddText( pos + new Vector2( 14 * scale, 42 * scale ), 0xFF8C8C92u, Gui.T( c.Sub ) );
            draw.PopClipRect();

            if( clicked ) {
                ui.UseWorkspace( c.Index );
                Dismiss();
            }
        }

        ImGui.Dummy( new Vector2( 0, 14 * scale ) );
        if( Gui.Modern ) ui.Lessons.DrawStrip( width );

        // ===== Bottom Large Card: Recent Projects & Files =====
        var recentH = MathF.Max( 160 * scale, ImGui.GetContentRegionAvail().Y - scale );
        ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 0.125f, 0.125f, 0.130f, 1f ) );
        ImGui.PushStyleColor( ImGuiCol.Border, new Vector4( 0.20f, 0.20f, 0.21f, 1f ) );
        ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 8 * scale );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 18, 14 ) * scale );

        if( ImGui.BeginChild( "##CardRecent", new Vector2( width, recentH ), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar ) ) {
            // Header row: title + filter pills + clear button
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.94f, 0.94f, 0.95f, 1f ) );
            Gui.TextUnformatted( "最近打开的工程与文件¦Recent Projects & Files" );
            ImGui.PopStyleColor();

            var clearLabel = $"{FontAwesomeIcon.TrashAlt.ToIconString()} {Gui.T( "清空历史记录¦Clear History" )}";
            var clearW = ImGui.CalcTextSize( clearLabel ).X + 18 * scale;
            var allRecent = ui.Recent.All;
            ImGui.SameLine( MathF.Max( ImGui.GetCursorPosX() + 12 * scale, ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - clearW ) );
            ImGui.BeginDisabled( allRecent.Count == 0 );
            ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * scale );
            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.16f, 0.16f, 0.17f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.35f, 0.18f, 0.18f, 1f ) );
            if( ImGui.SmallButton( clearLabel + "##ClearRecent" ) ) ui.Recent.Clear();
            ImGui.PopStyleColor( 2 );
            ImGui.PopStyleVar();
            ImGui.EndDisabled();

            // Category filter pills
            ImGui.Dummy( new Vector2( 0, 4 * scale ) );
            var filters = new[] {
                "全部¦All", "工程/模组¦Projects/Mods", "特效/贴图¦VFX/Tex",
                "动作/骨骼¦Pose/Rig", "材质/着色¦Mtrl/Shpk", "技能/音效¦Skill/Audio",
            };
            ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * scale );
            for( var fi = 0; fi < filters.Length; fi++ ) {
                if( fi > 0 ) ImGui.SameLine( 0, 5 * scale );
                var active = RecentFilter == fi;
                ImGui.PushStyleColor( ImGuiCol.Button, active ? Gui.Accent : new Vector4( 0.16f, 0.16f, 0.17f, 1f ) );
                ImGui.PushStyleColor( ImGuiCol.ButtonHovered, active ? Gui.AeBlueActive : new Vector4( 0.22f, 0.22f, 0.24f, 1f ) );
                if( ImGui.SmallButton( Gui.T( filters[fi] ) + $"##rf{fi}" ) ) RecentFilter = fi;
                ImGui.PopStyleColor( 2 );
            }
            ImGui.PopStyleVar();

            ImGui.Dummy( new Vector2( 0, 6 * scale ) );

            var filtered = RecentFilter == 0
                ? allRecent.ToList()
                : allRecent.Where( e => RecentFiles.FilterGroupOf( e ) == RecentFilter ).ToList();

            var listAvail = ImGui.GetContentRegionAvail();
            ImGui.BeginChild( "##RecentList", listAvail, ImGuiChildFlags.None );
            if( filtered.Count == 0 ) {
                DrawEmptyRecentOrTemplates( scale );
            }
            else {
                var rowH = 54 * scale;
                var rowW = ImGui.GetContentRegionAvail().X;
                var listDraw = ImGui.GetWindowDrawList();
                RecentFiles.Entry? toRemove = null;

                for( var i = 0; i < filtered.Count; i++ ) {
                    var entry = filtered[i];
                    var pos = ImGui.GetCursorScreenPos();
                    var openBtnW = 54 * scale;
                    var openBtnH = 26 * scale;
                    var delW = 24 * scale;
                    var rightPad = 12 * scale;
                    var openBtnPos = new Vector2( pos.X + rowW - rightPad - openBtnW - delW - 4 * scale, pos.Y + ( rowH - openBtnH ) * 0.5f );
                    var delPos = new Vector2( pos.X + rowW - rightPad - delW, pos.Y + ( rowH - openBtnH ) * 0.5f );

                    ImGui.PushID( i );
                    var rowClicked = ImGui.InvisibleButton( "##recentRow", new Vector2( rowW, rowH ) );
                    var rowHovered = ImGui.IsItemHovered();
                    var mouse = ImGui.GetIO().MousePos;
                    var overDel = rowHovered && mouse.X >= delPos.X && mouse.X <= delPos.X + delW && mouse.Y >= delPos.Y && mouse.Y <= delPos.Y + openBtnH;
                    var overOpen = rowHovered && !overDel;
                    ImGui.PopID();

                    var isHighlight = rowHovered || i == 0;
                    var cardBg = rowHovered ? 0xFF332920u : i == 0 ? 0xFF2E261Eu : 0xFF242426u;
                    var cardBorder = isHighlight ? 0xFFEB8026u : 0xFF323236u;
                    listDraw.AddRectFilled( pos, pos + new Vector2( rowW, rowH ), cardBg, 6 * scale );
                    listDraw.AddRect( pos, pos + new Vector2( rowW, rowH ), cardBorder, 6 * scale, 0, rowHovered ? 1.5f : 1f );

                    // Colored format badge square
                    var badgeCol = RecentFiles.ColorOf( entry.Extension, entry.Source );
                    var sq = 10 * scale;
                    listDraw.AddRectFilled( pos + new Vector2( 14 * scale, ( rowH - sq ) * 0.5f ), pos + new Vector2( 14 * scale + sq, ( rowH + sq ) * 0.5f ), badgeCol, 2.5f * scale );

                    // Timestamp on right of text
                    var timeStr = RecentFiles.FormatRelativeTime( entry.LastOpenedUtc );
                    var timeW = ImGui.CalcTextSize( timeStr ).X;
                    var timeX = openBtnPos.X - timeW - 14 * scale;

                    // Title + subtitle clipped cleanly before timestamp
                    var txtLeft = pos.X + 34 * scale;
                    var txtRight = MathF.Max( txtLeft + 80 * scale, timeX - 10 * scale );
                    listDraw.PushClipRect( new Vector2( txtLeft, pos.Y + 4 * scale ), new Vector2( txtRight, pos.Y + rowH - 4 * scale ), true );
                    listDraw.AddText( new Vector2( txtLeft, pos.Y + 9 * scale ), 0xFFF4F4F4u, entry.DisplayName );
                    var subLine = $"{RecentFiles.CategoryLabel( entry )}  ·  {entry.Path}";
                    listDraw.AddText( new Vector2( txtLeft, pos.Y + 29 * scale ), 0xFF8C8C92u, subLine );
                    listDraw.PopClipRect();

                    // Relative time
                    listDraw.AddText( new Vector2( timeX, pos.Y + ( rowH - ImGui.GetTextLineHeight() ) * 0.5f ), isHighlight ? 0xFFE8A84Fu : 0xFF808088u, timeStr );

                    // "Open" pill button
                    var btnBg = isHighlight ? 0xFFEB8026u : 0xFF303034u;
                    listDraw.AddRectFilled( openBtnPos, openBtnPos + new Vector2( openBtnW, openBtnH ), btnBg, 4 * scale );
                    var openTxt = Gui.T( "打开¦Open" );
                    var openSz = ImGui.CalcTextSize( openTxt );
                    listDraw.AddText( openBtnPos + ( new Vector2( openBtnW, openBtnH ) - openSz ) * 0.5f, isHighlight ? 0xFFFFFFFFu : 0xFFCCCCCCu, openTxt );

                    // Subtle remove button
                    var delCol = overDel ? 0xFF5555EEu : ( rowHovered ? 0xFF888888u : 0x40888888u );
                    var delIcon = FontAwesomeIcon.Times.ToIconString();
                    var delSz = ImGui.CalcTextSize( delIcon );
                    listDraw.AddText( delPos + ( new Vector2( delW, openBtnH ) - delSz ) * 0.5f, delCol, delIcon );

                    if( overDel ) Gui.SetTooltip( "从历史记录中移除¦Remove from history" );
                    else if( rowHovered ) Gui.SetTooltip( entry.Path );

                    if( rowClicked ) {
                        if( overDel ) toRemove = entry;
                        else if( overOpen ) {
                            ui.OpenRecent( entry );
                            Dismiss();
                            break;
                        }
                    }

                    ImGui.Dummy( new Vector2( 0, 4 * scale ) );
                }

                if( toRemove != null ) ui.Recent.Remove( toRemove );
            }
            ImGui.EndChild();
        }
        ImGui.EndChild();

        ImGui.Dummy( new Vector2( 0, 14 * scale ) );

        // ===== Card 3: Community & Feedback (QQ Group + GitHub Repo / Issues) =====
        if( ImGui.BeginChild( "##CardCommunity", new Vector2( width, 0 ), ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar ) ) {
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.90f, 0.90f, 0.92f, 1f ) );
            Gui.TextUnformatted( "社区交流与问题反馈¦Community & Feedback" );
            ImGui.PopStyleColor();
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.62f, 0.64f, 0.68f, 1f ) );
            ImGui.TextWrapped( Gui.T( "使用问题、Bug 或建议可通过 QQ 群或 GitHub Issues 反馈。¦Report bugs or submit feedback via QQ Group or GitHub Issues." ) );
            ImGui.PopStyleColor();
            ImGui.Dummy( new Vector2( 0, 4 * scale ) );

            var innerW = ImGui.GetContentRegionAvail().X;
            ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 5 * scale );

            // QQ Group row (click to copy)
            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.14f, 0.21f, 0.28f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.18f, 0.28f, 0.38f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.72f, 0.88f, 1f, 1f ) );
            if( ImGui.Button( $"{FontAwesomeIcon.Users.ToIconString()}  {Gui.T( $"讨论 QQ 群：{QqGroup}（点击复制）¦QQ Group: {QqGroup} (Click to copy)" )}##StartQq", new Vector2( innerW, 28 * scale ) ) ) {
                ImGui.SetClipboardText( QqGroup );
                ui.Notify( $"已复制讨论 QQ 群号：{QqGroup}¦Copied QQ Group: {QqGroup}" );
            }
            ImGui.PopStyleColor( 3 );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"点击复制讨论 QQ 群号 {QqGroup}¦Click to copy QQ Group {QqGroup}" );

            ImGui.Dummy( new Vector2( 0, 3 * scale ) );

            // GitHub Repo & Issues buttons side by side
            var gap = 6 * scale;
            var halfW = ( innerW - gap ) * 0.5f;
            ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.165f, 0.165f, 0.18f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.23f, 0.23f, 0.26f, 1f ) );
            if( ImGui.Button( $"{FontAwesomeIcon.Globe.ToIconString()} {Gui.T( "项目地址¦GitHub Repo" )}##StartRepo", new Vector2( halfW, 28 * scale ) ) ) {
                UpdateService.OpenReleasesPage( ProjectUrl );
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( ProjectUrl );
            ImGui.SameLine( 0, gap );
            if( ImGui.Button( $"{FontAwesomeIcon.Bug.ToIconString()} {Gui.T( "Issues 反馈¦Issues" )}##StartIssues", new Vector2( halfW, 28 * scale ) ) ) {
                UpdateService.OpenReleasesPage( IssuesUrl );
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( IssuesUrl );
            ImGui.PopStyleColor( 2 );
            ImGui.PopStyleVar();
        }
        ImGui.EndChild();

        ImGui.PopStyleVar( 2 );
        ImGui.PopStyleColor( 2 );
    }

    private void DrawEmptyRecentOrTemplates( float scale ) {
        ImGui.Dummy( new Vector2( 0, 8 * scale ) );
        Modern.Hint( RecentFilter == 0
            ? "暂无最近打开记录。打开任意支持格式（.vfxproj / .pmp / .avfx / .pap / .tmb / .scd / .mtrl / .shpk / .mdl / .sklb / .phyb / .tex 等）后会自动出现在这里。¦No recent files yet. Any opened file (.vfxproj, .pmp, .avfx, .pap, .tmb, .scd, .mtrl, .shpk, .mdl, .sklb, .phyb, .tex, etc.) will appear here."
            : "该分类下暂无最近打开记录。¦No recent files in this category." );

        Templates ??= FindTemplates();
        if( Templates.Count > 0 ) {
            ImGui.Dummy( new Vector2( 0, 12 * scale ) );
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.85f, 0.85f, 0.88f, 1f ) );
            Gui.TextUnformatted( "或从内置示例模板快速体验¦Or try a built-in example template" );
            ImGui.PopStyleColor();
            ImGui.Dummy( new Vector2( 0, 4 * scale ) );
            foreach( var (name, path) in Templates ) {
                if( ImGui.Selectable( $"  {FontAwesomeIcon.Star.ToIconString()}  {name}##tpl_{path}" ) ) {
                    ui.OpenSpec( path );
                    Dismiss();
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( path );
            }
        }
    }

    private void DrawFooter( Vector2 origin, float width, float height, float scale ) {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( origin, origin + new Vector2( width, height ), 0xFF1A1A1C );
        draw.AddLine( origin, origin + new Vector2( width, 0 ), 0xFF2D2D30 );

        var padX = 20 * scale;
        var rowY = origin.Y - ImGui.GetWindowPos().Y + ( height - ImGui.GetFrameHeight() ) * 0.5f;
        ImGui.SetCursorPos( new Vector2( padX, rowY ) );

        // MIT License pill
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * scale );
        ImGui.PushStyleColor( ImGuiCol.Button, new Vector4( 0.12f, 0.20f, 0.15f, 1f ) );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, new Vector4( 0.16f, 0.28f, 0.20f, 1f ) );
        ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.52f, 0.88f, 0.62f, 1f ) );
        if( ImGui.SmallButton( $"{FontAwesomeIcon.BalanceScale.ToIconString()} MIT License##StartMit" ) ) ShowLicenseModal = true;
        ImGui.PopStyleColor( 3 );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "本程序基于 MIT 开源协议发布，点击查看完整协议文本¦Licensed under the MIT License — click to view full license text" );

        ImGui.SameLine( 0, 8 * scale );
        ui.Updates.DrawStartPagePill( scale );

        ImGui.SameLine( 0, 12 * scale );
        Gui.TextDisabled( "语言¦Language" );
        ImGui.SameLine( 0, 6 * scale );
        foreach( var (lang, label) in new[] { (Language.Chinese, "简体中文"), (Language.English, "English"), (Language.Both, "双语") } ) {
            var active = ui.CurrentLanguage == lang;
            ImGui.PushStyleColor( ImGuiCol.Button, active ? Gui.Accent : new Vector4( 0.16f, 0.16f, 0.18f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, active ? Gui.AeBlueActive : new Vector4( 0.22f, 0.22f, 0.25f, 1f ) );
            if( ImGui.SmallButton( $"{label}##footLang{( int )lang}" ) ) ui.SetLanguage( lang );
            ImGui.PopStyleColor( 2 );
            ImGui.SameLine( 0, 4 * scale );
        }
        ImGui.PopStyleVar();

        // Right side: persistent "show start page on launch" checkbox + skip button
        var chkLabel = Gui.T( "启动时显示启动页¦Show start page on launch" );
        var skipLabel = Gui.T( "跳过并进入工作区¦Skip to Workspace" );
        var rightW = ImGui.CalcTextSize( chkLabel ).X + 32 * scale + ImGui.CalcTextSize( skipLabel ).X + 34 * scale;
        ImGui.SetCursorPos( new Vector2( MathF.Max( ImGui.GetCursorPosX() + 16 * scale, width - padX - rightW ), rowY ) );

        var showOnLaunch = ui.ShowStartPageOnLaunch;
        if( ImGui.Checkbox( chkLabel + "##StartShowToggle", ref showOnLaunch ) ) ui.ShowStartPageOnLaunch = showOnLaunch;
        ImGui.SameLine( 0, 14 * scale );
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * scale );
        if( ImGui.Button( skipLabel + "##StartSkip" ) ) Dismiss();
        ImGui.PopStyleVar();
    }

    /// <summary>First-launch device language selector + MIT License notice.</summary>
    private void DrawFirstRunLanguageOverlay( Vector2 areaPos, Vector2 areaSize, float scale ) {
        if( !PendingInit ) {
            PendingLanguage = ui.CurrentLanguage;
            PendingInit = true;
        }

        // Dimmed backdrop covering viewport
        ImGui.SetNextWindowViewport( ImGui.GetMainViewport().ID );
        ImGui.SetNextWindowPos( areaPos );
        ImGui.SetNextWindowSize( areaSize );
        ImGui.PushStyleColor( ImGuiCol.WindowBg, new Vector4( 0.04f, 0.04f, 0.05f, 0.78f ) );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, Vector2.Zero );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowBorderSize, 0 );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowRounding, 0 );
        var bgFlags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking;
        if( ImGui.Begin( "##FirstRunBackdrop", bgFlags ) ) {
            var cardW = MathF.Min( 600 * scale, areaSize.X - 40 * scale );
            var cardH = MathF.Min( 376 * scale, areaSize.Y - 40 * scale );
            var cardPos = ( areaSize - new Vector2( cardW, cardH ) ) * 0.5f;
            ImGui.SetCursorPos( cardPos );

            ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 0.125f, 0.125f, 0.135f, 1f ) );
            ImGui.PushStyleColor( ImGuiCol.Border, new Vector4( 0.28f, 0.30f, 0.36f, 1f ) );
            ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 10 * scale );
            ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 24, 22 ) * scale );

            if( ImGui.BeginChild( "##FirstRunCard", new Vector2( cardW, cardH ), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar ) ) {
                var draw = ImGui.GetWindowDrawList();
                var p0 = ImGui.GetCursorScreenPos();
                var innerW = ImGui.GetContentRegionAvail().X;

                // Official Figma "Vfx" app icon + bilingual welcome
                var bSz = 36 * scale;
                DrawBrandIcon( draw, p0, bSz );

                draw.AddText( p0 + new Vector2( bSz + 12 * scale, 1 * scale ), 0xFFF6F6F6, "欢迎使用 XIV-VFXStudio  /  Welcome" );
                draw.AddText( p0 + new Vector2( bSz + 12 * scale, 20 * scale ), 0xFF9898A0, "首次在此设备启动，请选择界面语言  ·  Select your display language" );
                ImGui.Dummy( new Vector2( innerW, bSz + 14 * scale ) );

                // 3 selectable language cards
                var gap = 10 * scale;
                var optW = ( innerW - gap * 2 ) / 3f;
                var optH = 112 * scale;
                var langs = new (Language Lang, string Name, string Sub1, string Sub2)[] {
                    (Language.Chinese, "简体中文", "推荐 · 中文界面", "FFXIV 专业术语汉化"),
                    (Language.English, "English",  "Original English", "Standard FFXIV terms"),
                    (Language.Both,    "中英双语", "Chinese + English", "对照学习原始字段名"),
                };
                for( var i = 0; i < langs.Length; i++ ) {
                    var (lang, name, sub1, sub2) = langs[i];
                    if( i > 0 ) ImGui.SameLine( 0, gap );
                    var at = ImGui.GetCursorScreenPos();
                    var selected = PendingLanguage == lang;
                    var clicked = ImGui.InvisibleButton( $"##langCard_{i}", new Vector2( optW, optH ) );
                    var hovered = ImGui.IsItemHovered();
                    if( clicked ) {
                        PendingLanguage = lang;
                        ui.SetLanguage( lang ); // live preview immediately!
                    }
                    var bg = selected ? 0xFF3E291Cu : ( hovered ? 0xFF2B2B30u : 0xFF212124u );
                    var border = selected ? 0xFFEB8026u : ( hovered ? 0xFF5A5A64u : 0xFF34343Au );
                    draw.AddRectFilled( at, at + new Vector2( optW, optH ), bg, 8 * scale );
                    draw.AddRect( at, at + new Vector2( optW, optH ), border, 8 * scale, 0, selected ? 2f : 1f );

                    // Selection dot
                    var dotPos = at + new Vector2( optW - 16 * scale, 16 * scale );
                    draw.AddCircle( dotPos, 6 * scale, selected ? 0xFFEB8026u : 0xFF66666Eu, 0, 1.5f );
                    if( selected ) draw.AddCircleFilled( dotPos, 3.5f * scale, 0xFFEB8026u );

                    draw.AddText( at + new Vector2( 14 * scale, 22 * scale ), 0xFFF6F6F6u, name );
                    draw.AddText( at + new Vector2( 14 * scale, 52 * scale ), selected ? 0xFFE8C090u : 0xFFB0B0B8u, sub1 );
                    draw.AddText( at + new Vector2( 14 * scale, 74 * scale ), 0xFF808088u, sub2 );
                }

                ImGui.Dummy( new Vector2( 0, 14 * scale ) );

                // MIT License notice box
                ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 0.095f, 0.115f, 0.100f, 1f ) );
                ImGui.PushStyleColor( ImGuiCol.Border, new Vector4( 0.20f, 0.34f, 0.24f, 1f ) );
                ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 6 * scale );
                ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 12, 10 ) * scale );
                if( ImGui.BeginChild( "##FirstRunMit", new Vector2( innerW, 80 * scale ), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar ) ) {
                    ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.56f, 0.90f, 0.66f, 1f ) );
                    Gui.TextUnformatted( $"{FontAwesomeIcon.BalanceScale.ToIconString()}  MIT 开源协议  /  MIT License" );
                    ImGui.PopStyleColor();
                    ImGui.SameLine( MathF.Max( ImGui.GetCursorPosX() + 10, ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 120 * scale ) );
                    if( Gui.SmallButton( "查看完整协议¦View License" ) ) ShowLicenseModal = true;
                    ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.74f, 0.78f, 0.75f, 1f ) );
                    ImGui.TextWrapped( Gui.T( "本程序基于 MIT 协议免费开源，允许自由使用、修改与分发；格式底层解析代码衍生自 VFXEditor (MIT)。¦Free & open source under the MIT License (free to use, modify, and distribute). Format parsers derived from VFXEditor (MIT)." ) );
                    ImGui.PopStyleColor();
                }
                ImGui.EndChild();
                ImGui.PopStyleVar( 2 );
                ImGui.PopStyleColor( 2 );

                ImGui.Dummy( new Vector2( 0, 14 * scale ) );

                // Bottom confirm button + show start page option
                var showStart = ui.ShowStartPageOnLaunch;
                if( ImGui.Checkbox( Gui.T( "启动时显示启动页¦Show start page on launch" ) + "##FirstRunShowStart", ref showStart ) )
                    ui.ShowStartPageOnLaunch = showStart;

                var confirmLabel = Gui.T( "确认并开始使用¦Confirm & Get Started" );
                var confirmW = MathF.Max( 180 * scale, ImGui.CalcTextSize( confirmLabel ).X + 36 * scale );
                ImGui.SameLine( MathF.Max( ImGui.GetCursorPosX() + 12, innerW - confirmW ) );
                ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 6 * scale );
                ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
                ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
                ImGui.PushStyleColor( ImGuiCol.ButtonActive, Gui.AeBlueActive );
                if( ImGui.Button( confirmLabel + "##ConfirmFirstRun", new Vector2( confirmW, 34 * scale ) ) ) {
                    ui.ConfirmFirstRunLanguage( PendingLanguage );
                    ShowFirstRunLanguage = false;
                    if( !ui.ShowStartPageOnLaunch ) Dismiss();
                }
                ImGui.PopStyleColor( 3 );
                ImGui.PopStyleVar();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar( 2 );
            ImGui.PopStyleColor( 2 );
        }
        ImGui.End();
        ImGui.PopStyleVar( 3 );
        ImGui.PopStyleColor();
    }

    private void DrawLicenseWindow() {
        var scale = ImGuiHelpers.GlobalScale;
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize( new Vector2( 640, 500 ) * scale, ImGuiCond.Appearing );
        ImGui.SetNextWindowPos( vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2( 0.5f ) );
        var open = true;
        if( Gui.Begin( "关于与 MIT 开源协议¦About & MIT License###MitLicenseModal", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking ) ) {
            var iconPos = ImGui.GetCursorScreenPos();
            var iconSz = 30 * scale;
            StartPage.DrawBrandIcon( ImGui.GetWindowDrawList(), iconPos, iconSz );
            ImGui.SetCursorScreenPos( iconPos + new Vector2( iconSz + 10 * scale, 0 ) );
            ImGui.BeginGroup();
            ImGui.PushStyleColor( ImGuiCol.Text, new Vector4( 0.56f, 0.90f, 0.66f, 1f ) );
            Gui.TextUnformatted( $"XIV-VFXStudio v{UpdateService.CurrentVersion} — MIT License" );
            ImGui.PopStyleColor();
            Gui.TextDisabled( "本程序采用 MIT 协议开源发布，可自由使用、修改与再分发。¦Open-source software licensed under the MIT License." );
            ImGui.EndGroup();
            ImGui.Dummy( new Vector2( 0, 4 * scale ) );
            ImGui.Separator();
            ImGui.Spacing();

            // Project links & QQ discussion group box
            ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 0.115f, 0.125f, 0.145f, 1f ) );
            ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 6 * scale );
            ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 12, 8 ) * scale );
            if( ImGui.BeginChild( "##AboutCommunityBox", new Vector2( 0, 86 * scale ), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar ) ) {
                Gui.TextUnformatted( $"项目地址：{ProjectUrl}¦Project: {ProjectUrl}" );
                ImGui.SameLine();
                if( Gui.SmallButton( "打开仓库¦Open" ) ) UpdateService.OpenReleasesPage( ProjectUrl );
                ImGui.SameLine();
                if( Gui.SmallButton( "提交 Issues¦Issues" ) ) UpdateService.OpenReleasesPage( IssuesUrl );

                Gui.TextUnformatted( $"讨论 QQ 群：{QqGroup}¦QQ Group: {QqGroup}" );
                ImGui.SameLine();
                if( Gui.SmallButton( "复制群号¦Copy" ) ) {
                    ImGui.SetClipboardText( QqGroup );
                    ui.Notify( $"已复制讨论 QQ 群号：{QqGroup}¦Copied QQ Group: {QqGroup}" );
                }

                Gui.TextDisabled( "提交 Bug 或功能建议可通过讨论 QQ 群或 GitHub Issues 反馈。¦Submit bug reports or feature requests via the QQ Group or GitHub Issues." );
            }
            ImGui.EndChild();
            ImGui.PopStyleVar( 2 );
            ImGui.PopStyleColor();

            ImGui.Spacing();
            ImGui.BeginChild( "##MitScroll", new Vector2( 0, -ImGui.GetFrameHeightWithSpacing() - 6 * scale ), ImGuiChildFlags.Borders );
            ImGui.TextWrapped( MitLicenseText );
            ImGui.EndChild();
            if( ImGui.Button( Gui.T( "关闭¦Close" ), new Vector2( 100 * scale, 0 ) ) || ImGui.IsKeyPressed( ImGuiKey.Escape ) ) open = false;
        }
        ImGui.End();
        if( !open ) ShowLicenseModal = false;
    }

    /// <summary>Compact embedded start panel shown inside an empty AVFX editor tab when the full overlay is closed.</summary>
    public unsafe void DrawEmbedded() {
        var scale = ImGuiHelpers.GlobalScale;
        var width = MathF.Min( ImGui.GetContentRegionAvail().X - 20, 520 * scale );
        ImGui.SetCursorPosX( ImGui.GetCursorPosX() + MathF.Max( 0, ( ImGui.GetContentRegionAvail().X - width ) / 2 ) );
        ImGui.BeginChild( "##startEmbedded", new Vector2( width, 0 ) );
        ImGui.Dummy( new Vector2( 0, 12 * scale ) );
        ImGui.PushStyleColor( ImGuiCol.Text, 0xFFE8E8E8 );
        Gui.TextUnformatted( "开始做特效¦Start an effect" );
        ImGui.PopStyleColor();
        ImGui.SameLine( MathF.Max( ImGui.GetCursorPosX() + 10, width - 130 * scale ) );
        if( Gui.SmallButton( "打开启动页…¦Open Start Page…" ) ) Open();
        ImGui.Separator();
        ImGui.Spacing();

        var half = ( width - ImGui.GetStyle().ItemSpacing.X ) / 2;
        var tall = new Vector2( half, ImGui.GetFrameHeight() * 1.6f );
        // The key goes to the tooltip where the button has no room for it
        bool WithKey( string label, string key ) {
            var full = $"{Gui.T( label )} ({key})";
            var fits = ImGui.CalcTextSize( full ).X + ImGui.GetStyle().FramePadding.X * 2 <= half;
            var pressed = ImGui.Button( ( fits ? full : Gui.T( label ) ) + "###" + key, tall );
            if( !fits && ImGui.IsItemHovered() ) Gui.SetTooltip( full );
            return pressed;
        }
        if( ImGui.Button( Gui.T( "新建空白特效¦New blank effect" ), tall ) ) ui.NewEffect();
        ImGui.SameLine();
        if( WithKey( "打开文件或工程…¦Open file/project…", "Ctrl+O" ) ) ui.OpenLocalFileDialog();
        if( WithKey( "打开游戏里的特效…¦Open a game effect…", "Ctrl+G" ) ) ui.OpenGameDialog = true;
        ImGui.SameLine();
        if( ImGui.Button( Gui.T( "从技能开始…¦Start from a skill…" ), tall ) ) ui.OpenReplace();
        if( ImGui.Button( Gui.T( "替换装备、宠物、坐骑的模型…¦Replace the model of gear, a minion or a mount…" ), new Vector2( width, tall.Y ) ) ) { ui.UseWorkspace( 2 ); ui.OpenSwap( front: true ); }
        ImGui.Spacing();

        Gui.TextDisabled( "最近打开¦Opened recently" );
        var recent = ui.Recent.All;
        if( recent.Count == 0 ) Gui.TextDisabled( "  还没有¦  None yet" );
        foreach( var item in recent.Take( 8 ).ToList() ) {
            if( ImGui.Selectable( $"  {item.DisplayName}  ({RecentFiles.CategoryLabel( item )})##emb_{item.Source}_{item.Path}" ) ) ui.OpenRecent( item );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( item.Path );
        }
        ImGui.Spacing();

        var at = ImGui.GetCursorScreenPos();
        var box = new Vector2( width, 64 * scale );
        ImGui.Dummy( box );
        var draw = ImGui.GetWindowDrawList();
        for( var x = 0f; x < box.X; x += 12 ) { draw.AddLine( at + new Vector2( x, 0 ), at + new Vector2( MathF.Min( x + 6, box.X ), 0 ), 0x60FFFFFF ); draw.AddLine( at + new Vector2( x, box.Y ), at + new Vector2( MathF.Min( x + 6, box.X ), box.Y ), 0x60FFFFFF ); }
        for( var y = 0f; y < box.Y; y += 12 ) { draw.AddLine( at + new Vector2( 0, y ), at + new Vector2( 0, MathF.Min( y + 6, box.Y ) ), 0x60FFFFFF ); draw.AddLine( at + new Vector2( box.X, y ), at + new Vector2( box.X, MathF.Min( y + 6, box.Y ) ), 0x60FFFFFF ); }
        var text = Gui.T( "把 .vfxproj、.pmp、.avfx、.pap、.tmb、.scd 等任意支持格式拖进窗口即可打开¦Drop .vfxproj, .pmp, .avfx, .pap, .tmb, .scd or any supported file to open" );
        var size = ImGui.CalcTextSize( text, wrapWidth: box.X - 20 );
        draw.AddText( ImGui.GetFont(), ImGui.GetFontSize(), at + ( box - size ) / 2, 0xA0FFFFFF, text, box.X - 20 );
        ImGui.EndChild();
    }
}
