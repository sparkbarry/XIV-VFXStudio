using System.Collections;
using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Automation;
using VfxEditor.FileManager;
using VfxEditor.FileManager.Interfaces;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Packs the files edited in this session as a Penumbra mod, after checking them.</summary>
internal sealed class ExportWindow( nint owner ) {
    private sealed class Row {
        public bool Chosen = true;
        public string Source = "", Target = "", Original = "", Option = "";
        public string Place = ""; // where it was opened from
        public required Func<byte[]> Data;
        public ModPackage.Entry? Entry;
    }

    public bool IsOpen;
    private List<Row> Rows = [];
    private readonly Dictionary<string, string> Options = []; // as typed, for the next time the list is made
    private string Name = "", Author = "", Version = "";
    private bool IntoMod;
    private ModExport.Result? Result;
    private string Status = "";

    /// <param name="output">Export there right away (self-test).</param>
    public void Open( string? output = null ) {
        IsOpen = true;
        IntoMod = EffectMod.Current != null;
        Refresh();
        if( output != null ) Run( output );
    }

    /// <summary>The changed files with where they go in the game, for putting into a mod folder.</summary>
    public List<(string Target, byte[] Data)> Changed() {
        Refresh();
        return [.. Rows.Where( r => r.Target.Length > 0 ).Select( r => (r.Target, r.Data()) )];
    }

    /// <summary>The same with where each was opened from, for packing; those without a place in the game too.</summary>
    public List<(string Place, string Target, byte[] Data)> Edited() {
        Refresh();
        return [.. Rows.Select( r => (r.Place, r.Target, r.Data()) )];
    }

    private static IEnumerable<(IAutomationEditableDocument Document, FileManagerFile File)> OpenFiles() {
        foreach( var group in Plugin.Groups.OfType<FileManagerGroupBase>() ) {
            if( group.GetType().GetField( "Managers" )?.GetValue( group ) is not IEnumerable managers ) continue;
            foreach( var manager in managers ) {
                if( manager.GetType().GetField( "Documents" )?.GetValue( manager ) is not IEnumerable documents ) continue;
                foreach( var doc in documents.OfType<IAutomationEditableDocument>() ) if( doc.AutomationFile is FileManagerFile file ) yield return (doc, file);
            }
        }
    }

    /// <summary>Another number once a file was opened, closed, edited or pointed elsewhere: the cheap way to tell whether <see cref="Edited"/> may have changed.</summary>
    public static int Stamp() {
        var stamp = new HashCode();
        foreach( var (doc, file) in OpenFiles() ) {
            stamp.Add( System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( file ) );
            stamp.Add( file.Command.Changes );
            stamp.Add( doc.AutomationSummary()["replace"]?.ToString() );
        }
        stamp.Add( SkillReplace.Changes.Count );
        stamp.Add( SkillReplace.Loose.Count );
        return stamp.ToHashCode();
    }

    /// <summary>Every open file whose contents differ from where it was opened from, and every replaced texture.</summary>
    private void Refresh() {
        Rows = [];
        Result = null;
        Status = "";
        foreach( var (doc, file) in OpenFiles() ) {
            var summary = doc.AutomationSummary();
            var source = summary["source"]?.ToString() ?? "";
            var local = File.Exists( source );
            try {
                // Editors read game paths from the game itself, not from the open mod.
                var original = local ? File.ReadAllBytes( source ) : Dalamud.DataManager.GetFile( source )?.Data;
                if( original != null && file.ToBytes().AsSpan().SequenceEqual( original ) ) continue;
            }
            catch( Exception e ) {
                Status += $"{Path.GetFileName( source )}: {e.Message}\n";
                continue;
            }
            var entry = local ? EffectMod.EntryOf( source ) : EffectMod.Current?.Find( source );
            var target = summary["replace"]?.ToString() is { Length: > 0 } replace ? replace : entry?.GamePath ?? ( local ? SkillReplace.GamePathOf( source ) : null ) ?? ( local ? "" : source );
            Rows.Add( new Row { Source = Path.GetFileName( source ), Place = source, Target = target, Original = target, Data = file.ToBytes, Entry = entry } );
        }
        foreach( var item in SkillReplace.Items( Rows.Select( r => r.Target ).ToList() ) )
            Rows.Add( new Row { Source = Path.GetFileName( item.GamePath ), Target = item.GamePath, Original = item.GamePath, Data = () => item.Data } );
        // Textures replaced in the Textures window; upstream hands them over as files.
        var folder = Path.Combine( Plugin.Configuration.WriteLocation, "export-textures" );
        var textures = new Dictionary<string, string>();
        foreach( var texture in Plugin.TextureManager.GetDocuments() ) texture.PenumbraExport( folder, "", textures );
        foreach( var (path, relative) in textures ) {
            var data = File.ReadAllBytes( Path.Combine( folder, relative ) );
            Rows.Add( new Row { Source = Path.GetFileName( path ), Target = path, Original = path, Data = () => data } );
        }
        foreach( var row in Rows ) row.Option = Options.GetValueOrDefault( row.Source + row.Original, "" );
    }

    private List<ModWatch.Outdated> Outdated = [];
    private Task<List<ModWatch.Outdated>>? Watching;

    /// <summary>Looks in the background for exported mods a game update has overtaken.</summary>
    public void Watch() => Watching = Task.Run( ModWatch.Check );

    private void DrawOutdated() {
        if( Watching is { IsCompleted: true } done ) {
            Watching = null;
            if( done.IsCompletedSuccessfully ) Outdated = done.Result;
            else Dalamud.Error( done.Exception, "Update check" );
        }
        if( Outdated.Count == 0 ) return;
        ImGui.SetNextWindowSize( new Vector2( 620, 300 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( "游戏更新提醒¦Game updated###Outdated" ) ) {
            Gui.TextWrapped( "游戏更新改动了下面这些模组替换的文件。模组会盖住新版本，可能失效或出错，建议在新文件上重新制作。¦An update changed files these mods replace. They bring back the old ones; make them again on the new." );
            Gui.TextWrapped( "An update changed files these mods replace. They bring back the old ones; make them again on the new." );
            foreach( var mod in Outdated.ToList() ) {
                ImGui.PushID( mod.Mod );
                ImGui.Separator();
                if( Gui.SmallButton( "知道了¦OK" ) ) {
                    ModWatch.Accept( mod.Mod );
                    Outdated.Remove( mod );
                }
                ImGui.SameLine();
                Gui.TextColored( new Vector4( 1, 0.8f, 0.45f, 1 ), $"{Path.GetFileName( mod.Mod )}  ({mod.GameVersion})" );
                foreach( var path in mod.Changed.Take( 12 ) ) Gui.TextDisabled( path );
                if( mod.Changed.Count > 12 ) Gui.TextDisabled( $"… +{mod.Changed.Count - 12}" );
                ImGui.PopID();
            }
        }
        ImGui.End();
    }

    public void Draw() {
        DrawOutdated();
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 760, 520 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( "导出模组¦Export mod###ExportMod", ref IsOpen ) ) DrawBody();
        ImGui.End();
    }

    private void DrawBody() {
        var width = 220 * ImGuiHelpers.GlobalScale;
        if( EffectMod.Current != null ) {
            if( Gui.RadioButton( $"更新 {EffectMod.Current.Name} 的副本¦Copy of {EffectMod.Current.Name}, updated", IntoMod ) ) { IntoMod = true; Result = null; }
            if( Gui.RadioButton( "新建模组¦New mod", !IntoMod ) ) { IntoMod = false; Result = null; }
        }
        else IntoMod = false;
        if( IntoMod && EffectMod.Current?.Slot is { } slot ) Modern.Hint( FontAwesomeIcon.Lock, $"{slot.About}：只能更新 {slot.EditableCount} 个可改的特效，其他文件原样保留¦{slot.About}: only its {slot.EditableCount} editable effects can be updated; every other file stays as it is", Modern.Orchid );
        ImGui.SetNextItemWidth( width );
        Gui.InputTextWithHint( "##name", IntoMod ? "名称（留空沿用原名）¦Name (empty keeps it)" : "模组名称¦Mod name", ref Name, 128 );
        ImGui.SameLine();
        ImGui.SetNextItemWidth( width * 0.7f );
        if( !IntoMod ) {
            Gui.InputTextWithHint( "##author", "作者¦Author", ref Author, 128 );
            ImGui.SameLine();
            ImGui.SetNextItemWidth( width * 0.5f );
        }
        Gui.InputTextWithHint( "##version", IntoMod ? "版本（沿用）¦Version (kept)" : "版本¦Version", ref Version, 32 );
        ImGui.SameLine();
        if( Gui.Button( "刷新¦Refresh" ) ) Refresh();

        if( Rows.Count == 0 ) Gui.TextDisabled( "没有改动过的文件¦Nothing edited or replaced" );
        else if( ImGui.BeginTable( "##files", 3, ImGuiTableFlags.RowBg ) ) {
            Gui.TableSetupColumn( "文件¦File", ImGuiTableColumnFlags.WidthFixed, width * 1.1f );
            Gui.TableSetupColumn( "替换的游戏路径¦Replaces", ImGuiTableColumnFlags.WidthStretch, 1f );
            Gui.TableSetupColumn( "分组/选项¦Option", ImGuiTableColumnFlags.WidthFixed, width * 0.8f );
            ImGui.TableHeadersRow();
            for( var i = 0; i < Rows.Count; i++ ) {
                var row = Rows[i];
                ImGui.PushID( i );
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                Gui.Checkbox( row.Source.Length > 0 ? row.Source : "（新文件）¦(new)", ref row.Chosen );
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth( -1 );
                if( Gui.InputTextWithHint( "##target", "vfx/…", ref row.Target, 256 ) ) Result = null;
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth( -1 );
                if( Gui.InputTextWithHint( "##option", IntoMod ? "留空 = 改原文件¦empty = change the original" : "例如 颜色/蓝色¦e.g. Colour/Blue", ref row.Option, 128 ) ) {
                    Options[row.Source + row.Original] = row.Option;
                    Result = null;
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "留空 = 总是启用（更新模组时：直接改原来的文件）。填 组名/选项名 就能在 Penumbra 里切换；替换同一个路径的选项会自动变成单选。¦Empty = always on. group/option makes it a choice in Penumbra; options for the same path exclude each other." );
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        ImGui.BeginDisabled( !Rows.Any( r => r.Chosen ) );
        if( Gui.Button( "检查¦Check" ) ) Run( null );
        ImGui.SameLine();
        if( Gui.Button( "导出…¦Export…" ) && NativeDialogs.SaveFile( owner, "Penumbra 模组¦Penumbra mod", "pmp", Name.Length > 0 ? Name : "mod" ) is { } path ) Run( path );
        ImGui.SameLine();
        if( Gui.Button( "推送到游戏¦Show in game" ) ) Push();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if( Gui.Button( "撤回¦Take back" ) ) Try( () => { GameBridge.Send( new() { ["command"] = "clear" } ); Status = "已从游戏撤回¦Taken back"; } );
        if( Status.Length > 0 ) Gui.TextWrapped( Status );
        if( Result == null ) return;
        foreach( var file in Result.Included ) Gui.TextDisabled( $"自动带上: {file}¦included: {file}" );
        foreach( var setting in Result.Settings ) Gui.TextDisabled( $"装备设置: {setting}¦gear setting: {setting}" );
        foreach( var issue in Result.Issues.OrderByDescending( i => i.Error ) ) {
            ImGui.PushStyleColor( ImGuiCol.Text, issue.Error ? new Vector4( 1, 0.45f, 0.4f, 1 ) : new Vector4( 1, 0.8f, 0.45f, 1 ) );
            Gui.TextWrapped( $"{( issue.Error ? "错误" : "提醒" )} {Path.GetFileName( issue.Path )}: {issue.Message}" );
            ImGui.PopStyleColor();
        }
    }

    private void Try( Action action ) {
        Result = null;
        try { action(); }
        catch( Exception e ) { Status = e.Message; }
    }

    private void Push() => Try( () => {
        var (files, issues) = ModExport.Collect( Rows.Where( r => r.Chosen ).Select( r => new ModExport.Item( r.Target, r.Data() ) ) );
        Result = new ModExport.Result { Issues = issues };
        if( Result.Ok ) GameBridge.Push( files );
        Status = Result.Ok ? $"已推送 {files.Count} 个文件¦Sent {files.Count} files to the game" : "有错误，未推送¦Not sent: fix the errors below";
    } );

    private void Run( string? output ) {
        try {
            if( output != null && !IntoMod && Name.Length == 0 ) Name = Path.GetFileNameWithoutExtension( output );
            // A changed target path means a new file, not the mod's own one.
            var items = Rows.Where( r => r.Chosen ).Select( r => new ModExport.Item( r.Target, r.Data(), r.Target == r.Original && IntoMod ? r.Entry : null, r.Option ) );
            Result = ModExport.Export( output ?? "", new ModExport.Info( Name, Author, Version ), items, IntoMod, overwrite: true, checkOnly: output == null );
            Status = !Result.Ok ? "有错误，未导出¦Not exported: fix the errors below" : output == null ? "检查通过¦Checks passed" : $"已导出: {Result.Output}¦Exported: {Result.Output}";
        }
        catch( Exception e ) {
            Result = null;
            Status = e.Message;
        }
    }
}
