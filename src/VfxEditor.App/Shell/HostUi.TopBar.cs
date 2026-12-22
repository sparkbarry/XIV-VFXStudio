using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.FileManager;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The top bar of the docked interface: open on the left, the workspaces in the middle, and on the right the three ways
/// what was made leaves the program. Nothing else sends or exports.
/// </summary>
internal sealed unsafe partial class HostUi {
    private void DrawTopBar() {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * s );
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 8, 2 ) * s );
        ImGui.SameLine( 0, 8 * s );
        DrawOpen( s );

        var down = FontAwesomeIcon.CaretDown.ToIconString();
        var (tryText, optionText, exportText) = (Gui.T( "在游戏里试¦Try in game" ), Gui.T( "存为选项¦Save option" ), $"{Gui.T( "导出¦Export" )} {down}");
        float Wide( string text ) => ImGui.CalcTextSize( text ).X + 16 * s;
        var badge = Updates.BadgeWidth( s );
        var right = ImGui.GetWindowWidth() - 8 * s - Wide( tryText ) - Wide( down ) - Wide( optionText ) - Wide( exportText ) - 9 * s - ( badge > 0 ? badge + 8 * s : 0 );

        // The workspaces in the middle of the bar if they fit there, else between the two groups, with shorter names when needed
        var from = LastOpen.Max.X - ImGui.GetWindowPos().X + 14 * s;
        var words = new[] { Workbench.Words.Full, Workbench.Words.Short }.FirstOrDefault( w => Bench.SwitcherWidth( w ) <= right - 14 * s - from, Workbench.Words.Icons );
        var width = Bench.SwitcherWidth( words );
        ImGui.SameLine( Math.Max( from, Math.Min( ( ImGui.GetWindowWidth() - width ) / 2, right - 14 * s - width ) ) );
        Bench.DrawSwitcher( words );

        ImGui.SameLine( right );
        if( badge > 0 ) {
            Updates.DrawTopBarBadge( s );
            ImGui.SameLine( 0, 8 * s );
        }
        // Try it in the game
        if( LiveGame ) ImGui.PushStyleColor( ImGuiCol.Text, Gui.AeGreen );
        var option = Bench.Current == 4 && Pack is { Split: true, IsOpen: true, ToTry.Length: > 0 } ? Pack : null;
        if( ImGui.Button( $"{tryText}###topTry" ) ) { if( option != null ) option.TryInGame(); else SendToGame(); }
        if( LiveGame ) ImGui.PopStyleColor();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( option != null ? $"在运行中的游戏里临时换上 {option.ToTry}，不用安装（需要游戏里的 VFX Studio 插件）¦Shows {option.ToTry} in the running game for now, without installing (needs the VFX Studio plugin in the game)" : "把改过的文件作为临时模组放进正在运行的游戏，再播放" + ( WhatToPlay()?.Label ?? "正在编辑的内容" )
            + "（需要游戏里的 VFX Studio 插件，/vfxstudio 查看状态）¦Puts the changed files into the running game as a temporary mod, then plays what is being edited (needs the VFX Studio plugin in the game; /vfxstudio shows it)" );
        ImGui.SameLine( 0, 1 * s );
        if( ImGui.Button( $"{down}###topTryMore" ) ) ImGui.OpenPopup( "##tryMore" );
        Below( true );
        if( ImGui.BeginPopup( "##tryMore" ) ) {
            if( Gui.MenuItem( "实时同步¦Live sync", "", LiveGame ) ) { LiveGame = !LiveGame; if( LiveGame ) SyncedChanges = -1; }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "每次改动停手 0.6 秒后自动发送到游戏并重新播放¦Sends each change to the game 0.6 s after it and plays it again" );
            if( Gui.MenuItem( "停止游戏里的播放¦Stop what plays in the game" ) ) StopInGame();
            ImGui.Separator();
            Staging.DrawItems();
            ImGui.EndPopup();
        }
        ImGui.SameLine( 0, 4 * s );
        if( ImGui.Button( $"{optionText}###topOption" ) ) SavingOption = true;
        Spots.Mark( "option" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把现在的改动存成模组里的一个选项，然后接着改下一种 (Ctrl+D)¦Save the current changes as an option of a mod, then go on to the next (Ctrl+D)" );
        OptionCorner = new Vector2( ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y + 4 * s );
        ImGui.SameLine( 0, 4 * s );
        ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
        if( ImGui.Button( $"{exportText}###topExport" ) ) ImGui.OpenPopup( "##export" );
        Spots.Mark( "export" );
        ImGui.PopStyleColor( 2 );
        Below( true );
        ImGui.PopStyleVar( 2 );
        if( ImGui.BeginPopup( "##export" ) ) {
            ExportItems();
            ImGui.EndPopup();
        }
    }

    /// <summary>The next popup hangs from the last button, by its left or its right corner.</summary>
    private static void Below( bool right = false ) {
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        ImGui.SetNextWindowPos( new Vector2( right ? max.X : min.X, max.Y + 4 * ImGuiHelpers.GlobalScale ), ImGuiCond.Always, new Vector2( right ? 1 : 0, 0 ) );
    }

    private void ExportItems() {
        if( Gui.MenuItem( "模组 (.pmp)…¦Mod (.pmp)…", "Ctrl+E" ) ) ExportMod();
        if( ImGui.IsItemHovered() && Bench.Current != 4 ) Gui.SetTooltip( "去“打包”选好放哪些改动、分成哪些选项，再导出¦Goes to Pack, where you say which changes go in and as which options, and then export" );
        if( Bench.Current == 4 && Pack != null ) {
            if( Gui.MenuItem( Pack.InstallWords, "", false, Pack.Free && !Pack.Pack.Empty ) ) Pack.InstallNow();
            Spots.Mark( "export.install" );
            if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( Pack.InstallHelp );
        }
        var editor = CurrentEditor();
        if( Gui.MenuItem( $"单个文件{( editor != null ? $" (.{editor.Extension})" : "" )}…¦This file{( editor != null ? $" (.{editor.Extension})" : "" )}…", "", false, editor?.ActiveCommands != null ) ) editor?.ExportActiveStandalone();
        ImGui.Separator();
        var sendable = Preview?.Selection.File != null || Gui.ShownEditor?.Group is { } g && ( g == ( object? )Plugin.MdlManager || g == ( object? )Plugin.PapManager || g == ( object? )Plugin.SklbManager );
        if( Gui.MenuItem( Blender?.Connected == true ? "Blender（已连接）¦Blender (connected)" : "Blender（未连接）¦Blender (not connected)", "Ctrl+B", false, Blender != null && sendable ) ) SendToBlender();
        if( Gui.MenuItem( Blender?.AddonOutdated == true ? "Blender 插件…（可更新）¦Blender add-on… (update available)" : "Blender 插件…¦Blender add-on…" ) ) OpenBlender();
        Spots.Mark( "export.blender" );
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "在动作编辑器里发送当前动作（带角色），在骨架编辑器里发送骨骼，其他时候发送特效（选中了发射器或粒子时只发选中的）。\n要先打开装了 FFXIV VFX 插件的 Blender，在它的侧栏 FFXIV 页点“发送回编辑器”就会回到这里¦Sends the animation (with the character) from the animation editor, the skeleton from the skeleton editor, otherwise the effect (only the selected emitters or particles, if any).\nOpen Blender with the FFXIV VFX add-on first; Send to editor in its FFXIV sidebar brings it back" );
        ImGui.Separator();
        if( Gui.MenuItem( "旧版导出…¦Old export…" ) ) Plugin.PenumbraExportDialog?.Show();
    }

    // ===== Open =====

    private void DrawOpen( float s ) {
        ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
        if( ImGui.Button( $"{FontAwesomeIcon.FolderOpen.ToIconString()} {Gui.T( "打开¦Open" )} {FontAwesomeIcon.CaretDown.ToIconString()}###topOpen" ) ) ImGui.OpenPopup( "##open" );
        Spots.Mark( "open" );
        ImGui.PopStyleColor( 2 );
        LastOpen = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        Below();
        if( ImGui.BeginPopup( "##open" ) ) {
            if( Gui.MenuItem( "游戏文件…¦Game file…", "Ctrl+G", false, GamePath != null ) ) { Start?.Dismiss(); OpenGameDialog = true; }
            if( GamePath == null && ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "没有找到游戏，先在“界面 > 设置游戏目录”里选择¦No game found: choose it in View > Game Folder first" );
            if( Gui.MenuItem( "本地文件…¦Local file…", "Ctrl+O" ) ) OpenLocalFileDialog();
            if( Gui.MenuItem( "特效模组 (.pmp)…¦Effect mod (.pmp)…" ) ) OpenModDialog();
            if( Gui.MenuItem( "Penumbra 模组库…¦Penumbra mods…" ) ) OpenLibrary();
            if( Gui.MenuItem( "游戏里的角色…¦Character in the game…" ) ) OpenCharacter();
            if( Gui.MenuItem( "特效描述（Blender）…¦Effect description (Blender)…", "", false, GamePath != null ) && NativeDialogs.OpenFile( Hwnd, "特效描述¦Effect description", "*.json" ) is { } spec ) OpenSpec( spec );
            ImGui.Separator();
            if( Gui.BeginMenu( "新建¦New" ) ) { NewItems(); ImGui.EndMenu(); }
            if( Gui.MenuItem( "从模板新建特效…¦New effect from a template…" ) ) OpenTemplates();
            Spots.Mark( "open.template" );
            ImGui.Separator();
            Gui.TextDisabled( "最近¦Recent" );
            var recent = Recent.All.Take( 10 ).ToList();
            if( recent.Count == 0 ) Gui.TextDisabled( "  还没有¦  None yet" );
            foreach( var (entry, i) in recent.Select( ( e, i ) => (e, i) ) ) {
                if( ImGui.MenuItem( $"{entry.DisplayName}##recent{i}", RecentFiles.CategoryLabel( entry ) ) ) { Start?.Dismiss(); OpenRecent( entry ); break; }
                if( ImGui.IsItemHovered() ) ImGui.SetTooltip( entry.Path );
            }
            ImGui.EndPopup();
        }
    }
    private (Vector2 Min, Vector2 Max) LastOpen;

    private void NewItems() {
        foreach( var (name, group) in new (string, FileManagerGroupBase?)[] {
            ("特效 (.avfx)¦Effect (.avfx)", Plugin.AvfxManager), ("动作 (.pap)¦Animation (.pap)", Plugin.PapManager), ("技能时间轴 (.tmb)¦Skill timeline (.tmb)", Plugin.TmbManager),
            ("骨架 (.sklb) · 游戏模板¦Skeleton (.sklb) · game template", Plugin.SklbManager), ("物理 (.phyb)¦Physics (.phyb)", Plugin.PhybManager), ("声音 (.scd) · 游戏模板¦Sound (.scd) · game template", Plugin.ScdManager),
            ("材质 (.mtrl) · 游戏模板¦Material (.mtrl) · game template", Plugin.MtrlManager), ("着色器包 (.shpk) · 游戏模板¦Shader package (.shpk) · game template", Plugin.ShpkManager), ("绑定点 (.eid)¦Bind points (.eid)", Plugin.EidManager) } )
            if( Gui.MenuItem( name ) ) { CreateBlankFor( group ); Start.Dismiss(); }
    }

    /// <summary>The File menu without what is under Open and Export in the bar.</summary>
    private void FileItems() {
        if( Gui.MenuItem( "启动页 / 工程中心…¦Start Page / Hub…" ) ) Start.Open();
        ImGui.Separator();
        Projects.DrawMenu();
        if( Gui.MenuItem( "工作区另存为¦Save workspace as" ) ) Plugin.HostSaveAsWorkspace();
        ImGui.Separator();
        if( Gui.MenuItem( "退出¦Exit" ) ) QuitRequested = true;
    }

    /// <summary>Asked once of those who had arranged the panels before the layout changed.</summary>
    private void AskLayout() {
        if( !Bench.AsksLayout || Start.IsOpen ) return;
        var s = ImGuiHelpers.GlobalScale;
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowViewport( view.ID );
        ImGui.SetNextWindowPos( view.WorkPos + new Vector2( view.WorkSize.X / 2, 60 * s ), ImGuiCond.Always, new Vector2( 0.5f, 0 ) );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 18, 14 ) * s );
        ImGui.Begin( "##askLayout", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoMove );
        Modern.Title( "界面布局更新了¦The layout has changed" );
        Gui.TextDisabled( "预设和模板移到左下，时间轴占满底部。以后可以在“界面 > 布局”里随时换¦Presets and templates are at the lower left, the timeline has the bottom to itself. Change it at any time in View > Layout" );
        ImGui.Dummy( new Vector2( 0, 4 * s ) );
        if( Modern.Primary( FontAwesomeIcon.Check, "用新布局¦Use the new layout", Modern.Blue ) ) Bench.UseLayout( true );
        ImGui.SameLine();
        if( Modern.Secondary( FontAwesomeIcon.Undo, "保留我的¦Keep mine" ) ) Bench.UseLayout( false );
        ImGui.End();
        ImGui.PopStyleVar();
    }
}
