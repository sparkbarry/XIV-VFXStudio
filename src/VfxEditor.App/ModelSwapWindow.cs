using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;
using Thing = VfxEditor.Standalone.Core.ModelSwap.Thing;

namespace VfxEditor.App;

/// <summary>Makes gear, a minion or a mount look like another: pick what changes, pick what it becomes, see it, keep it as an option.</summary>
internal sealed unsafe partial class ModelSwapWindow {
    public const string Title = "装备与部件¦Gear & parts###ModelSwap";
    public bool IsOpen;

    private static readonly (string Name, string[] Kinds)[] Groups = [
        ("装备¦Gear", ["head", "body", "hands", "legs", "feet", "ears", "neck", "wrists", "ring"]), ("武器¦Weapons", ["weapon", "offHand"]),
        ("宠物¦Minions", ["minion"]), ("坐骑¦Mounts", ["mount"]), ("配饰¦Accessories", ["ornament"]), ("怪物¦Monsters", ["monster"]),
    ];

    private string Kind = "body", SourceKind = "body", Query = "", Status = "";
    private Thing? Target, Source;
    private bool PickingSource, Focus, Before;
    private Task<List<Thing>>? Reading;
    private Task<ModelSwap.Swap>? Working;
    private List<Thing> Found = [];
    private string FoundFor = "\0";
    private int Total;
    private bool Showing;

    private readonly nint owner;
    private readonly Action<Thing?, bool> show;
    private readonly Action saveOption, pack;

    /// <param name="show">Shows a thing in the preview, as it is now or as the game has it; null puts the character back.</param>
    public ModelSwapWindow( nint owner, Action<Thing?, bool> show, Action saveOption, Action pack ) {
        (this.owner, this.show, this.saveOption, this.pack) = (owner, show, saveOption, pack);
        New = new( owner, Placed );
    }

    private static float S => ImGuiHelpers.GlobalScale;

    /// <summary>Self-test: "kind|what changes|what it becomes".</summary>
    public void Open( string? test = null ) {
        IsOpen = true;
        if( Gui.Modern && Target == null && test == null ) Local = true;
        // Back in the workspace with something chosen: it is worn again
        if( Target != null && !Showing && test == null ) Look( Target );
        if( test?.Split( '|' ) is not [var kind, var target, ..] parts ) return;
        (Kind, SourceKind) = (kind, kind);
        Choose( ModelSwap.Find( kind, target ) );
        if( parts.Length < 3 ) return;
        if( parts[2] == "local" ) Local = true;
        else if( File.Exists( parts[2] ) ) { Local = true; if( VfxEditor.Standalone.Core.GearImport.Is( parts[2] ) ) New.Start( Target!, parts[2], [] ); else if( TexImport.Is( parts[2] ) || parts[2].EndsWith( ".mtrl", StringComparison.OrdinalIgnoreCase ) ) Dropped.Add( parts[2] ); else Use( parts[2] ); }
        else Choose( ModelSwap.Find( SourceKind = parts.ElementAtOrDefault( 3 ) ?? kind, parts[2] ) );
    }

    public void Draw() {
        if( !IsOpen ) {
            if( Showing ) { Showing = false; show( null, false ); }
            return;
        }
        ImGui.SetNextWindowSize( new Vector2( 460, 760 ) * S, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            if( ImGui.IsWindowHovered( ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) ) HoveredFrame = ImGui.GetFrameCount();
            DrawBody();
        }
        ImGui.End();
    }

    private static ModelSwap.Swap? MadeFor( Thing? t ) => t == null ? null : ModelSwap.Swaps.LastOrDefault( s => s.Target.Key == t.Key );

    private void Look( Thing t, bool before = false ) {
        (Before, Showing) = (before, true);
        show( t, before );
    }

    // ===== Choosing =====

    private void Choose( Thing thing ) {
        (Status, Query) = ("", "");
        if( !PickingSource || Target == null ) {
            (Target, Source, PickingSource, Focus) = (thing, null, true, !Local);
            if( !thing.Creature || !Creatures.Contains( SourceKind ) ) SourceKind = thing.Kind;
            Look( thing );
            return;
        }
        Source = thing;
        if( ModelSwap.Problem( Target, thing ) is { Length: > 0 } problem ) { Status = problem; return; }
        var target = Target;
        Working = Task.Run( () => ModelSwap.Prepare( target, thing ) );
    }

    private void Use( string model ) {
        if( Target is not { } target ) return;
        (Status, Source) = ("", null);
        Working = Task.Run( () => ModelSwap.Prepare( target, model ) );
    }

    private void Finish() {
        if( Working is not { IsCompleted: true } done ) return;
        Working = null;
        if( done.IsFaulted ) {
            var why = done.Exception!.InnerException!;
            Status = why is ArgumentException ? why.Message : $"没有换成：{why.Message}¦It did not work: {why.Message}";
            if( why is not ArgumentException ) Dalamud.Error( why, "Model swap" );
            return;
        }
        if( MadeFor( done.Result.Target ) is { Local.Count: > 0 } old ) {
            if( done.Result.Source == null ) { ModelSwap.Add( done.Result ); ModelSwap.Carry( old, done.Result ); }
            else { ModelSwap.Add( done.Result ); Toasts.Show( Gui.T( $"之前换上的 {old.Local.Count} 个本地文件不再使用¦The {old.Local.Count} local files put in before are no longer used" ) ); }
        }
        else ModelSwap.Add( done.Result );
        (Target, PickingSource) = (done.Result.Target, false);
        Look( done.Result.Target );
    }

    private static readonly string[] Creatures = ["minion", "mount", "ornament", "monster"];

    private void Switch( string kind ) {
        if( kind == Kind ) return;
        (Kind, SourceKind, Target, Source, PickingSource, Query, Status) = (kind, kind, null, null, false, "", "");
        Unplaced.Clear();
        New.Close();
    }

    private static string NameOf( string kind ) => ModelSwap.Kinds.First( k => k.Id == kind ).Name;

    // ===== Drawing =====

    private void DrawBody() {
        Reading ??= Task.Run( ModelSwap.All );
        Finish();
        FinishLocal();
        TakeDropped();
        New.Finish();
        if( Local ) Watch();
        TakeWanted();
        if( Gui.Modern && Target != null ) { Header( Target ); DrawChosen(); Others(); return; }
        var group = Array.FindIndex( Groups, g => g.Kinds.Contains( Kind ) );
        var picked = LocalFiles.Pills( "groups", [.. Groups.Select( g => g.Name )], group );
        if( picked != group ) Switch( Groups[picked].Kinds[picked == 0 ? 1 : 0] );
        if( Groups[picked].Kinds is { Length: > 1 } kinds ) {
            var at = Array.IndexOf( kinds, Kind );
            var slot = LocalFiles.Pills( "slots", [.. kinds.Select( NameOf )], at );
            if( slot != at ) Switch( kinds[slot] );
        }
        ImGui.Spacing();

        if( !Gui.Modern || !Local ) Pair();
        Way();
        DrawChosen();
        Others();
    }

    /// <summary>Its own parts, or something else of the game's in its place.</summary>
    private void Way() {
        if( Target != null ) {
            var way = LocalFiles.Pills( "way", Gui.Modern ? ["部件和本地文件¦Parts and my files", "换成游戏里的¦Something of the game's"] : ["换本地文件¦Files of my own", "换成游戏里的¦Something of the game's"], Local ? 0 : 1 ) == 0;
            if( way != Local ) (Local, Focus, ListedFor, Status, Query) = (way, !way, "", "", "");
            ImGui.Spacing();
        }
    }

    private void DrawChosen() {
        if( Working != null || Converting != null ) { Modern.Hint( FontAwesomeIcon.HourglassHalf, "正在替换…¦Working…" ); ImGui.Spacing(); }
        if( Status.Length > 0 ) { Modern.Hint( FontAwesomeIcon.ExclamationTriangle, Status, Modern.Amber ); ImGui.Spacing(); }

        if( Target != null && Local ) DrawLocal();
        else if( Target != null && !PickingSource && MadeFor( Target ) is { OnlyLocal: false } made ) Result( made );
        else Picker();
    }

    /// <summary>The two sides as they stand: what changes, and what it becomes. A click picks that side again.</summary>
    private void Pair() {
        var gap = 26 * S;
        var width = ( ImGui.GetContentRegionAvail().X - gap ) / 2;
        var made = PickingSource && !Local ? null : MadeFor( Target );
        var top = ImGui.GetCursorScreenPos();
        if( Side( "target", "要改的¦What changes", Target, Target?.Name ?? "先选一个¦Pick one first", Target == null, width ) ) (PickingSource, Focus, Target, Source, Status) = (false, true, null, null, "");
        ImGui.SameLine( 0, gap );
        var source = made != null ? made.Source : Source;
        var name = Local && made == null ? "本地文件¦Files of my own" : made?.SourceName ?? source?.Name ?? ( Target == null ? "然后选换成谁¦Then what it becomes" : "现在选换成谁¦Now pick what it becomes" );
        if( Side( "source", "换成¦Becomes", source, name, Target != null && PickingSource, width ) && Target != null ) (PickingSource, Focus, Source, Local) = (true, true, null, false);
        var arrow = FontAwesomeIcon.ArrowRight.ToIconString();
        ImGui.GetWindowDrawList().AddText( top + new Vector2( width + ( gap - ImGui.CalcTextSize( arrow ).X ) / 2, 38 * S ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), arrow );
        ImGui.Spacing();
    }

    private bool Side( string id, string title, Thing? thing, string name, bool now, float width ) {
        ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 8 * S );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 10, 8 ) * S );
        ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 1, 1, 1, 0.035f ) );
        ImGui.PushStyleColor( ImGuiCol.Border, now ? Gui.Accent : new Vector4( 1, 1, 1, 0.09f ) );
        ImGui.BeginChild( id, new Vector2( width, 88 * S ), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse );
        Gui.TextDisabled( title );
        if( id == "source" && thing == null && ( Local || MadeFor( Target ) is { Source: null } ) ) LocalFiles.Box( FontAwesomeIcon.FileImport, 40 * S );
        else LocalFiles.Picture( thing, 40 * S );
        ImGui.SameLine();
        var words = Gui.T( name );
        var room = ImGui.GetContentRegionAvail().X;
        var tall = ImGui.CalcTextSize( words, false, room ).Y;
        ImGui.SetCursorPosY( ImGui.GetCursorPosY() + Math.Max( 0, ( 40 * S - tall ) / 2 ) );
        ImGui.PushTextWrapPos( 0 );
        if( thing == null && ( id == "target" || MadeFor( Target ) is not { Source: null } ) ) ImGui.TextDisabled( words );
        else ImGui.TextUnformatted( words );
        ImGui.PopTextWrapPos();
        var over = ImGui.IsWindowHovered();
        ImGui.EndChild();
        ImGui.PopStyleColor( 2 );
        ImGui.PopStyleVar( 2 );
        if( !over ) return false;
        ImGui.SetMouseCursor( ImGuiMouseCursor.Hand );
        Gui.SetTooltip( thing == null ? name : $"{thing.Name}（点一下重新选）¦{thing.Name} (click to pick another)" );
        return ImGui.IsMouseClicked( ImGuiMouseButton.Left );
    }

    private void Picker() {
        var source = PickingSource && Target != null;
        if( source && Target!.Creature ) {
            var at = Array.IndexOf( Creatures, SourceKind );
            Gui.TextDisabled( "从哪一类里选¦Look among" );
            var then = LocalFiles.Pills( "from", [.. Creatures.Select( k => k == "monster" ? "怪物¦Monsters" : NameOf( k ) )], at );
            if( then != at ) (SourceKind, Focus) = (Creatures[then], true);
        }
        var kind = source ? SourceKind : Kind;
        ImGui.SetNextItemWidth( -1 );
        if( Focus ) { ImGui.SetKeyboardFocusHere(); Focus = false; }
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 10, 6 ) * S );
        var ready = Reading!.IsCompletedSuccessfully;
        var enter = Gui.InputTextWithHint( "##find", ready ? "搜名字¦Search by name" : "正在读取游戏里的列表…¦Reading the game's lists…", ref Query, 64, ImGuiInputTextFlags.EnterReturnsTrue );
        ImGui.PopStyleVar();
        if( Reading.IsFaulted ) { Modern.Hint( FontAwesomeIcon.ExclamationTriangle, "没有读到游戏的列表。请检查游戏目录¦The game's lists could not be read. Check the game folder", Modern.Amber ); return; }
        if( !ready ) return;
        if( $"{kind}|{source}|{Query}|{Target?.Key}" is var key && key != FoundFor ) {
            FoundFor = key;
            var words = Query.Trim().Split( ' ', StringSplitOptions.RemoveEmptyEntries );
            var all = Reading.Result.Where( t => t.Kind == kind && ( !source || t.Type == Target!.Type ) && words.All( w => t.Name.Contains( w, StringComparison.OrdinalIgnoreCase ) || t.About.Contains( w, StringComparison.OrdinalIgnoreCase ) || t.Code == w ) ).ToList();
            (Total, Found) = (all.Count, [.. all.OrderByDescending( t => words.Length > 0 && t.Name.StartsWith( words[0], StringComparison.OrdinalIgnoreCase ) ).Take( 300 )]);
        }
        if( Found.Count == 0 ) { Modern.Hint( FontAwesomeIcon.InfoCircle, "没有这个名字。试试只输入其中几个字¦Nothing by that name. Try just a part of it" ); return; }
        if( enter ) { Choose( Found[0] ); return; }
        var swaps = ModelSwap.Swaps.Count( s => s.Target.Key != Target?.Key );
        var keep = swaps == 0 ? 0 : ( Math.Min( swaps, 4 ) + 1.6f ) * ImGui.GetFrameHeightWithSpacing();
        var foot = Total > Found.Count ? ImGui.GetTextLineHeightWithSpacing() : 0;
        if( ImGui.BeginChild( "##list", new Vector2( 0, Math.Max( 180 * S, ImGui.GetContentRegionAvail().Y - keep - foot - 4 * S ) ), ImGuiChildFlags.Borders ) ) {
            var side = 32 * S;
            for( var i = 0; i < Found.Count; i++ ) {
                var t = Found[i];
                if( !ImGui.IsRectVisible( new Vector2( 1, side ) ) ) { ImGui.Dummy( new Vector2( 1, side ) ); continue; }
                ImGui.PushID( i );
                var at = ImGui.GetCursorPos();
                var right = at.X + ImGui.GetContentRegionAvail().X;
                var hit = ImGui.Selectable( "##pick", t == ( source ? Source : Target ), ImGuiSelectableFlags.AllowOverlap, new Vector2( 0, side ) );
                var after = ImGui.GetCursorPos();
                ImGui.SetCursorPos( at );
                LocalFiles.Picture( t, side );
                ImGui.SameLine();
                ImGui.SetCursorPosY( at.Y + ( side - ImGui.GetTextLineHeight() ) / 2 );
                ImGui.TextUnformatted( t.Name );
                var quiet = MadeFor( t ) != null ? Gui.T( "已替换¦Replaced" ) : t.About.Length > 0 ? t.About : t.Icon == 0 ? t.Code : "";
                var wide = ImGui.CalcTextSize( quiet ).X;
                if( quiet.Length > 0 && at.X + side + ImGui.CalcTextSize( t.Name ).X + wide + 30 * S < right ) {
                    ImGui.SameLine( right - wide );
                    ImGui.SetCursorPosY( at.Y + ( side - ImGui.GetTextLineHeight() ) / 2 );
                    ImGui.TextDisabled( quiet );
                }
                ImGui.SetCursorPos( after );
                ImGui.PopID();
                if( hit && Working == null ) { Choose( t ); break; }
            }
            ImGui.Dummy( Vector2.Zero );
        }
        ImGui.EndChild();
        if( foot > 0 ) Gui.TextDisabled( $"共 {Total} 个，只列出 {Found.Count} 个；输入名字缩小范围¦{Total} in all, {Found.Count} listed; type a name to narrow it" );
    }

    /// <summary>Done: what to look at, what to know, what to do next.</summary>
    private void Result( ModelSwap.Swap made ) {
        Modern.Card( "##done", () => {
            Modern.Hint( FontAwesomeIcon.CheckCircle, $"换好了，预览里就是换后的样子。带上了 {made.Files.Count} 个文件{( made.Settings.Count > 0 ? $"和 {made.Settings.Count} 项模组设置" : "" )}¦Done; the preview shows it. {made.Files.Count} files{( made.Settings.Count > 0 ? $" and {made.Settings.Count} table settings" : "" )} come along", Modern.Green );
            ImGui.Spacing();
            var before = LocalFiles.Pills( "compare", ["换后¦After", "换前¦Before"], Before ? 1 : 0 ) == 1;
            if( before != Before ) Look( made.Target, before );
            ImGui.Spacing();
            if( Modern.Primary( FontAwesomeIcon.Save, "存为选项¦Save as option", Modern.Blue ) ) saveOption();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "放进模组，成为一个可选的款式（Ctrl+D）¦Put it into the mod as a variant (Ctrl+D)" );
            Modern.Flow( "换成别的¦Pick another", true );
            if( Modern.Secondary( FontAwesomeIcon.ExchangeAlt, "换成别的¦Pick another" ) ) (PickingSource, Focus, Source) = (true, true, null);
            Modern.Flow( "撤销替换¦Undo it", true );
            if( Modern.Secondary( FontAwesomeIcon.Undo, "撤销替换¦Undo it" ) ) { Undo( made ); return; }
            if( made.Source is { } other && other.Key != made.Target.Key && MadeFor( other ) == null ) {
                var words = $"互换：把 {other.Name} 也换成 {made.Target.Name}¦Trade: {other.Name} becomes {made.Target.Name} too";
                if( Modern.Secondary( FontAwesomeIcon.Retweet, words, Working == null ) ) {
                    var target = made.Target;
                    Working = Task.Run( () => ModelSwap.Prepare( other, target ) );
                }
            }
        }, 0, Modern.Green );
        ImGui.Spacing();
        foreach( var note in made.Notes ) Note( note );
        if( made.Settings.Count > 0 ) Modern.Hint( FontAwesomeIcon.InfoCircle, "模组设置要等模组装进 Penumbra 才生效；“发送到游戏”和“在游戏里试”只送文件¦Table settings work once the mod is installed in Penumbra; sending to the game only sends files" );
        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.Plus, "再换一个¦Replace another" ) ) (Target, Source, PickingSource, Focus) = (null, null, false, true);
        Modern.Flow( "去打包¦Go to the pack", true );
        if( Modern.Secondary( FontAwesomeIcon.BoxOpen, "去打包¦Go to the pack" ) ) pack();
        ImGui.Spacing();
    }

    private void Undo( ModelSwap.Swap made ) {
        ModelSwap.Remove( made.Target );
        if( Target?.Key == made.Target.Key ) (PickingSource, Source) = (true, null);
        Look( made.Target );
        Toasts.Show( Gui.T( $"{made.Target.Name} 恢复原样了¦{made.Target.Name} is as it was" ) );
    }

    /// <summary>The other replacements made so far.</summary>
    private void Others() {
        var list = ModelSwap.Swaps.Where( s => s.Target.Key != Target?.Key || PickingSource && s.Target.Key != Target?.Key ).ToList();
        if( list.Count == 0 ) return;
        Gui.SeparatorText( $"已经替换的 {list.Count} 个¦{list.Count} replaced already" );
        foreach( var swap in list ) {
            ImGui.PushID( swap.Target.Key );
            var icons = 2 * ( ImGui.CalcTextSize( FontAwesomeIcon.Undo.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2 );
            var words = $"{swap.Target.Name}  →  {swap.SourceName}";
            if( ImGui.Selectable( words, false, 0, new Vector2( ImGui.GetContentRegionAvail().X - icons - 6 * S, ImGui.GetFrameHeight() ) ) ) Go( swap );
            if( ImGui.IsItemHovered() ) ImGui.SetTooltip( words );
            ImGui.SameLine();
            if( Modern.Icon( FontAwesomeIcon.Eye, "在预览里看¦Show in the preview", "see" ) ) Go( swap );
            ImGui.SameLine( 0, 0 );
            if( Modern.Icon( FontAwesomeIcon.Undo, "撤销这个替换¦Undo this one", "undo" ) ) Undo( swap );
            ImGui.PopID();
        }
    }

    private void Go( ModelSwap.Swap swap ) {
        (Kind, SourceKind, Target, Source, PickingSource, Status, Local, ListedFor) = (swap.Target.Kind, swap.Source?.Kind ?? swap.Target.Kind, swap.Target, null, false, "", swap.Source == null, "");
        Look( swap.Target );
    }
}
