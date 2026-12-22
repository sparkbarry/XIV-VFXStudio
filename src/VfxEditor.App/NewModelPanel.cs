using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Puts a model from Blender in place of a piece of gear: whose body it is for, its materials and their pictures, bones the game does not
/// know, and what is wrong with the file. It draws into whatever window calls it and knows nothing of that one, so it can sit anywhere.
/// </summary>
/// <param name="place">Puts the finished swap in place; the second says that it is one from before whose file was saved again.</param>
internal sealed unsafe class NewModelPanel( nint owner, Action<ModelSwap.Swap, bool> place ) {
    private GearImport? Import;
    private Task? Reading;
    private Task<ModelSwap.Swap>? Making;
    private bool Quiet; // made again by itself, with nothing to show unless it fails
    private string Status = "", Find = "";
    private DateTime SeenAt;
    private List<string> Waiting = [];
    private List<ModelBuild.Problem> Problems = [];
    private (GearImport.Material Material, string Role)? Over;
    private readonly LocalFiles.Thumbs Small = new();

    private static float S => ImGuiHelpers.GlobalScale;

    public bool IsOpen => Import != null && !Quiet;
    public ModelSwap.Thing? For => Import?.Target;
    public string Model => Import?.File ?? "";
    public bool Working => Reading != null || Making != null;

    // ===== What the window around it calls =====

    /// <summary>A new file, with pictures and materials that came with it.</summary>
    public void Start( ModelSwap.Thing thing, string file, List<string> with ) {
        Close();
        try { Import = new( thing, file ) { Blender = BlenderPath.Chosen }; }
        catch( ArgumentException e ) { Toasts.Show( Gui.T( e.Message ) ); return; }
        Waiting = with;
        Read();
    }

    /// <summary>The settings of one that is in place.</summary>
    public void Edit( ModelSwap.Swap swap ) {
        Close();
        Import = GearImport.Of( swap );
        Import.Blender = BlenderPath.Chosen;
        Read();
    }

    /// <summary>Makes one again whose file was saved in Blender. When that does not work any more the settings open and say why.</summary>
    public void Again( ModelSwap.Swap swap ) {
        Close();
        Import = GearImport.Of( swap );
        Import.Blender = BlenderPath.Chosen;
        Quiet = true;
        Make();
    }

    /// <summary>Files dropped on it: on a picture's place, or by their names.</summary>
    public void Take( List<string> files ) {
        if( Import is not { } import ) return;
        if( files.Find( GearImport.Is ) is { } model ) {
            Start( import.Target, model, [.. files.Where( f => f != model && !GearImport.Is( f ) )] );
            return;
        }
        if( Working ) { Waiting.AddRange( files ); return; }
        Status = "";
        if( files is [var one] && TexImport.Is( one ) && Over is var (material, role) ) import.Give( material, role, one );
        else if( import.Take( files ) is { Count: > 0 } left ) {
            var names = string.Join( ", ", left.Take( 4 ).Select( Path.GetFileName ) ) + ( left.Count > 4 ? $" … ({left.Count})" : "" );
            Status = $"看不出这些用在哪里：{names}。把图片直接拖到要换的格子上，或把文件名改成“材质名_n.png”这样¦Not clear where these go: {names}. Drop a picture on the place it is for, or name it like \"material_n.png\"";
        }
        Problems = import.Problems();
    }

    public void Close() {
        // What still runs is left to end by itself; its result goes nowhere
        if( Import is { } import ) {
            if( ( Reading ?? Making ) is { } busy ) busy.ContinueWith( _ => import.Clean() );
            else import.Clean();
        }
        (Import, Reading, Making, Quiet, Status, Find, Waiting, Problems, Over) = (null, null, null, false, "", "", [], [], null);
        Small.Clear();
    }

    /// <summary>To be called every frame, drawn or not: puts in place what has become ready.</summary>
    public void Finish() {
        if( Reading is { IsCompleted: true } read ) {
            Reading = null;
            if( read.IsFaulted ) { Status = read.Exception!.InnerException!.Message; Dalamud.Error( read.Exception.InnerException, "New model" ); }
            Problems = Import!.Problems();
            if( Waiting.Count > 0 && Import.Result != null ) { var files = Waiting; Waiting = []; Take( files ); }
        }
        // Saved again in Blender while its settings are open
        if( !Working && !Quiet && Import is { } open && ModelSwap.TimeOf( open.File ) is var now && now != default && now != SeenAt && DateTime.UtcNow - now > TimeSpan.FromSeconds( 0.7 ) ) Read();
        if( Making is not { IsCompleted: true } made ) return;
        Making = null;
        if( made.IsCompletedSuccessfully ) {
            var (swap, again) = (made.Result, Quiet);
            Close();
            place( swap, again );
            return;
        }
        var why = made.Exception!.InnerException!;
        (Quiet, Problems) = (false, Import!.Problems());
        Status = why.Message == Import.Error ? "" : why is ArgumentException ? why.Message : $"没有做成：{why.Message}¦It did not work: {why.Message}";
        if( why is not ArgumentException ) Dalamud.Error( why, "New model" );
    }

    private void Read() {
        if( Import is not { } import ) return;
        (Status, SeenAt) = ("", ModelSwap.TimeOf( import.File ));
        Reading = Task.Run( import.Read );
    }

    private void Make() {
        if( Import is not { } import ) return;
        Status = "";
        Making = Task.Run( import.Make );
    }

    // ===== Drawing =====

    public void Draw() {
        if( Import is not { } import ) return;
        var foot = ImGui.GetFrameHeight() + 22 * S;
        if( ImGui.BeginChild( "##newmodel", new Vector2( 0, Math.Max( 200 * S, ImGui.GetContentRegionAvail().Y - foot ) ) ) ) {
            if( !Working ) Over = null;
            Head( import );
            if( Reading != null ) Modern.Hint( FontAwesomeIcon.HourglassHalf, import.Result == null && ModelFbx.Is( import.File ) ? "正在用 Blender 转换 FBX…¦Blender is turning the FBX over…" : "正在读取模型…¦Reading the model…" );
            else {
                if( Making != null ) ImGui.BeginDisabled();
                Troubles( import );
                MaterialRows( import );
                BoneRows( import );
                foreach( var p in Problems.Where( p => p.Minor ) ) Trouble( FontAwesomeIcon.InfoCircle, p.What, p.Fix, Modern.Blue );
                if( Making != null ) ImGui.EndDisabled();
            }
        }
        ImGui.EndChild();
        ImGui.Spacing();
        var ready = !Working && import.Ready;
        if( Modern.Primary( FontAwesomeIcon.Check, Making != null ? "正在生成…¦Making it…" : "换上去¦Put it on", Modern.Blue, ready ) ) Make();
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( ready ? "生成模型和材质，在预览里穿上；之后可以存为选项¦Makes the model and its materials and shows them worn; then keep it as an option" : "先处理上面标出的问题¦See to what is marked above first" );
        Modern.Flow( "取消¦Cancel", true );
        if( Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) ) Close();
    }

    private void Head( GearImport import ) => Modern.Card( "##file", () => {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored( Modern.Amber, FontAwesomeIcon.Cube.ToIconString() );
        ImGui.SameLine();
        ImGui.TextUnformatted( Path.GetFileName( import.File ) );
        if( ImGui.IsItemHovered() ) ImGui.SetTooltip( import.File );
        ImGui.SameLine();
        ImGui.SetCursorPosX( Math.Max( ImGui.GetCursorPosX(), ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 28 * S ) );
        if( Modern.Icon( FontAwesomeIcon.FolderOpen, "换一个文件…¦Another file…", "file" ) && NativeDialogs.OpenFile( owner, "Blender 导出的模型（glTF、FBX）¦A model from Blender (glTF, FBX)", GearImport.Patterns ) is { Length: > 0 } file ) {
            Start( import.Target, file, [] );
            return;
        }
        if( import.Result is { } r ) Modern.Hint( $"{r.Vertices:N0} 个顶点，{r.Triangles:N0} 个三角形，{r.Bones.Count} 根骨骼¦{r.Vertices:N0} vertices, {r.Triangles:N0} triangles, {r.Bones.Count} bones" );
        if( Working ) ImGui.BeginDisabled();
        if( import.Race != null ) {
            Label( "给谁做的¦Made for" );
            ImGui.SetNextItemWidth( -1 );
            if( ImGui.BeginCombo( "##race", Gui.T( GearImport.RaceName( import.Race ) ), ImGuiComboFlags.HeightLarge ) ) {
                foreach( var race in GameTables.Races.Select( x => x.Code ).Prepend( "" ) ) if( Gui.Selectable( $"{GearImport.RaceName( race )}###{race}", race == import.Race ) && race != import.Race ) { import.ChooseRace( race ); Read(); }
                ImGui.EndCombo();
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在 Blender 里照着哪个种族的身体做的。游戏会替借用这个体型的种族调整¦Whose body it was made on in Blender. The game reshapes it for races that borrow from that one" );
        }
        if( import.NeedsBone || import.Bone != null ) {
            Label( "没绑骨骼的跟着¦Loose parts follow" );
            if( BoneBox( "##bone", import.Bone, import.GameBones, false ) is { } bone ) { import.Bone = bone; Read(); }
        }
        if( Working ) ImGui.EndDisabled();
    } );

    private static void Label( string text ) {
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( text );
        ImGui.SameLine( Math.Max( 110 * S, ImGui.CalcTextSize( Gui.T( text ) ).X + 22 * S ) );
    }

    /// <summary>What is wrong with the file: what, and under it what to do.</summary>
    private void Troubles( GearImport import ) {
        ImGui.Spacing();
        if( Status.Length > 0 ) Trouble( FontAwesomeIcon.ExclamationTriangle, Status, "", Modern.Amber );
        if( import.Error is { } error ) {
            Trouble( FontAwesomeIcon.TimesCircle, error, "", Modern.Red );
            if( import.NeedsBlender && Modern.Secondary( FontAwesomeIcon.FolderOpen, "选择 blender.exe…¦Find blender.exe…" ) && NativeDialogs.OpenFile( owner, "Blender", "blender.exe" ) is { Length: > 0 } blender ) {
                import.Blender = BlenderPath.Chosen = blender;
                Read();
                return;
            }
        }
        foreach( var p in Problems.Where( p => !p.Minor ) ) Trouble( FontAwesomeIcon.ExclamationTriangle, p.What, p.Fix, Modern.Amber );
        if( import.BetterRace is { } better && Modern.Secondary( FontAwesomeIcon.UserCheck, $"改成{GearImport.RaceName( better ).Split( '¦' )[0]}¦Change to {GearImport.RaceName( better ).Split( '¦' )[^1]}" ) ) {
            import.ChooseRace( better );
            Read();
        }
        if( import.Error == null && import.Result != null && Problems.All( p => p.Minor ) && Status.Length == 0 ) Modern.Hint( FontAwesomeIcon.CheckCircle, "模型没有发现问题¦Nothing wrong found with the model", Modern.Green );
    }

    private static void Trouble( FontAwesomeIcon icon, string what, string fix, Vector4 colour ) {
        ImGui.TextColored( colour, icon.ToIconString() );
        ImGui.SameLine( 0, 8 * S );
        ImGui.BeginGroup();
        Gui.TextWrapped( what );
        if( fix.Length > 0 ) Modern.Hint( fix );
        ImGui.EndGroup();
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
    }

    // ===== Bones =====

    private void BoneRows( GearImport import ) {
        var rows = import.Bones.Keys.Concat( import.Strangers.Keys ).Distinct().Order( StringComparer.OrdinalIgnoreCase ).ToList();
        if( rows.Count == 0 ) return;
        Gui.SeparatorText( $"不认识的骨骼（{rows.Count}）¦Bones the game does not know ({rows.Count})" );
        var likely = rows.Where( b => !import.Bones.ContainsKey( b ) ).Select( b => (Bone: b, Game: import.Likely( b )) ).Where( b => b.Game != null ).ToList();
        if( likely.Count > 0 && Modern.Secondary( FontAwesomeIcon.Magic, $"按名字对上 {likely.Count} 根¦Match {likely.Count} by name" ) ) {
            foreach( var (bone, game) in likely ) import.Bones[bone] = game!;
            Read();
            return;
        }
        var high = ImGui.GetFrameHeightWithSpacing();
        if( ImGui.BeginChild( "##bones", new Vector2( 0, Math.Min( rows.Count, 6 ) * high + 10 * S ), ImGuiChildFlags.Borders ) ) {
            var half = ImGui.GetContentRegionAvail().X * 0.45f;
            foreach( var bone in rows ) {
                ImGui.PushID( bone );
                var at = ImGui.GetCursorScreenPos();
                ImGui.AlignTextToFramePadding();
                ImGui.PushClipRect( at, at + new Vector2( half - 6 * S, high ), true );
                ImGui.TextUnformatted( bone );
                ImGui.PopClipRect();
                if( ImGui.IsItemHovered() ) ImGui.SetTooltip( bone );
                ImGui.SameLine( half );
                var above = import.Strangers.GetValueOrDefault( bone );
                var now = import.Bones.GetValueOrDefault( bone );
                if( BoneBox( "##to", now, import.GameBones, true, string.IsNullOrEmpty( above ) ? "不用它¦Not used" : $"并到 {above}¦Goes to {above}" ) is { } to ) {
                    if( to.Length == 0 ) import.Bones.Remove( bone ); else import.Bones[bone] = to;
                    Read();
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
    }

    /// <summary>A box to pick one of the game's bones, with a search; "" for none.</summary>
    private string? BoneBox( string id, string? now, List<string> bones, bool none, string empty = "选一根骨骼…¦Pick a bone…" ) {
        string? picked = null;
        ImGui.SetNextItemWidth( -1 );
        if( !ImGui.BeginCombo( id, now == null ? Gui.T( empty ) : Named( now ), ImGuiComboFlags.HeightLarge ) ) return null;
        if( ImGui.IsWindowAppearing() ) { Find = ""; ImGui.SetKeyboardFocusHere(); }
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##find", "搜骨骼¦Search bones", ref Find, 40 );
        if( none && Gui.Selectable( $"{empty}###none", now == null ) ) picked = "";
        foreach( var bone in bones ) if( ( Find.Length == 0 || Named( bone ).Contains( Find.Trim(), StringComparison.OrdinalIgnoreCase ) ) && ImGui.Selectable( Named( bone ), bone == now ) ) picked = bone;
        ImGui.EndCombo();
        return picked;
    }
    private static string Named( string bone ) => BoneNames.Of( bone ) is { } name ? $"{name}  {bone}" : bone;

    // ===== Materials =====

    private void MaterialRows( GearImport import ) {
        if( import.Materials.Count == 0 || import.Result == null ) return;
        Gui.SeparatorText( $"材质（{import.Materials.Count}）¦Materials ({import.Materials.Count})" );
        foreach( var m in import.Materials.ToList() ) {
            ImGui.PushID( m.Name );
            Modern.Card( "##material", () => MaterialRow( import, m ) );
            ImGui.PopID();
            ImGui.Spacing();
        }
    }

    private void MaterialRow( GearImport import, GearImport.Material m ) {
        ImGui.TextUnformatted( m.Name.Length > 0 ? m.Name : Gui.T( "没有名字¦No name" ) );
        if( ImGui.IsItemHovered() ) ImGui.SetTooltip( string.Join( "\n", m.Objects.Take( 12 ) ) );
        ImGui.SameLine();
        Gui.TextDisabled( $"{m.Triangles:N0} 个三角形¦{m.Triangles:N0} triangles" );
        if( m.Skin ) { Modern.Hint( FontAwesomeIcon.User, "角色自己的皮肤，跟着角色变¦The character's own skin" ); return; }

        Label( "参照材质¦Goes by" );
        ImGui.SetNextItemWidth( -1 );
        var lost = import.Template( m ) == null;
        if( lost ) ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
        var shown = ImGui.BeginCombo( "##uses", m.Uses.Length == 0 ? Gui.T( "选一个材质…¦Pick a material…" ) : Path.GetFileName( m.Uses ), ImGuiComboFlags.HeightLarge );
        if( lost ) ImGui.PopStyleColor();
        if( !shown && ImGui.IsItemHovered() ) Gui.SetTooltip( "决定布料、皮革、金属这些质感和颜色表。列出的是这件装备原来的材质，也可以用自己的 .mtrl¦Decides whether it looks like cloth, leather or metal, and its colour table. Listed are the materials this gear has; a .mtrl of your own works too" );
        if( shown ) {
            var before = (m.Uses, m.Own);
            foreach( var name in import.Gear.Keys ) if( ImGui.Selectable( name, m.Uses == name ) ) import.Use( m, name, m.Own );
            if( m.Known && !import.Gear.ContainsKey( Path.GetFileName( m.Name ).ToLowerInvariant() ) && !Path.IsPathRooted( m.Uses ) && !import.Gear.ContainsKey( m.Uses ) ) ImGui.Selectable( m.Uses, true );
            if( Gui.Selectable( "本地 .mtrl…¦A .mtrl of your own…" ) && NativeDialogs.OpenFile( owner, "材质¦Material", "*.mtrl" ) is { Length: > 0 } file ) import.Use( m, file, true );
            ImGui.EndCombo();
            if( before != (m.Uses, m.Own) ) Problems = import.Problems();
        }
        if( lost ) return;

        var slots = import.Slots( m );
        var side = 60 * S;
        foreach( var (role, was) in slots ) {
            ImGui.PushID( role );
            Slot( import, m, role, was, side );
            ImGui.PopID();
            Modern.Flow( side + 12 * S );
        }
        ImGui.NewLine();
        if( !Path.IsPathRooted( m.Uses ) ) {
            var own = m.Own;
            if( Gui.Checkbox( "单独一份，不和原装备共用¦A copy of its own, not shared with the gear", ref own ) ) { import.Use( m, m.Uses, own ); Problems = import.Problems(); }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "给了贴图会自动勾上。之后改它的颜色或参数，不会影响原装备的材质¦Ticked by itself once it has pictures. Changing its colours or values later leaves the gear's own material alone" );
        }
    }

    /// <summary>One picture's place: click for another file, drop one on it, the cross takes it off.</summary>
    private void Slot( GearImport import, GearImport.Material m, string role, string was, float side ) {
        ImGui.BeginGroup();
        var given = m.Own ? m.Pictures.GetValueOrDefault( role ) : null;
        var at = ImGui.GetCursorScreenPos();
        var hit = ImGui.InvisibleButton( "##place", new Vector2( side ) );
        var over = ImGui.IsMouseHoveringRect( at, at + new Vector2( side ) ) && ImGui.IsWindowHovered( ImGuiHoveredFlags.AllowWhenBlockedByActiveItem );
        if( over ) Over = (m, role);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( at, at + new Vector2( side ), ImGui.GetColorU32( new Vector4( 0, 0, 0, 0.35f ) ), 5 * S );
        var wrap = given == GearImport.Packed ? m.InFile.TryGetValue( role, out var inside ) ? Small.Of( $"{m.Name}|{role}", inside.Data, () => TexImport.Glance( inside.Name, inside.Data, 256 ) ) : null
            : given != null ? File.Exists( given ) ? Small.OfFile( given ) : null
            : import.Untouched( was ) is { } data ? Small.Of( was, data ) : null;
        if( wrap != null && wrap.Handle != IntPtr.Zero ) {
            var size = new Vector2( wrap.Width, wrap.Height ) * ( side / Math.Max( wrap.Width, wrap.Height ) );
            var from = at + ( new Vector2( side ) - size ) / 2;
            draw.AddImageRounded( new ImTextureRef( null, wrap.Handle ), from, from + size, Vector2.Zero, Vector2.One, ImGui.GetColorU32( new Vector4( 1, 1, 1, given == null ? 0.45f : 1 ) ), 5 * S );
        }
        else {
            var icon = ( given != null ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.Image ).ToIconString();
            draw.AddText( at + ( new Vector2( side ) - ImGui.CalcTextSize( icon ) ) / 2, ImGui.GetColorU32( given != null ? Modern.Amber : Modern.Grey ), icon );
        }
        draw.AddRect( at, at + new Vector2( side ), ImGui.GetColorU32( over ? Gui.Accent : given != null ? Modern.Green : new Vector4( 1, 1, 1, 0.14f ) ), 5 * S );
        if( over && ImGui.IsItemHovered() ) Gui.SetTooltip( given == GearImport.Packed ? "模型文件里带的贴图。点一下换成别的，右键去掉¦Came with the model file. Click for another, right-click to take it off"
            : given != null ? $"{given}\n点一下换成别的，右键去掉¦{given}\nClick for another, right-click to take it off" : "现在是参照材质的贴图。点一下选自己的，或把图片拖到这里¦The one of the material it goes by. Click to pick your own, or drop a picture here" );
        if( hit && NativeDialogs.OpenFile( owner, GearImport.RoleName( role ), TexImport.Patterns ) is { Length: > 0 } file ) { import.Give( m, role, file ); Problems = import.Problems(); }
        if( given != null && ImGui.IsItemClicked( ImGuiMouseButton.Right ) ) { import.Give( m, role, null ); Problems = import.Problems(); }
        var words = Gui.T( Short( role ) );
        ImGui.SetCursorPosX( ImGui.GetCursorPosX() + Math.Max( 0, ( side - ImGui.CalcTextSize( words ).X ) / 2 ) );
        if( given == null ) ImGui.TextDisabled( words ); else ImGui.TextUnformatted( words );
        ImGui.EndGroup();
    }

    private static string Short( string role ) => role switch { "base" => "颜色¦Colour", "normal" => "法线¦Normal", "mask" => "遮罩¦Mask", "id" => "染色¦Dye", _ => "高光¦Specular" };
}
