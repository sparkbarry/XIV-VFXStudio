using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// From a motion file to a mod in three choices: the file, the emote or skill it takes the place of, and how. The work is
/// <see cref="MotionMod"/>'s, done beside the interface; what comes out also stands in for the game's files until taken back,
/// so the preview plays it.
/// </summary>
internal sealed class MotionWizard( nint owner, PreviewWindow preview ) {
    /// <summary>Closes what an editor has open for a path, so that the new file counts; says why when it cannot.</summary>
    public Func<string, string?> LetGo = _ => null;
    public const string Title = "导入动作¦Import motion###MotionWizard";
    private const string Wanted = "*.bvh;*.vmd;*.fbx";

    private enum From { Emote, Skill, File }

    /// <summary>A motion file as read, or being read.</summary>
    private sealed class Source {
        public required string Path;
        public required Task<BvhImport.Motion> Reading;
        public float Droop;
        public string? Error;
        public int Bones;
        public BvhImport.Motion? Motion => Reading.IsCompletedSuccessfully && Error == null ? Reading.Result : null;
        public string Kind => System.IO.Path.GetExtension( Path ).ToUpperInvariant().TrimStart( '.' );
        public bool Seen;
    }

    /// <summary>Files being made, and what to do with them then.</summary>
    private sealed record Job( Task<MotionMod.Result> Work, CancellationTokenSource Cancel, (Source File, MotionTargets.Target Target, MotionMod.Options Options) For, string? Output );

    public bool IsOpen;
    private Source? File;
    private From Kind;
    private string Query = "", GamePath = "", TargetError = "";
    private List<MotionTargets.Emote>? Emotes;
    private List<SkillCatalog.Skill>? Skills;
    private MotionTargets.Emote? Emote;
    private MotionTargets.Way? Way;
    private SkillCatalog.Skill? Skill;
    private MotionTargets.Target? Target;
    private List<string> Races = [];
    private bool MoveHips = true, PinFeet = true, SkipIntro = true;
    private string Race = "";
    private Job? Working;
    private float Progress;
    private (MotionMod.Result Made, (Source File, MotionTargets.Target Target, MotionMod.Options Options) For)? Last;
    private string? Written, Problem;
    private int Reveal; // frames left to scroll to what came of it (its card finds its height over the first ones)
    /// <summary>What this window has put in place of the game's files, by target.</summary>
    private readonly Dictionary<MotionTargets.Target, List<string>> Placed = [];
    /// <summary>What stood in for a path before the wizard's file did.</summary>
    private readonly Dictionary<string, (byte[] Data, string? Entry)> Earlier = [];

    private static float S => ImGuiHelpers.GlobalScale;

    public void Open( string? file = null ) {
        IsOpen = true;
        if( Gui.Modern ) Gui.ToFront( Title );
        if( file != null ) Read( file );
    }

    /// <summary>A motion file dropped on the program.</summary>
    public bool TakeDrop( string path ) {
        if( !MotionRetarget.Handles( path ) ) return false;
        Open( path );
        return true;
    }

    private void Read( string path ) {
        Problem = Written = null;
        var blender = BlenderPath.Chosen;
        File = new Source { Path = path, Droop = VmdImport.ArmDroop, Reading = Task.Run( () => System.IO.Path.GetExtension( path ).Equals( ".fbx", StringComparison.OrdinalIgnoreCase )
            ? FbxImport.Read( path, FbxImport.FindBlender( blender ) ?? throw new InvalidOperationException( "导入 FBX 要用到 Blender，请先选择 blender.exe¦An FBX is read by Blender: find blender.exe first" ) )
            : MotionRetarget.Read( path ) ) };
    }

    public void Draw() {
        Finish();
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 520, 900 ) * S, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            var foot = ImGui.GetFrameHeight() + 26 * S + ( Working != null || Problem != null ? ImGui.GetTextLineHeightWithSpacing() * ( Problem == null ? 1.4f : 2.6f ) : 0 );
            if( ImGui.BeginChild( "##steps", new Vector2( 0, -foot ) ) ) {
                Step( 1, "动作文件¦Motion file", File?.Motion != null );
                FileCard();
                Step( 2, "换掉哪个动作¦What it replaces", Target != null && Races.Count > 0 );
                TargetCard();
                Step( 3, "怎样导入¦How", true );
                OptionsCard();
                Outcome();
            }
            ImGui.EndChild();
            Footer();
        }
        ImGui.End();
    }

    // ===== Steps =====

    private static void Step( int number, string text, bool done ) {
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        var size = ImGui.GetTextLineHeight() * 1.3f;
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var colour = done ? Modern.Green : Modern.Blue;
        draw.AddCircleFilled( at + new Vector2( size / 2 ), size / 2, ImGui.GetColorU32( colour with { W = 0.28f } ) );
        var mark = done && number < 3 ? FontAwesomeIcon.Check.ToIconString() : $"{number}";
        draw.AddText( at + ( new Vector2( size ) - ImGui.CalcTextSize( mark ) ) / 2, ImGui.GetColorU32( new Vector4( 1, 1, 1, 0.95f ) ), mark );
        ImGui.Dummy( new Vector2( size ) );
        ImGui.SameLine();
        ImGui.SetCursorPosY( ImGui.GetCursorPosY() + ( size - ImGui.GetTextLineHeight() ) / 2 );
        Gui.TextUnformatted( text );
    }

    private void FileCard() => Modern.Card( "##file", () => {
        var reading = File is { Reading.IsCompleted: false };
        if( Modern.Secondary( reading ? FontAwesomeIcon.Spinner : FontAwesomeIcon.FolderOpen, File == null ? "选择动作文件…¦Choose a file…" : "换一个文件…¦Another file…", !reading ) && NativeDialogs.OpenFile( owner, "动作文件 (BVH, VMD, FBX)¦Motion (BVH, VMD, FBX)", Wanted ) is { Length: > 0 } path ) Read( path );
        if( File == null ) {
            Modern.Hint( "支持 BVH（动捕、Mixamo）、VMD（MMD）和 FBX（Mixamo 等，要装 Blender）。也可以把文件直接拖进来。¦BVH (mocap, Mixamo), VMD (MMD) and FBX (Mixamo and others; needs Blender). Dropping a file here works too." );
            return;
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Short( System.IO.Path.GetFileName( File.Path ) );
        if( reading ) { Modern.Hint( File.Kind == "FBX" ? "Blender 正在后台转换…¦Blender is turning it over…" : "正在读取…¦Reading…" ); return; }
        if( !File.Seen ) {
            File.Seen = true;
            if( File.Reading.IsFaulted ) File.Error = File.Reading.Exception!.InnerException?.Message ?? File.Reading.Exception.Message;
            else if( !MotionRetarget.Matches( File.Reading.Result ) ) File.Error = "这个文件里的骨骼名一个也认不出来。支持 Mixamo、Unity 人形和 MMD 的命名¦None of this file's bones are known. Mixamo, Unity humanoid and MMD names are";
            else File.Bones = BvhImport.Match( File.Reading.Result ).Count;
        }
        if( File.Motion is { } motion ) {
            var seconds = ( motion.Frames.Count - 1 ) * motion.FrameTime;
            Modern.Chip( File.Kind, Modern.Purple );
            Next( $"{seconds:0.0} 秒¦{seconds:0.0} s", Modern.Blue, FontAwesomeIcon.Clock );
            Next( $"{MathF.Round( seconds * 30 ) + 1:0} 帧¦{MathF.Round( seconds * 30 ) + 1:0} frames", Modern.Blue );
            Next( $"认出 {File.Bones} 根骨骼¦{File.Bones} bones known", File.Bones < 12 ? Modern.Amber : Modern.Green, FontAwesomeIcon.Bone );
            if( File.Kind == "VMD" ) {
                var droop = VmdImport.ArmDroop;
                ImGui.SetNextItemWidth( Math.Min( 150 * S, ImGui.GetContentRegionAvail().X * 0.4f ) );
                if( Gui.SliderFloat( "模型手臂下垂角度¦Model's arm droop", ref droop, 0, 60, "%.0f°" ) ) VmdImport.ArmDroop = droop;
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "MMD 标准模型的手臂比水平低约 37°。导入后手臂整体偏高或偏低，就调这里¦Standard MMD models hold their arms about 37° below level. If the arms come in too high or low, change this" );
                // Read again once the slider is let go
                if( !ImGui.IsAnyItemActive() && File.Droop != droop && Working == null ) Read( File.Path );
            }
        }
        if( File.Error != null ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, File.Error, Modern.Red );
        if( File.Kind == "FBX" ) {
            var blender = FbxImport.FindBlender( BlenderPath.Chosen );
            if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "选择 blender.exe…¦Find blender.exe…" ) && NativeDialogs.OpenFile( owner, "Blender", "blender.exe" ) is { Length: > 0 } chosen ) {
                BlenderPath.Chosen = chosen;
                if( File.Error != null ) Read( File.Path );
            }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Short( blender ?? Gui.T( "没有找到 Blender¦Blender not found" ), quiet: true );
        }
    } );

    private void TargetCard() => Modern.Card( "##target", () => {
        if( global::VfxEditor.Dalamud.DataManager == null && MotionTargets.Emotes.Count == 0 ) {
            Modern.Hint( FontAwesomeIcon.InfoCircle, "表情和技能要从游戏里读，但没有找到游戏目录。在 界面 > 设置游戏目录 里指定后重新启动。¦Emotes and skills are read from the game, and no game install was found. Set it in View > Game Folder and restart.", Modern.Amber );
            return;
        }
        foreach( var (kind, label) in new[] { (From.Emote, "表情¦Emote"), (From.Skill, "技能¦Skill"), (From.File, "指定文件¦A file") } ) {
            if( kind != From.Emote ) ImGui.SameLine();
            if( Gui.RadioButton( label, Kind == kind ) && Kind != kind ) { Kind = kind; Query = ""; Emotes = null; Skills = null; Retarget(); }
        }
        if( Kind == From.File ) {
            ImGui.SetNextItemWidth( -1 );
            if( Gui.InputTextWithHint( "##path", "chara/human/c0101/animation/a0001/bt_common/….pap", ref GamePath, 256 ) ) Retarget();
        }
        else {
            ImGui.SetNextItemWidth( -1 );
            var typed = Gui.InputTextWithHint( "##query", Kind == From.Emote ? "搜索表情名或命令¦Emote or its command" : "搜索技能名或职业¦Skill or job", ref Query, 64 );
            if( ImGui.BeginChild( "##list", new Vector2( 0, Math.Clamp( ImGui.GetWindowViewport().Size.Y * 0.2f, 130 * S, 260 * S ) ), ImGuiChildFlags.Borders ) ) {
                if( Kind == From.Emote ) {
                    if( typed || Emotes == null ) Emotes = [.. MotionTargets.Search( Query )];
                    foreach( var emote in Emotes ) {
                        if( Gui.Selectable( $"{emote.Name}##{emote.Id}", Emote == emote ) ) { Emote = emote; Way = emote.Ways[0]; Retarget(); }
                        Beside( emote.Command );
                    }
                    if( Emotes.Count == 0 ) Gui.TextDisabled( "没有找到¦Nothing found" );
                }
                else {
                    if( typed || Skills == null ) Skills = [.. SkillCatalog.Search( Query ).Take( 300 )];
                    foreach( var skill in Skills ) {
                        if( Gui.Selectable( $"{skill.Name}##{skill.Id}", Skill == skill ) ) { Skill = skill; Retarget(); }
                        Beside( skill.Pvp ? $"{skill.Job} PvP" : skill.Job );
                    }
                    if( Skills.Count == 0 ) Gui.TextDisabled( "没有找到¦Nothing found" );
                }
            }
            ImGui.EndChild();
        }
        if( Kind == From.Emote && Emote is { Ways.Count: > 1 } ways ) {
            ImGui.SetNextItemWidth( Math.Min( 200 * S, ImGui.GetContentRegionAvail().X * 0.6f ) );
            if( Gui.BeginCombo( "姿态¦Way", Way!.Label ) ) {
                foreach( var way in ways.Ways ) {
                    if( Gui.Selectable( $"{Gui.T( way.Label )}##{way.Key}", way == Way ) ) { Way = way; Retarget(); }
                    Beside( way.Key );
                }
                ImGui.EndCombo();
            }
        }
        if( TargetError.Length > 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, TargetError, Modern.Amber );
        else if( Target is { } target ) {
            Modern.Chip( target.Name, Modern.Green, FontAwesomeIcon.Check );
            Next( $"{Races.Count} 个种族有自己的动作¦{Races.Count} races have their own", Modern.Blue );
            if( target.Loops ) Next( "循环播放¦Loops", Modern.Purple, FontAwesomeIcon.Redo );
            if( ImGui.IsItemHovered() || ImGui.IsMouseHoveringRect( ImGui.GetItemRectMin(), ImGui.GetItemRectMax() ) ) Gui.SetTooltip( target.Timeline ?? target.File! );
        }
    } );

    /// <summary>The target as chosen now, and which races have a file of their own for it.</summary>
    private void Retarget() {
        (Target, Races, TargetError) = (null, [], "");
        try {
            Target = Kind switch {
                From.Emote => Emote == null || Way == null ? null : MotionTargets.Of( Emote, Way ),
                From.Skill => Skill == null ? null : MotionTargets.Of( Skill ),
                _ => GamePath.Trim().Length == 0 ? null : MotionTargets.OfFile( GamePath ),
            };
            if( Target == null ) return;
            Races = [.. MotionTargets.Files( Target, MotionMod.Game.Installed.Exists ).Select( f => f.Race )];
            if( Races.Count == 0 ) TargetError = Kind == From.File ? "游戏里没有这个文件¦The game has no such file" : "它播放的是公用动作，没有自己的文件可以换。请换一个¦It plays shared animations and has no file of its own to replace. Choose another";
            if( Race.Length > 0 && !Races.Contains( Race ) ) Race = "";
        }
        catch( Exception e ) { TargetError = e.Message; }
    }

    private void OptionsCard() => Modern.Card( "##options", () => {
        var upper = Target?.UpperBody == true;
        if( upper ) Modern.Hint( "这个姿态只动上半身，腿和腰保持原样。¦This way moves the upper body only; legs and hips stay as they are." );
        ImGui.BeginDisabled( upper );
        Gui.Checkbox( "自动钉脚¦Pin the feet", ref PinFeet );
        Tip( "踩在地上还在滑的脚会固定住，腿够不着时腰稍微降低。原地走、原地转身这类本来就该滑的动作，请关掉¦Planted feet that slide are held still; the hips come down a little where a leg cannot reach. Turn it off for motions meant to slide, such as walking on the spot" );
        Gui.Checkbox( "身体跟着移动¦Move the body", ref MoveHips );
        Tip( "关掉后身体留在原地，也不会蹲下或跳起¦Off, the body stays on the spot, and does not crouch or jump either" );
        ImGui.EndDisabled();
        if( Target?.Intro != null ) {
            Gui.Checkbox( "跳过原来的开头¦Skip the old start", ref SkipIntro );
            Tip( "这个表情播放前有一段自己的开头。打开后直接进入新动作¦This emote has a start of its own, played first. On, it goes straight into the new motion" );
        }
        ImGui.SetNextItemWidth( Math.Min( 200 * S, ImGui.GetContentRegionAvail().X * 0.6f ) );
        if( Gui.BeginCombo( "种族¦Races", Race.Length == 0 ? "全部（推荐）¦All (recommended)" : CharacterPanel.RaceName( Race ) ) ) {
            if( Gui.Selectable( "全部（推荐）¦All (recommended)", Race.Length == 0 ) ) Race = "";
            foreach( var race in Races ) if( Gui.Selectable( $"{Gui.T( CharacterPanel.RaceName( race ) )}##{race}", Race == race ) ) Race = race;
            ImGui.EndCombo();
        }
        Tip( "每个种族都按自己的体型单独换算。没有自己文件的种族，游戏会借用相近种族的¦The motion is worked out on each race's own build. The game lends races without a file a relative's" );
    } );

    // ===== What came of it =====

    private void Outcome() {
        if( Last is not { } last ) return;
        var made = last.Made;
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        Modern.Card( "##outcome", () => {
            var stale = Current is not { } now || now != last.For;
            Gui.TextUnformatted( $"{System.IO.Path.GetFileNameWithoutExtension( last.For.File.Path )} → {last.For.Target.Name}" );
            if( stale ) { ImGui.SameLine(); Modern.Chip( "选项已改，还没重做¦Changed since", Modern.Amber ); }
            Modern.Chip( $"{made.Seconds:0.0} 秒¦{made.Seconds:0.0} s", Modern.Blue, FontAwesomeIcon.Clock );
            Next( $"{made.Races.Count} 个种族¦{made.Races.Count} races", Modern.Blue );
            // Every race's feet slide in much the same places: the numbers of the one with the most
            int pinned = made.Races.Max( r => r.Slides - r.Left ), left = made.Races.Max( r => r.Left ), under = made.Races.Max( r => r.Under );
            if( pinned > 0 ) Next( $"钉住 {pinned} 处滑步¦{pinned} slides pinned", Modern.Green, FontAwesomeIcon.Thumbtack );
            if( left > 0 ) Next( $"还有 {left} 处滑步¦{left} still slide", Modern.Amber );
            if( under > 0 ) Next( $"{under} 处脚穿地¦{under} times a foot is underground", Modern.Amber );
            if( left + under > 0 ) Modern.Hint( "可以先预览看看；要细修，在“动作”面板里导入同一个文件，手动调整后烘焙。¦Look at the preview first; to fix it by hand, import the same file in the Pose panel, adjust and bake." );
            foreach( var note in made.Notes ) Modern.Hint( FontAwesomeIcon.InfoCircle, note, Modern.Amber );
            if( Written != null ) {
                Modern.Hint( FontAwesomeIcon.CheckCircle, $"已生成 {System.IO.Path.GetFileName( Written )}，在 Penumbra 里导入就能用¦Made {System.IO.Path.GetFileName( Written )}: import it in Penumbra", Modern.Green );
                if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "打开所在文件夹¦Show in folder" ) ) System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "explorer.exe", $"/select,\"{Written}\"" ) );
                Modern.Flow( "撤掉预览¦Take back", true );
            }
            if( Placed.TryGetValue( last.For.Target, out var files ) ) {
                if( Modern.Secondary( FontAwesomeIcon.Undo, "撤掉预览¦Take back" ) ) {
                    TakeBack( last.For.Target );
                    Show( last.For.Target, made );
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"新动作的 {files.Count} 个文件现在顶替着游戏原来的：预览会播放它们，顶栏的“导出”也会带上。撤掉后恢复原样，已生成的 .pmp 不受影响¦The {files.Count} new files stand in for the game's: the preview plays them and Export in the top bar includes them. This puts the originals back; a .pmp already made is not touched" );
            }
        }, edge: Modern.Green with { W = 0.45f } );
        if( Reveal > 0 ) { Reveal--; ImGui.SetScrollHereY( 1 ); }
    }

    private void Footer() {
        if( Problem != null ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, Problem, Modern.Red );
        if( Working is { } job ) {
            ImGui.ProgressBar( Progress, new Vector2( -1, 4 * S ), "" );
            Modern.Primary( FontAwesomeIcon.Spinner, "正在换算…¦Working…", Modern.Blue, false );
            ImGui.SameLine();
            if( Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) ) job.Cancel.Cancel();
            return;
        }
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        var ready = Current != null;
        if( Modern.Primary( FontAwesomeIcon.BoxOpen, "生成模组…¦Make the mod…", Modern.Blue, ready ) && Current is { } now
            && NativeDialogs.SaveFile( owner, "Penumbra 模组¦Penumbra mod", "pmp", FileName( $"{System.IO.Path.GetFileNameWithoutExtension( now.File.Path )} - {now.Target.Name}" ) + ".pmp" ) is { Length: > 0 } output ) Start( now, output );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( ready ? "换算动作、钉脚，然后存成 Penumbra 能直接导入的 .pmp¦Works out the motion, pins the feet and saves a .pmp for Penumbra" : "先选动作文件和要换掉的动作¦Choose the motion file and what it replaces first" );
        ImGui.SameLine();
        if( Modern.Secondary( FontAwesomeIcon.Play, "先看预览¦Preview", ready ) && Current is { } look ) Start( look, null );
    }

    // ===== Making it =====

    /// <summary>Everything chosen, when it is enough to go on.</summary>
    private (Source File, MotionTargets.Target Target, MotionMod.Options Options)? Current =>
        File is { Motion: not null } file && Target is { } target && Races.Count > 0 ? (file, target, new( MoveHips, PinFeet, SkipIntro, Race )) : null;

    private void Start( (Source File, MotionTargets.Target Target, MotionMod.Options Options) wanted, string? output ) {
        (Problem, Written, Progress) = (null, null, 0);
        var cancel = new CancellationTokenSource();
        var motion = wanted.File.Motion!;
        // Made already with the same choices: only written, or shown
        var work = Last is { } last && last.For == wanted ? Task.FromResult( last.Made ) : Task.Run( () => MotionMod.Make( motion, wanted.Target, wanted.Options, progress: p => Progress = p, cancel: cancel.Token ) );
        Working = new Job( work, cancel, wanted, output );
    }

    /// <summary>Once the files are worked out: in place of the game's, played, and written when asked.</summary>
    private void Finish() {
        if( Working is not { Work.IsCompleted: true } job ) return;
        Working = null;
        if( job.Cancel.IsCancellationRequested ) return;
        if( job.Work.IsFaulted ) { Problem = job.Work.Exception!.InnerException?.Message ?? job.Work.Exception.Message; return; }
        var made = job.Work.Result;
        (Last, Reveal) = ((made, job.For), 4);
        try {
            foreach( var path in made.Files.Keys ) if( LetGo( path ) is { } why ) { Problem = why; return; }
            TakeBack( job.For.Target );
            foreach( var (path, data) in made.Files ) {
                if( !Placed.Values.Any( p => p.Contains( path ) ) && SkillReplace.Loose.TryGetValue( path.ToLowerInvariant(), out var before ) ) Earlier[path] = (before, SkillReplace.Entries.GetValueOrDefault( path.ToLowerInvariant() ));
                SkillReplace.Put( path, data );
            }
            Placed[job.For.Target] = [.. made.Files.Keys];
            Show( job.For.Target, made );
            if( job.Output == null ) return;
            // Asked about writing over it already, by the dialog
            var name = $"{System.IO.Path.GetFileNameWithoutExtension( job.For.File.Path )} → {job.For.Target.Name}";
            var written = MotionMod.Export( made, job.Output, new ModExport.Info( name, Description: $"{System.IO.Path.GetFileName( job.For.File.Path )} → {job.For.Target.Timeline ?? job.For.Target.File}" ), overwrite: true );
            if( written.Ok ) Written = written.Output;
            else Problem = $"检查没有通过，没有生成¦The checks failed, nothing was written: {written.Issues.First( i => i.Error ).Message}";
        }
        catch( Exception e ) { Problem = e.Message; }
    }

    private void TakeBack( MotionTargets.Target target ) {
        if( !Placed.Remove( target, out var files ) ) return;
        foreach( var file in files.Where( f => !Placed.Values.Any( p => p.Contains( f ) ) ) ) {
            if( Earlier.Remove( file, out var before ) ) SkillReplace.Put( file, before.Data, before.Entry );
            else SkillReplace.Take( file.ToLowerInvariant() );
        }
    }

    /// <summary>Plays the target in the preview, as it is now.</summary>
    private void Show( MotionTargets.Target target, MotionMod.Result made ) {
        if( target.Timeline != null ) { preview.PlaySkill( target.Timeline ); return; }
        // A file by itself: the preview character's own, or the first race's
        var fit = made.Races.FirstOrDefault( r => r.Race == CharacterSetup.Current.Race ) ?? made.Races[0];
        var data = Placed.ContainsKey( target ) ? made.Files[fit.Path] : MotionMod.Game.Installed.Read( fit.Path );
        if( data != null ) preview.PlayClip( data, new PapEdit( data ).IndexOf( fit.Clip ), fit.Path );
    }

    // ===== Small things =====

    private static string FileName( string name ) => string.Concat( name.Split( System.IO.Path.GetInvalidFileNameChars() ) );

    /// <summary>A pill on the same line, or the next when there is no room.</summary>
    private static void Next( string text, Vector4 colour, FontAwesomeIcon? icon = null ) {
        Modern.Flow( ImGui.CalcTextSize( ( icon is { } i ? i.ToIconString() + " " : "" ) + Gui.T( text ) ).X + 14 * S );
        Modern.Chip( text, colour, icon );
    }

    /// <summary>Quiet words at the end of a list's line, when they fit beside its name.</summary>
    private static void Beside( string text ) {
        if( string.IsNullOrEmpty( text ) ) return;
        ImGui.SameLine();
        var width = ImGui.CalcTextSize( text ).X;
        var room = ImGui.GetContentRegionAvail().X;
        if( width <= room ) ImGui.SetCursorPosX( ImGui.GetCursorPosX() + room - width );
        Gui.TextDisabled( text );
    }

    /// <summary>Words on one line, shortened to what fits; all of them under the mouse.</summary>
    private static void Short( string text, bool quiet = false ) {
        var room = ImGui.GetContentRegionAvail().X;
        var shown = text;
        while( shown.Length > 4 && ImGui.CalcTextSize( shown ).X > room ) shown = shown.TrimEnd( '…' )[..^2] + "…";
        if( quiet ) ImGui.TextDisabled( shown.Replace( "%", "%%" ) ); else ImGui.TextUnformatted( shown );
        if( shown != text && ImGui.IsItemHovered() ) ImGui.SetTooltip( text.Replace( "%", "%%" ) );
    }

    private static void Tip( string text ) { if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( text ); }
}
