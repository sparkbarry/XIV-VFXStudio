using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.PapFormat;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Whose skeleton is posed: the button over the bone panel says it, and its list has the races, the skeleton mods and
/// local files. A choice changes the preview only; when the open animation is for another race a line under the button
/// says so and offers both ways out: the file's skeleton for the preview, or the animation fitted to this one.
/// </summary>
internal sealed partial class PoseWindow {
    private string SkeletonQuery = "";
    private string SkeletonError = "";
    private List<(string Mod, int? Bones)>? SkeletonMods; // read when the list opens
    /// <summary>The file and race whose difference was looked at and left.</summary>
    private (PapFile? File, string Key) MismatchSeen;

    /// <summary>The group in front in the list: people first, then <see cref="Posables.Groups"/>.</summary>
    private int SkeletonGroup;
    private Task<List<ModelSwap.Thing>[]>? Things;
    private (List<ModelSwap.Thing>? In, string Query, ModelSwap.Thing[] Found) ThingsFor = (null, "", []);
    private ModelSwap.Thing? Shown;

    /// <summary>Whose bones are in the preview: a race's code, or a creature's.</summary>
    private string PosedCode => preview.StandingCreature?.Code ?? CharacterSetup.Current.Race;

    private static string SkeletonName( CharacterSetup setup ) =>
        setup.UsesSkeletonFile ? Path.GetFileName( setup.SkeletonFile ) : setup.UsedSkeletonMod is { } mod ? Path.GetFileNameWithoutExtension( mod ) : Gui.T( "原版骨架¦the game's skeleton" );

    private void SkeletonRow( float width ) {
        var s = ImGuiHelpers.GlobalScale;
        var setup = CharacterSetup.Current;
        var name = preview.StandingCreature is { } creature ? CreatureName( creature.Code ) : $"{Gui.T( CharacterPanel.RaceName( setup.Race ) )} · {SkeletonName( setup )}";
        if( ImGui.Button( $"{FontAwesomeIcon.Bone.ToIconString()}  {Fit( name, width - 50 * s )} {FontAwesomeIcon.CaretDown.ToIconString()}###skeleton", new Vector2( width, 0 ) ) ) {
            (SkeletonQuery, SkeletonError, SkeletonMods) = ("", "", null);
            if( preview.StandingCreature == null ) SkeletonGroup = 0;
            ImGui.OpenPopup( "##skeletons" );
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{name}\n{Gui.T( "换成别的种族、模组或本地文件的骨架；只换预览，姿势和关键帧都留着¦Another race's, a mod's or a local file's skeleton. Only the preview changes; the pose and its keys stay" )}" );
        var at = ImGui.GetItemRectMin();
        ImGui.SetNextWindowPos( new Vector2( at.X, ImGui.GetItemRectMax().Y + 2 * s ), ImGuiCond.Appearing );
        ImGui.SetNextWindowSize( new Vector2( Math.Max( 380 * s, width ), 0 ) );
        if( ImGui.BeginPopup( "##skeletons" ) ) {
            SkeletonGroups();
            if( SkeletonGroup == 0 ) SkeletonList( setup );
            else ThingList( SkeletonGroup - 1 );
            ImGui.EndPopup();
        }
        if( CharacterSetup.SkeletonProblem is { } problem ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, $"骨架没换成，现在用的是原版：{problem.Split( '¦' )[0]}¦The skeleton could not be used, the game's is shown: {problem.Split( '¦' )[^1]}", Modern.Amber );
        Mismatch( setup );
    }

    // ===== The list =====

    private void SkeletonList( CharacterSetup setup ) {
        var s = ImGuiHelpers.GlobalScale;
        if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##skeletonquery", $"{FontAwesomeIcon.Search.ToIconString()}  {Gui.T( "搜索种族：猫魅、lala、c0801…¦Search races: miqo'te, lala, c0801…" )}", ref SkeletonQuery, 64 );
        var races = CharacterPanel.Races.Where( r => $"{r.Name} {r.Code}".Contains( SkeletonQuery.Trim(), StringComparison.OrdinalIgnoreCase ) ).ToArray();
        if( SkeletonQuery.Length > 0 && races.Length > 0 && ImGui.IsKeyPressed( ImGuiKey.Enter ) ) UseSkeleton( () => setup.Race = races[0].Code );

        Gui.SeparatorText( "种族¦Races" );
        // Men on the left, women on the right, as the list is ordered; found ones one after another
        if( ImGui.BeginTable( "##races", 2, ImGuiTableFlags.SizingStretchSame ) ) {
            foreach( var (code, name) in races ) {
                ImGui.TableNextColumn();
                if( ImGui.Selectable( $"{Gui.T( name )}##{code}", code == setup.Race && preview.StandingCreature == null ) ) UseSkeleton( () => setup.Race = code );
                if( ImGui.IsItemHovered() ) ImGui.SetTooltip( code );
            }
            ImGui.EndTable();
        }
        if( races.Length == 0 ) Gui.TextDisabled( "没有这样的种族¦No such race" );

        Gui.SeparatorText( "这个种族用谁的骨骼¦Whose bones this race has" );
        var used = setup.UsedSkeletonMod;
        if( Gui.Selectable( "原版骨架¦The game's skeleton", used == null && !setup.UsesSkeletonFile ) ) UseSkeleton( setup.UseGameSkeleton );
        SkeletonMods ??= CharacterSetup.SkeletonMods( setup.Race );
        foreach( var (mod, bones) in SkeletonMods ) {
            var note = bones is { } more ? $"多 {more} 根骨骼¦{more} more bones" : "没有这个种族的¦none for this race";
            if( Choice( Path.GetFileNameWithoutExtension( mod ), note, mod == used, bones != null ) ) UseSkeleton( () => setup.UseSkeletonMod( mod ) );
            if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) ImGui.SetTooltip( mod );
        }
        foreach( var file in setup.SkeletonFiles.ToArray() ) {
            var there = File.Exists( file );
            if( Choice( Path.GetFileName( file ), there ? "本地文件¦local file" : "文件不在了¦the file is gone", setup.UsesSkeletonFile && setup.SkeletonFile == file, there ) ) UseSkeleton( () => setup.UseSkeletonFile( file ) );
            if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) ImGui.SetTooltip( file );
        }
        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.FileArchive, "骨架模组（IVCS…）…¦A skeleton mod (IVCS…)…" ) && NativeDialogs.OpenFile( owner, "带骨架的 Penumbra 模组¦Penumbra mod with a skeleton", "*.pmp" ) is { Length: > 0 } picked ) UseSkeleton( () => setup.UseSkeletonMod( picked ) );
        Modern.Flow( "打开 .sklb…¦Open a .sklb…", small: true );
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "打开 .sklb…¦Open a .sklb…" ) && NativeDialogs.OpenFile( owner, "骨架¦Skeleton", "*.sklb" ) is { Length: > 0 } sklb ) UseSkeleton( () => setup.UseSkeletonFile( sklb ) );
        if( SkeletonError.Length > 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, SkeletonError, Modern.Red );
        ImGui.Separator();
        if( ImGui.Selectable( $"{FontAwesomeIcon.UserCog.ToIconString()}  {Gui.T( "外观、装备和其他角色设置…¦Looks, gear and the character's other settings…" )}" ) ) CharacterMenu();
    }

    /// <summary>A line of the list with a quieter word at its right.</summary>
    private static bool Choice( string name, string note, bool on, bool enabled ) {
        var s = ImGuiHelpers.GlobalScale;
        var words = Gui.T( note );
        var room = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize( words ).X - 14 * s;
        var hit = ImGui.Selectable( $"{Fit( name, room )}###{name}{note}", on, enabled ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled );
        ImGui.GetWindowDrawList().AddText( new Vector2( ImGui.GetItemRectMax().X - ImGui.CalcTextSize( words ).X - 4 * s, ImGui.GetItemRectMin().Y + ImGui.GetStyle().ItemSpacing.Y / 2 ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), words );
        return hit;
    }

    private void UseSkeleton( Action choose ) {
        try {
            choose(); // refused, everything stays
            CharacterSetup.Set( CharacterSetup.Current );
            if( preview.StandingCreature != null ) preview.ShowOwn( OpenAnimation is { } pap && Creature.IsHuman( PapMotionPanel.For( pap ) ) ? pap : null );
            ImGui.CloseCurrentPopup();
        }
        catch( Exception e ) { SkeletonError = e.Message; }
    }

    // ===== What is not a person =====

    private string CreatureName( string code ) => Shown?.Code == code ? $"{Shown.Name} · {code}"
        : ( Things is { IsCompletedSuccessfully: true } ? Things.Result.SelectMany( g => g ).FirstOrDefault( t => t.Code == code ) : null ) is { } thing ? $"{thing.Name} · {code}" : code;

    private void SkeletonGroups() {
        var s = ImGuiHelpers.GlobalScale;
        Things ??= Task.Run( Posables.All ); // the names, before they are asked for
        var width = ( ImGui.GetContentRegionAvail().X - 3 * s * Posables.Groups.Length ) / ( Posables.Groups.Length + 1 );
        if( Segment( "人物¦People", SkeletonGroup == 0, width ) ) (SkeletonGroup, SkeletonQuery) = (0, "");
        for( var i = 0; i < Posables.Groups.Length; i++ ) {
            ImGui.SameLine( 0, 3 * s );
            if( Segment( Posables.Groups[i].Name, SkeletonGroup == i + 1, width ) ) (SkeletonGroup, SkeletonQuery, SkeletonError) = (i + 1, "", "");
        }
    }

    private unsafe void ThingList( int group ) {
        var s = ImGuiHelpers.GlobalScale;
        Things ??= Task.Run( Posables.All );
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##thingquery", $"{FontAwesomeIcon.Search.ToIconString()}  {Gui.T( "搜索名字或编号，例如 m0001¦Search by name or number, such as m0001" )}", ref SkeletonQuery, 64 );
        if( !Things.IsCompleted ) { Gui.TextDisabled( "正在读取列表…¦Reading the list…" ); return; }
        if( Things.IsFaulted ) {
            Modern.Hint( FontAwesomeIcon.ExclamationTriangle, Things.Exception!.GetBaseException().Message, Modern.Red );
            if( Gui.SmallButton( "重试¦Try again" ) ) Things = null;
            return;
        }
        var things = Things.Result[group];
        if( things.Count == 0 ) { Modern.Hint( "没有可选的：这一类要从游戏文件里读，请先设置游戏目录¦Nothing to choose: these are read from the game's files, so set the game folder first" ); return; }
        if( ThingsFor.In != things || ThingsFor.Query != SkeletonQuery ) ThingsFor = (things, SkeletonQuery, Posables.Find( things, SkeletonQuery ));
        ImGui.BeginChild( "##things", new Vector2( 0, 330 * s ), ImGuiChildFlags.Borders );
        var clipper = new ImGuiListClipper();
        clipper.Begin( ThingsFor.Found.Length );
        while( clipper.Step() ) for( var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++ ) {
                var thing = ThingsFor.Found[i];
                ImGui.PushID( i );
                if( Choice( thing.Name, $"{thing.Code}¦{thing.Code}", preview.StandingCreature?.Code == thing.Code && Shown?.Body == thing.Body, true ) ) {
                    SkeletonError = preview.ShowCreature( thing );
                    if( SkeletonError.Length == 0 ) {
                        Shown = thing;
                        ImGui.CloseCurrentPopup();
                    }
                }
                ImGui.PopID();
            }
        clipper.End();
        if( ThingsFor.Found.Length == 0 ) Gui.TextDisabled( "没有找到¦Nothing found" );
        ImGui.EndChild();
        if( SkeletonError.Length > 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, SkeletonError, Modern.Red );
        if( Posables.Groups[group].Kinds.Contains( "weapon" ) ) Modern.Hint( "只列出自己有骨骼的武器¦Only weapons with bones of their own" );
    }

    // ===== The open animation is for another =====

    private static PapFile? OpenAnimation => Plugin.PapManager?.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null )?.File;

    private void Mismatch( CharacterSetup setup ) {
        if( OpenAnimation is not { } pap ) return;
        var (theirs, ours) = (PapMotionPanel.For( pap ), PosedCode);
        if( theirs == ours || MismatchSeen == (pap, theirs + ours) ) return;
        var s = ImGuiHelpers.GlobalScale;
        var (whose, shown) = (NameOf( theirs ).Split( '¦' ), NameOf( ours ).Split( '¦' ));
        var people = Creature.IsHuman( theirs ) && Creature.IsHuman( ours );
        Modern.Card( "##mismatch", () => {
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
            Gui.TextWrapped( $"打开的动作是给{whose[0]}的，只换了预览，文件没变¦The open animation is for {whose[^1]}; only the preview changed, not the file" );
            ImGui.PopStyleColor();
            if( Gui.SmallButton( "换成文件用的骨架¦Use the file's skeleton" ) ) {
                if( people ) UseSkeleton( () => setup.Race = theirs );
                else {
                    if( Creature.IsHuman( theirs ) ) { setup.Race = theirs; CharacterSetup.Set( setup ); }
                    preview.ShowOwn( pap );
                }
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"预览换回{whose[0]}¦The preview goes back to {whose[^1]}" );
            if( people ) {
                Modern.Flow( ImGui.CalcTextSize( Gui.T( "把动作改给它用¦Fit the animation" ) ).X + 10 * s );
                if( Gui.SmallButton( "把动作改给它用¦Fit the animation" ) ) {
                    var (done, note) = PapMotionPanel.Fit( pap, int.Parse( setup.Race.AsSpan( 1 ) ) );
                    Say( note, !done );
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"把这个文件里的每个动作改成{shown[0]}的骨骼比例，可以撤销¦Fits every animation of the file to the proportions of {shown[^1]}; can be undone" );
            }
            Modern.Flow( ImGui.CalcTextSize( Gui.T( "就这样¦Leave it" ) ).X + 10 * s );
            if( Gui.SmallButton( "就这样¦Leave it" ) ) MismatchSeen = (pap, theirs + ours);
        }, edge: Modern.Amber );
    }

    private string NameOf( string code ) => Creature.IsHuman( code ) ? CharacterPanel.RaceName( code ) : CreatureName( code );

    // ===== Bones only one of them has =====

    private (string Key, HashSet<string> Bones) ExtraFor = ("", []);

    /// <summary>Bones the mod's or the file's skeleton adds to the game's.</summary>
    private HashSet<string> ExtraBones {
        get {
            var setup = CharacterSetup.Current;
            if( ExtraFor.Key == setup.SkeletonKey ) return ExtraFor.Bones;
            var bones = new HashSet<string>();
            if( setup.UsesSkeletonFile || setup.UsedSkeletonMod != null )
                try { if( CharacterSetup.LoadSkeleton( setup.Race ) is { } own ) bones = CharacterSetup.Beyond( own, CharacterSetup.LoadSkeleton( setup.Race, vanilla: true ) ); }
                catch( Exception e ) { global::VfxEditor.Dalamud.Error( e, "Skeleton" ); }
            return ( ExtraFor = (setup.SkeletonKey, bones) ).Bones;
        }
    }

    /// <summary>Whether a bone with keys is not in this skeleton: its keys wait for one that has it.</summary>
    internal bool Lacks( string bone ) => !PoseIk.IsChain( bone ) && Skeleton is { } skeleton && skeleton.IndexOf( bone ) < 0;

    private void WaitingBones() {
        var waiting = PoseLayer.AllBones.Where( Lacks ).Distinct().ToList();
        if( waiting.Count == 0 ) return;
        Gui.TextDisabled( $"{waiting.Count} 根改过的骨骼这个骨架没有¦{waiting.Count} posed bones are not in this skeleton" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{Gui.T( "关键帧先留着，换回有它们的骨架就还在；现在写进动作时不包括它们：¦Their keys are kept for a skeleton that has them; written into the animation now, they are left out:" )}\n{string.Join( "\n", waiting.Take( 20 ).Select( BoneNames.Full ) )}{( waiting.Count > 20 ? "\n…" : "" )}" );
    }
}
