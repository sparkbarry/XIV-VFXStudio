using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using Pages = VfxEditor.Standalone.Editor.Pages;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// "My presets" in the shelf under the outline: the effects the user keeps, as pictures. Dragged into the outline or the preview one
/// goes into the open effect as it was kept; a click offers other colours, sizes and lengths first.
/// </summary>
internal sealed unsafe class MyPresets {
    public const string Title = "我的预设¦My presets";
    private const string Payload = "MyPreset", Settings = "##preset", Keeping = "存为我的预设¦Keep as a preset", Changing = "改名和分类¦Name and category", Removing = "删除预设¦Delete preset";

    private readonly HostUi Ui;
    private readonly EditorSession Session;
    private readonly EffectSelection Selection;

    private List<PresetLibrary.Preset> All = [];
    private int Seen = -1; // the library's changes when All was read
    private DateTime SeenFolder;
    private double Checked;
    private string Words = "", Category = "", Fresh = "";

    private PresetLibrary.Preset? Dragged;

    // The one whose settings are open
    private PresetLibrary.Preset? Chosen;
    private Vector3? Main, Accent; // null keeps the colour as it is
    private float Size = 1, Length = 1;
    private Vector2 Beside;
    private bool Opening;

    // The dialogs
    private string? Dialog;
    private PresetLibrary.Preset? Subject;
    private string Name = "", Group = "", About = "", Problem = "";
    private bool Whole;
    private List<string> Parts = [];

    public MyPresets( HostUi ui, EditorSession session, EffectSelection selection ) {
        (Ui, Session, Selection) = (ui, session, selection);
        EffectDrops.Kinds.Add( new( Payload, false, ( file, _ ) => { if( Dragged is { } preset ) Apply( preset, new(), file ); } ) );
    }

    // ===== The page =====

    private void Refresh() {
        // Changes made here (or by an AI client) are counted; other programs show in the folder
        var now = ImGui.GetTime();
        var look = now - Checked > 2;
        if( look ) Checked = now;
        var folder = look && Directory.Exists( PresetLibrary.Root ) ? Directory.GetLastWriteTimeUtc( PresetLibrary.Root ) : SeenFolder;
        if( Seen == PresetLibrary.Changes && folder == SeenFolder ) return;
        (Seen, SeenFolder) = (PresetLibrary.Changes, folder);
        try { All = [.. PresetLibrary.List( "effect" ).OrderByDescending( p => p.Created )]; }
        catch( Exception e ) { Dalamud.Error( e, "My presets" ); }
        if( Chosen != null ) Chosen = All.FirstOrDefault( p => p.Id == Chosen.Id );
        if( !Categories().Contains( Category, StringComparer.OrdinalIgnoreCase ) ) Category = "";
    }

    private List<string> Categories() => [.. All.Select( p => p.Category ).Where( c => c.Length > 0 ).Distinct( StringComparer.OrdinalIgnoreCase ).Order( StringComparer.CurrentCultureIgnoreCase )];

    public void Draw() {
        Refresh();
        var s = ImGuiHelpers.GlobalScale;
        var gap = 6 * s;
        var button = ImGui.GetFrameHeight();
        var low = ImGui.GetWindowHeight() < 190 * s; // on a small screen: more room for the pictures
        ImGui.SetNextItemWidth( Math.Max( 40 * s, ImGui.GetContentRegionAvail().X - ( button + gap ) * 2 ) );
        Gui.InputTextWithHint( "##find", "搜索名称、分类、说明¦Search name, category, notes", ref Words, 64 );
        ImGui.SameLine( 0, gap );
        if( Square( FontAwesomeIcon.Plus, "keep", Selection.File != null ? "把选中的部分或整个特效存下来¦Keep the selected parts or the whole effect" : "先打开一个特效，才能存成预设¦Open an effect first to keep it", Selection.File != null ) ) Keep();
        ImGui.SameLine( 0, gap );
        if( Square( FontAwesomeIcon.EllipsisH, "more", "导入、导出¦Import and export" ) ) ImGui.OpenPopup( "##more" );
        if( ImGui.BeginPopup( "##more" ) ) {
            More( low );
            ImGui.EndPopup();
        }
        if( All.Count == 0 ) { Empty(); DrawSettings(); return; }

        var categories = Categories();
        if( categories.Count > 0 && !low ) {
            var (used, room) = (0f, ImGui.GetContentRegionAvail().X);
            foreach( var category in categories.Prepend( "" ) ) {
                var name = category.Length == 0 ? Gui.T( "全部¦All" ) : Pages.Fit( category, 120 * s );
                var wide = ImGui.CalcTextSize( name ).X + 16 * s;
                if( used > 0 && used + gap + wide <= room ) { ImGui.SameLine( 0, gap ); used += gap + wide; }
                else used = wide;
                if( Modern.ChipButton( $"##c{category}", name, string.Equals( category, Category, StringComparison.OrdinalIgnoreCase ) ? Modern.Blue : Modern.Grey ) ) Category = category;
            }
            ImGui.Dummy( new Vector2( 0, 1 * s ) );
        }

        var words = Words.Trim();
        var shown = All.Where( p => Category.Length == 0 || string.Equals( p.Category, Category, StringComparison.OrdinalIgnoreCase ) )
            .Where( p => words.Length == 0 || $"{p.Name}\n{p.Category}\n{p.Description}".Contains( words, StringComparison.OrdinalIgnoreCase ) ).ToList();
        if( shown.Count == 0 ) Modern.Hint( "没有符合的预设¦No preset matches" );
        if( low ) DrawCards( shown, s, gap, 100 );
        else {
            if( ImGui.BeginChild( "##cards" ) ) DrawCards( shown, s, gap, 130 ); // the search stays in sight above them
            ImGui.EndChild();
        }
        DrawSettings();
    }

    private static bool Square( FontAwesomeIcon icon, string id, string help, bool enabled = true ) {
        if( !enabled ) ImGui.BeginDisabled();
        var hit = ImGui.Button( $"{icon.ToIconString()}##{id}", new Vector2( ImGui.GetFrameHeight() ) );
        if( !enabled ) ImGui.EndDisabled();
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( help );
        return hit;
    }

    private void Empty() {
        ImGui.Dummy( new Vector2( 0, 2 * ImGuiHelpers.GlobalScale ) );
        Modern.Hint( "把做好的特效，或者其中几个部分存在这里，以后换个颜色、大小再用¦Keep effects you made, or parts of them, and use them again in other colours and sizes" );
        ImGui.Dummy( new Vector2( 0, 2 * ImGuiHelpers.GlobalScale ) );
        if( Modern.Secondary( FontAwesomeIcon.Plus, "存当前特效¦Keep this effect", Selection.File != null ) ) Keep();
        Modern.Flow( "导入…¦Import…", true );
        if( Modern.Secondary( FontAwesomeIcon.FileImport, "导入…¦Import…" ) ) Import();
    }

    /// <param name="choose">With the categories, where there is no room for them on the page.</param>
    private void More( bool choose ) {
        if( choose && Categories() is { Count: > 0 } categories && Gui.BeginMenu( "分类¦Category" ) ) {
            if( Gui.MenuItem( "全部¦All", "", Category.Length == 0 ) ) Category = "";
            foreach( var category in categories ) if( ImGui.MenuItem( $"{category}##{category}", "", string.Equals( category, Category, StringComparison.OrdinalIgnoreCase ) ) ) Category = category;
            ImGui.EndMenu();
        }
        if( Gui.MenuItem( "导入预设…¦Import presets…" ) ) Import();
        if( Gui.MenuItem( "导出全部…¦Export all…", "", false, All.Count > 0 ) ) Export( All, Gui.T( "我的预设¦My presets" ) );
        if( Category.Length > 0 && ImGui.MenuItem( Gui.T( $"导出“{Category}”这一类…¦Export the category {Category}…" ) + "###exportCategory" ) )
            Export( All.Where( p => string.Equals( p.Category, Category, StringComparison.OrdinalIgnoreCase ) ), Category );
        ImGui.Separator();
        if( Gui.MenuItem( "打开预设文件夹¦Open the presets folder" ) ) {
            Directory.CreateDirectory( PresetLibrary.Root );
            Process.Start( new ProcessStartInfo( PresetLibrary.Root ) { UseShellExecute = true } );
        }
    }

    private void DrawCards( List<PresetLibrary.Preset> shown, float s, float gap, float least ) {
        var room = ImGui.GetContentRegionAvail().X;
        var columns = Math.Clamp( ( int )( ( room + gap ) / ( least * s ) ), 1, 6 );
        var cell = MathF.Floor( ( room - gap * ( columns - 1 ) ) / columns );
        var picture = new Vector2( cell, MathF.Floor( cell * 2 / 3 ) );
        var card = picture + new Vector2( 0, ImGui.GetTextLineHeight() + 8 * s );
        for( var n = 0; n < shown.Count; n++ ) {
            var p = shown[n];
            if( n % columns != 0 ) ImGui.SameLine( 0, gap );
            ImGui.PushID( p.Id );
            var at = ImGui.GetCursorScreenPos();
            if( ImGui.InvisibleButton( "##card", card ) ) Choose( p, new Vector2( ImGui.GetWindowPos().X + ImGui.GetWindowWidth() + 14 * s, at.Y ) );
            if( p.Id == Fresh ) { ImGui.SetScrollHereY( 0 ); Fresh = ""; }
            var hovered = ImGui.IsItemHovered();
            if( ImGui.BeginPopupContextItem( "##menu" ) ) {
                Menu( p );
                ImGui.EndPopup();
            }
            if( ImGui.BeginDragDropSource() ) {
                Dragged = p;
                ImGui.SetDragDropPayload( Payload, null, 0 );
                ImGui.TextUnformatted( p.Name );
                Gui.TextDisabled( Selection.File != null ? "放到大纲或预览里，加进当前特效¦Drop on the outline or the preview to add it to this effect" : "放到大纲或预览里，生成一个新特效¦Drop on the outline or the preview to make a new effect" );
                ImGui.EndDragDropSource();
            }
            else if( hovered ) Gui.SetTooltip( $"{p.Name}\n{Facts( p )}{( p.Description.Length > 0 ? "\n" + p.Description : "" )}\n" + Gui.T( "点击换颜色和大小，拖进预览直接加上，右键改名、导出¦Click for colours and size, drag into the preview to add it, right-click to rename or export" ) );
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled( at, at + card, hovered ? 0xFF2D2E32u : 0xFF232325u, 5 * s );
            DrawPicture( p, at, picture, 5 * s, ImDrawFlags.RoundCornersTop );
            draw.AddText( at + new Vector2( 6 * s, picture.Y + 4 * s ), 0xFFE2E2E2, Pages.Fit( p.Name, cell - 12 * s ) );
            if( Chosen?.Id == p.Id && ImGui.IsPopupOpen( "", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel ) ) draw.AddRect( at, at + card, ImGui.GetColorU32( Modern.Blue ), 5 * s, 0, 2 * s );
            ImGui.PopID();
        }
    }

    /// <summary>The picture, filling its place whatever its own shape is; an icon where there is none.</summary>
    private static void DrawPicture( PresetLibrary.Preset preset, Vector2 at, Vector2 size, float round, ImDrawFlags corners ) {
        var draw = ImGui.GetWindowDrawList();
        if( preset.Thumbnail is { } path && Dalamud.TextureProvider?.GetFromFile( path )?.GetWrapOrDefault() is { } wrap && wrap.Handle.Handle != 0 ) {
            var (own, place) = (( float )wrap.Width / wrap.Height, size.X / size.Y);
            var cut = own > place ? new Vector2( ( 1 - place / own ) / 2, 0 ) : new Vector2( 0, ( 1 - own / place ) / 2 );
            draw.AddImageRounded( new ImTextureRef( null, wrap.Handle ), at, at + size, cut, Vector2.One - cut, 0xFFFFFFFF, round, corners );
            return;
        }
        draw.AddRectFilled( at, at + size, 0xFF1B1B1Du, round, corners );
        var icon = FontAwesomeIcon.Magic.ToIconString();
        draw.AddText( at + ( size - ImGui.CalcTextSize( icon ) ) / 2, 0xFF6A6A70, icon );
    }

    private static float Number( PresetLibrary.Preset preset, string name, float without ) => preset.Info[name] is JsonValue v && v.TryGetValue( out float n ) ? n : without;

    private static Vector3? Colour( PresetLibrary.Preset preset, string name ) =>
        preset.Info[name] is JsonArray { Count: 3 } a && a.All( c => c is JsonValue v && v.TryGetValue( out float _ ) ) ? new( a[0]!.GetValue<float>(), a[1]!.GetValue<float>(), a[2]!.GetValue<float>() ) : null;

    private static string Facts( PresetLibrary.Preset preset ) {
        int Count( string of ) => preset.Info["counts"]?[of] is JsonValue v && v.TryGetValue( out int n ) ? n : 0;
        var loops = preset.Info["loops"] is JsonValue l && l.TryGetValue( out bool on ) && on;
        var seconds = Number( preset, "frames", 0 ) / 30;
        var facts = Gui.T( loops ? "一直循环¦Loops" : $"{seconds:0.0} 秒¦{seconds:0.0} s" ) + " · " + Gui.T( $"发射器 {Count( "emitters" )}，粒子 {Count( "particles" )}¦{Count( "emitters" )} emitters, {Count( "particles" )} particles" );
        return ( preset.Category.Length > 0 ? preset.Category + " · " : "" ) + facts;
    }

    // ===== Using one =====

    private void Choose( PresetLibrary.Preset preset, Vector2 beside ) {
        if( Chosen?.Id != preset.Id ) (Main, Accent, Size, Length) = (null, null, 1, 1);
        (Chosen, Beside, Opening, Problem) = (preset, beside, true, "");
    }

    private void DrawSettings() {
        var s = ImGuiHelpers.GlobalScale;
        if( Opening ) ImGui.OpenPopup( Settings );
        Opening = false;
        if( Chosen == null ) return;
        var width = 300 * s;
        ImGui.SetNextWindowPos( Beside, ImGuiCond.Appearing, new Vector2( 0, 0.5f ) );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 12, 12 ) * s );
        var open = ImGui.BeginPopup( Settings );
        ImGui.PopStyleVar();
        if( !open ) return;
        var p = Chosen;
        var at = ImGui.GetCursorScreenPos();
        var picture = new Vector2( width, width * 0.56f );
        ImGui.Dummy( picture );
        DrawPicture( p, at, picture, 6 * s, ImDrawFlags.RoundCornersAll );
        Modern.Title( Pages.Fit( p.Name, width / 1.25f ), 1.2f );
        ImGui.PushTextWrapPos( ImGui.GetCursorPosX() + width );
        Gui.TextDisabled( Pages.Fit( Facts( p ), width ) );
        if( p.Description.Length > 0 ) ImGui.TextUnformatted( p.Description );
        ImGui.PopTextWrapPos();
        ImGui.Dummy( new Vector2( 0, 2 * s ) );

        var (main, accent) = (Main ?? Colour( p, "main" ) ?? Vector3.One, Accent ?? Colour( p, "accent" ));
        if( Gui.ColorEdit3( "主色¦Main colour", ref main, ImGuiColorEditFlags.NoInputs ) ) Main = main;
        if( accent is { } second ) {
            ImGui.SameLine( 0, 18 * s );
            if( Gui.ColorEdit3( "辅色¦Second colour", ref second, ImGuiColorEditFlags.NoInputs ) ) Accent = second;
        }
        Gui.TextDisabled( "大小¦Size" );
        ImGui.SetNextItemWidth( width );
        ImGui.SliderFloat( "##size", ref Size, EffectTemplates.SmallestSize, EffectTemplates.LargestSize, "%.2f ×", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp );
        var seconds = Number( p, "frames", 0 ) * Length / 30;
        var loops = p.Info["loops"] is JsonValue l && l.TryGetValue( out bool on ) && on;
        Gui.TextDisabled( loops ? "时长（越长越慢）¦Length (longer is slower)" : $"时长：{seconds:0.0} 秒¦Length: {seconds:0.0} s" );
        ImGui.SetNextItemWidth( width );
        var longest = Math.Max( 1, Number( p, "longest", EffectTemplates.LongestLength ) );
        ImGui.SliderFloat( "##length", ref Length, EffectTemplates.ShortestLength, longest, "%.2f ×", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp );
        var changed = Main != null || Accent != null || Size != 1 || Length != 1;
        if( Modern.Secondary( FontAwesomeIcon.Undo, "恢复原样¦As it was kept", changed ) ) (Main, Accent, Size, Length) = (null, null, 1, 1);
        ImGui.Dummy( new Vector2( 0, 2 * s ) );

        var options = new EffectTemplates.Options( Main, Accent, Size, Length );
        var done = false;
        if( Selection.File is { } file ) {
            if( Modern.Primary( FontAwesomeIcon.Plus, "加进当前特效¦Add to this effect", Modern.Blue, true, width ) ) done = Apply( p, options, file );
            if( Modern.Secondary( FontAwesomeIcon.Magic, "做成新特效¦Make a new effect" ) ) done = Apply( p, options, null );
        }
        else if( Modern.Primary( FontAwesomeIcon.Magic, "做成新特效¦Make a new effect", Modern.Blue, true, width ) ) done = Apply( p, options, null );
        if( Problem.Length > 0 ) Wrong( width );
        if( done ) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void Wrong( float width ) {
        ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
        ImGui.PushTextWrapPos( ImGui.GetCursorPosX() + width );
        ImGui.TextUnformatted( Problem );
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    /// <summary>What went wrong, in the chosen language; null when it worked.</summary>
    private static string? Failure( JsonObject result ) => result["ok"]?.GetValue<bool>() == true ? null : Gui.Message( result["error"]?["message"]?.ToString() ?? "没有成功 / it did not work" );

    private static void Warn( JsonObject result ) {
        if( result["data"]?["warnings"] is JsonArray { Count: > 0 } warnings ) Toasts.Show( string.Join( "\n", warnings.Take( 3 ).Select( w => Gui.Message( w!.ToString() ) ) ), true );
    }

    /// <param name="into">The effect to add it to; null makes one of its own.</param>
    private bool Apply( PresetLibrary.Preset preset, EffectTemplates.Options options, AvfxFile? into ) {
        Problem = "";
        if( into == null && Gui.Modern ) Ui.UseWorkspace( 0 );
        var result = Session.ApplyPreset( preset.Id, options, into == null ? null : Session.IdOf( into ) );
        if( Failure( result ) is { } why ) {
            Problem = why;
            Toasts.Show( why, true );
            return false;
        }
        if( into != null ) {
            // What was added is selected, so that it can be moved or changed at once
            var added = result["data"]!["added"]!["emitter"] as JsonArray ?? [];
            Selection.Set( [.. added.Select( i => ( AvfxNode )into.Main.Emitters[i!.GetValue<int>()] )] );
            Selection.Touch();
            Toasts.Edited( $"已把“{preset.Name}”加进当前特效¦Added {preset.Name} to this effect", into.Command );
        }
        else Toasts.Show( $"已用“{preset.Name}”做成新特效¦Made a new effect from {preset.Name}" );
        Warn( result );
        return true;
    }

    private void Menu( PresetLibrary.Preset p ) {
        if( Gui.MenuItem( "加进当前特效¦Add to this effect", "", false, Selection.File != null ) ) Apply( p, new(), Selection.File );
        if( Gui.MenuItem( "做成新特效¦Make a new effect" ) ) Apply( p, new(), null );
        ImGui.Separator();
        if( Gui.MenuItem( "改名和分类…¦Name and category…" ) ) (Dialog, Subject, Name, Group, About, Problem) = (Changing, p, p.Name, p.Category, p.Description, "");
        if( Gui.MenuItem( "用预览画面作封面¦Use the preview as its picture", "", false, Selection.File != null ) ) TakePicture( p );
        if( Gui.MenuItem( "导出…¦Export…" ) ) Export( [p], p.Name );
        ImGui.Separator();
        if( Gui.MenuItem( "删除…¦Delete…" ) ) (Dialog, Subject, Problem) = (Removing, p, "");
    }

    private void TakePicture( PresetLibrary.Preset preset ) {
        try {
            if( Ui.PreviewPicture( 480, 320 ) is not { } png ) { Toasts.Show( "预览里现在没有画面，暂停在看得见特效的那一帧再试¦The preview is empty now: pause where the effect can be seen and try again", true ); return; }
            PresetLibrary.SetThumbnail( preset, png );
            Toasts.Show( $"已更换“{preset.Name}”的封面¦Changed the picture of {preset.Name}" );
        }
        catch( Exception e ) { Toasts.Show( Gui.Message( e.Message ), true ); }
    }

    // ===== Keeping and changing =====

    /// <summary>Asks for a name for what is selected, or for the whole effect.</summary>
    public void Keep() {
        if( Selection.File is not { } file ) { Toasts.Show( "先打开一个特效¦Open an effect first", true ); return; }
        Parts = [.. Selection.Nodes.Select( n => PartOf( file, n ) ).OfType<string>().Distinct()];
        var source = Session.IdOf( file ) is { } id ? Session.OpenDocuments.FirstOrDefault( d => d.Id == id )?.SourcePath : null;
        (Dialog, Subject, Whole, Group, About, Problem) = (Keeping, null, Parts.Count == 0, Category, "", "");
        Name = Parts.Count == 1 && Selection.Active is { } only ? EffectSelection.NameOf( only ) : Path.GetFileNameWithoutExtension( source ?? "" );
    }

    private static string? PartOf( AvfxFile file, AvfxNode node ) => node switch {
        AvfxTimeline t => $"timeline:{file.Main.Timelines.IndexOf( t )}",
        AvfxEmitter e => $"emitter:{file.Main.Emitters.IndexOf( e )}",
        AvfxParticle p => $"particle:{file.Main.Particles.IndexOf( p )}",
        AvfxEffector f => $"effector:{file.Main.Effectors.IndexOf( f )}",
        _ => null, // the rest comes along with what uses it
    };

    /// <summary>Drawn whether the shelf is in front or not: the menus of the outline and the preview open them too.</summary>
    public void DrawDialogs() {
        if( Dialog is { } asked ) Gui.OpenPopup( asked );
        Dialog = null;
        DrawNaming( Keeping );
        DrawNaming( Changing );
        DrawRemoving();
    }

    private static bool Begin( string title ) {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos( viewport.WorkPos + viewport.WorkSize / 2, ImGuiCond.Appearing, new Vector2( 0.5f ) );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 16, 14 ) * ImGuiHelpers.GlobalScale );
        var open = ImGui.BeginPopupModal( Gui.Label( title ), ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings );
        ImGui.PopStyleVar();
        return open;
    }

    private void DrawNaming( string title ) {
        if( !Begin( title ) ) return;
        var s = ImGuiHelpers.GlobalScale;
        var width = 380 * s;
        var keeping = title == Keeping;
        if( keeping && Parts.Count > 0 ) {
            if( Gui.RadioButton( $"选中的 {Parts.Count} 个部分¦The {Parts.Count} selected part(s)", !Whole ) ) Whole = false;
            ImGui.SameLine( 0, 18 * s );
            if( Gui.RadioButton( "整个特效¦The whole effect", Whole ) ) Whole = true;
        }
        if( keeping ) {
            ImGui.PushTextWrapPos( ImGui.GetCursorPosX() + width );
            Modern.Hint( Whole ? "贴图、模型和声音会一起存好¦Its textures, models and sounds are kept with it" : "用到的贴图、模型和发射它们的部分会一起存好¦What they use and what emits them is kept too" );
            ImGui.PopTextWrapPos();
            ImGui.Dummy( new Vector2( 0, 2 * s ) );
        }
        Gui.TextDisabled( "名称¦Name" );
        ImGui.SetNextItemWidth( width );
        if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
        var enter = ImGui.InputText( "##name", ref Name, 100, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll );
        Gui.TextDisabled( "分类（可不填）¦Category (optional)" );
        ImGui.SetNextItemWidth( width );
        enter |= Gui.InputTextWithHint( "##category", "比如：刀光、光环¦Such as: slashes, rings", ref Group, 100, ImGuiInputTextFlags.EnterReturnsTrue );
        var used = 0f;
        foreach( var category in Categories().Take( 12 ) ) {
            var name = Pages.Fit( category, 120 * s );
            var wide = ImGui.CalcTextSize( name ).X + 16 * s;
            if( used > 0 && used + 6 * s + wide <= width ) { ImGui.SameLine( 0, 6 * s ); used += 6 * s + wide; }
            else used = wide;
            if( Modern.ChipButton( $"##pick{category}", name, category == Group ? Modern.Blue : Modern.Grey ) ) Group = category;
        }
        Gui.TextDisabled( "说明（可不填）¦Notes (optional)" );
        ImGui.InputTextMultiline( "##about", ref About, 2000, new Vector2( width, ImGui.GetTextLineHeight() * 3 + ImGui.GetStyle().FramePadding.Y * 2 ) );
        if( Problem.Length > 0 ) Wrong( width );
        ImGui.Dummy( new Vector2( 0, 4 * s ) );
        var ready = Name.Trim().Length > 0;
        if( ( Modern.Primary( FontAwesomeIcon.Check, "保存¦Save", Modern.Blue, ready ) || enter && ready ) && ( keeping ? KeepNow() : ChangeNow() ) ) ImGui.CloseCurrentPopup();
        Cancel();
        ImGui.EndPopup();
    }

    private static void Cancel() {
        ImGui.SameLine();
        if( Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) || ImGui.IsKeyPressed( ImGuiKey.Escape ) && !ImGui.IsPopupOpen( "", ImGuiPopupFlags.AnyPopupId ) ) ImGui.CloseCurrentPopup();
    }

    private bool KeepNow() {
        if( Selection.File is not { } file || Session.IdOf( file ) is not { } id ) { Problem = Gui.T( "这个特效已经关闭¦This effect has been closed" ); return false; }
        var result = Session.SavePreset( id, Name, Group, About, Whole ? null : [.. Parts] );
        if( Failure( result ) is { } why ) { Problem = why; return false; }
        Show( result["data"]!["preset"]! );
        Toasts.Show( $"已存进我的预设：{result["data"]!["preset"]!["name"]}¦Kept in My presets: {result["data"]!["preset"]!["name"]}" );
        Warn( result );
        return true;
    }

    private bool ChangeNow() {
        if( Subject == null ) return true;
        var result = Session.UpdatePreset( Subject.Id, Name, Group, About );
        if( Failure( result ) is { } why ) { Problem = why; return false; }
        return true;
    }

    /// <summary>Brings the page to the front with this preset in sight.</summary>
    private void Show( JsonNode preset ) {
        (Words, Category, Fresh) = ("", "", preset["id"]!.ToString());
        Ui.ShowMyPresets();
    }

    private void DrawRemoving() {
        if( !Begin( Removing ) ) return;
        if( Subject is { } p ) {
            Gui.TextUnformatted( $"删除“{p.Name}”？删除后不能恢复。¦Delete {p.Name}? This cannot be undone." );
            Gui.TextDisabled( "已经用它做的特效不受影响¦Effects already made from it stay as they are" );
        }
        if( Problem.Length > 0 ) Wrong( 380 * ImGuiHelpers.GlobalScale );
        ImGui.Dummy( new Vector2( 0, 4 * ImGuiHelpers.GlobalScale ) );
        if( Modern.Primary( FontAwesomeIcon.Trash, "删除¦Delete", Modern.Red ) ) {
            Problem = Subject == null ? "" : Failure( Session.DeletePreset( Subject.Id ) ) ?? "";
            if( Problem.Length == 0 ) ImGui.CloseCurrentPopup();
        }
        Cancel();
        ImGui.EndPopup();
    }

    // ===== Sharing =====

    private void Export( IEnumerable<PresetLibrary.Preset> presets, string name ) {
        var ids = presets.Select( p => p.Id ).ToArray();
        if( NativeDialogs.SaveFile( Ui.Window, "XIV-VFXStudio 预设¦XIV-VFXStudio presets", PresetLibrary.Extension[1..], name ) is not { } path ) return;
        var result = Session.ExportPresets( ids, path, true ); // Windows has asked about a file that is there
        if( Failure( result ) is { } why ) Toasts.Show( why, true );
        else Toasts.Show( $"已导出 {ids.Length} 个预设：{Path.GetFileName( path )}¦Exported {ids.Length} preset(s): {Path.GetFileName( path )}" );
    }

    private void Import() {
        foreach( var path in NativeDialogs.OpenFiles( Ui.Window, "XIV-VFXStudio 预设¦XIV-VFXStudio presets", "*" + PresetLibrary.Extension ) ) Import( path );
    }

    /// <summary>Takes in a file of presets, also one dropped on the window.</summary>
    public void Import( string path ) {
        var result = Session.ImportPresets( path );
        if( Failure( result ) is { } why ) { Toasts.Show( why, true ); return; }
        var added = ( JsonArray )result["data"]!["added"]!;
        var here = ( ( JsonArray )result["data"]!["alreadyHere"]! ).Count;
        if( added.OfType<JsonObject>().FirstOrDefault( p => p["kind"]?.ToString() == "effect" ) is { } first ) Show( first );
        Toasts.Show( added.Count == 0 ? "这些预设已经都有了¦These presets are all here already"
            : here == 0 ? $"已导入 {added.Count} 个预设¦Imported {added.Count} preset(s)" : $"已导入 {added.Count} 个预设，另有 {here} 个已经有了¦Imported {added.Count} preset(s); {here} were here already" );
    }
}
