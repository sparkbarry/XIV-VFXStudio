using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.FileBrowser;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// A material's Properties page, from what is changed first to what is rarely changed: presets, colours, textures, everything the
/// shader takes with its defaults, and the rest. The old pages stay beside it; both write through the same undo.
/// </summary>
/// <param name="pathOf">The game path of an open material, or null.</param>
internal sealed class MaterialPage( Func<MtrlFile, string?> pathOf ) {
    private enum Show { Common, All, Changed }

    /// <summary>What is remembered for each open material.</summary>
    private sealed class State {
        public Show? Filter;
        public string Query = "", Name = "";
        public MaterialPreset? Chosen;
        public bool Fill = true;
        // What the page shows, made again after a change
        public (int Changes, object? Facts, object? Survey) Made = (-1, null, null);
        public List<MaterialSettings.Constant> Constants = [];
        public List<MaterialSettings.Key> Keys = [];
        public List<MaterialSettings.Sampler> Samplers = [];
        public MaterialPreset.Plan? Plan;
        public (string? Id, bool Fill) Planned;
        public string Failed = "";
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MtrlFile, State> States = [];
    private object Gesture = new();
    private uint GestureItem;
    private static float S => ImGuiHelpers.GlobalScale;

    public void Draw( MtrlFile file ) {
        var state = States.GetValue( file, _ => new() );
        var (facts, survey) = (file.Facts(), MaterialSurvey.Current);
        if( state.Made != (file.Command.Changes, facts, survey) ) {
            state.Made = (file.Command.Changes, facts, survey);
            (state.Constants, state.Keys, state.Samplers, state.Plan) = (MaterialSettings.Constants( file ), MaterialSettings.Keys( file ), MaterialSettings.Samplers( file ), null);
        }
        var active = ImGuiP.GetActiveID();
        if( active == 0 || active != GestureItem ) (Gesture, GestureItem) = (new(), active);

        if( ImGui.BeginChild( "material" ) ) {
            DrawHeader( file, facts );
            if( Section( "presets", FontAwesomeIcon.Swatchbook, "着色器预设¦Shader presets" ) ) DrawPresets( file, state, survey );
            var rowPicked = Reveal.Active && file.ColourTable?.Holds( Reveal.Target ) == true; // on the model in the preview
            if( file.ColourTable != null && file.ColourRows > 0 && Section( "colours", FontAwesomeIcon.Palette, $"颜色表 {file.ColourRows} 行¦Colour table, {file.ColourRows} rows", false, rowPicked ) ) {
                if( ImGui.BeginChild( "table", new Vector2( 0, 420 * S ), ImGuiChildFlags.Borders ) ) file.DrawTable();
                ImGui.EndChild();
                var (top, height) = (ImGui.GetWindowPos().Y, ImGui.GetWindowHeight());
                if( rowPicked && ( ImGui.GetItemRectMin().Y < top || ImGui.GetItemRectMax().Y > top + height ) ) ImGui.SetScrollHereY( 1 );
            }
            var missing = state.Samplers.Count( s => s.Missing );
            if( Section( "textures", FontAwesomeIcon.Image, missing > 0 ? $"贴图（缺 {missing} 张）¦Textures ({missing} missing)" : "贴图¦Textures" ) ) DrawTextures( file, state, survey );
            if( Section( "constants", FontAwesomeIcon.SlidersH, "常量¦Constants" ) ) DrawConstants( file, state, facts, survey );
            if( Section( "keys", FontAwesomeIcon.Key, "着色器键¦Shader keys" ) ) DrawKeys( file, state );
            if( Section( "more", FontAwesomeIcon.EllipsisH, "高级¦Advanced", false ) ) DrawMore( file );
        }
        ImGui.EndChild();
    }

    private static bool Section( string id, FontAwesomeIcon icon, string title, bool open = true, bool reveal = false ) {
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderHovered, Gui.AeInputBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderActive, Gui.AeInputBg );
        ImGui.SetNextItemOpen( open || reveal, reveal ? ImGuiCond.Always : ImGuiCond.Once );
        var shown = ImGui.CollapsingHeader( $"{icon.ToIconString()}  {Gui.T( title )}###{id}" );
        ImGui.PopStyleColor( 3 );
        if( shown ) ImGui.Dummy( new Vector2( 0, 2 * S ) );
        return shown;
    }

    private void DrawHeader( MtrlFile file, ShaderFacts? facts ) {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored( Modern.Amber, FontAwesomeIcon.Palette.ToIconString() );
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted( file.Shader.Value );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "这个材质用的着色器包，在“高级”里可以换¦The shader package it uses; change it under Advanced" );
        if( facts == null ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, $"读不到着色器包 {file.Shader.Value}，只能显示文件里写了的项。请检查游戏目录或模组¦The package {file.Shader.Value} cannot be read, so only what the file writes is shown. Check the game folder or the mod", Modern.Amber );
    }

    // ===== Presets =====

    private static (FontAwesomeIcon, Vector4) Look( string id ) => id switch {
        "cloth" => (FontAwesomeIcon.Tshirt, Modern.Blue), "leather" => (FontAwesomeIcon.Mitten, new( 0.72f, 0.5f, 0.32f, 1 )), "metal" => (FontAwesomeIcon.ShieldAlt, new( 0.66f, 0.7f, 0.76f, 1 )),
        "glow" => (FontAwesomeIcon.Lightbulb, Modern.Amber), "veil" => (FontAwesomeIcon.Feather, Modern.Cyan), "glass" => (FontAwesomeIcon.WineGlass, Modern.Cyan),
        "stockings" => (FontAwesomeIcon.Socks, Modern.Purple), "skin" => (FontAwesomeIcon.HandPaper, new( 0.93f, 0.7f, 0.58f, 1 )), "hair" => (FontAwesomeIcon.Cut, Modern.Orchid),
        _ => (FontAwesomeIcon.Star, Modern.Green),
    };

    private void DrawPresets( MtrlFile file, State state, MaterialSurvey survey ) {
        var width = 84 * S;
        foreach( var kind in MaterialSurvey.Kinds ) {
            var preset = survey.Presets.Find( p => p.Id == kind.Id );
            if( kind != MaterialSurvey.Kinds[0] ) Modern.Flow( width );
            var (icon, colour) = Look( kind.Id );
            if( Card( kind.Id, icon, kind.Name, colour, preset != null, state.Chosen?.Id == kind.Id, width ) && preset != null ) Choose( state, preset );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( preset == null ? "这个预设的数值还没有从游戏材质里统计出来，暂时不能用¦Its values have not been counted from the game's materials yet"
                : $"{kind.Help.Split( '¦' )[0]}\n参考材质：{preset.Source}\n{preset.Of} 个同类材质里有 {preset.Like} 个这样设置¦{kind.Help.Split( '¦' )[^1]}\nTaken from {preset.Source}\n{preset.Like} of {preset.Of} such materials are set up like it" );
        }
        foreach( var mine in MaterialLibrary.Mine() ) {
            Modern.Flow( width );
            var (icon, colour) = Look( mine.Id );
            if( Card( mine.Id, icon, mine.Name, colour, true, state.Chosen?.Id == mine.Id, width ) ) Choose( state, mine );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"我的预设：{mine.Name}\n取自 {mine.Source}\n右键可以删除¦My preset: {mine.Name}\nTaken from {mine.Source}\nRight-click to delete it" );
            if( ImGui.BeginPopupContextItem( $"menu{mine.Id}" ) ) {
                if( Gui.BeginMenu( "删除¦Delete" ) ) {
                    if( Gui.MenuItem( "确定删除，不能撤销¦Delete it for good" ) ) Try( state, () => {
                        PresetLibrary.Delete( PresetLibrary.Find( mine.Id, MaterialLibrary.Kind ) );
                        MaterialLibrary.Refresh();
                        if( state.Chosen?.Id == mine.Id ) state.Chosen = null;
                    } );
                    ImGui.EndMenu();
                }
                ImGui.EndPopup();
            }
        }
        Modern.Flow( width );
        if( Card( "keep", FontAwesomeIcon.Plus, "存为预设¦Keep as mine", Modern.Grey, true, false, width ) ) { state.Name = ""; ImGui.OpenPopup( "keep-mine" ); }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把这个材质或另一个 .mtrl 的着色器设置存成我的预设¦Keeps the shader settings of this material, or of another .mtrl, as a preset of your own" );
        DrawKeep( file, state );
        if( survey.Presets.Count == 0 ) Modern.Hint( "灰色的内置预设还在等数值：它们取自游戏自己的材质，要在装了 FF14 的电脑上统计一次。“我的”预设现在就能用¦The grey ones wait for their values, which are counted once from the game's own materials. Presets of your own work now" );
        if( state.Failed.Length > 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, state.Failed, Modern.Red );
        if( state.Chosen != null ) DrawPlan( file, state, state.Chosen );
    }

    private static void Choose( State state, MaterialPreset preset ) => (state.Chosen, state.Plan, state.Failed) = (state.Chosen?.Id == preset.Id ? null : preset, null, "");

    private static void Try( State state, Action action ) {
        try { action(); state.Failed = ""; }
        catch( Exception e ) when( e is ArgumentException or IOException or UnauthorizedAccessException ) { state.Failed = e.Message; }
    }

    private static bool Card( string id, FontAwesomeIcon icon, string name, Vector4 colour, bool ready, bool chosen, float width ) {
        var size = new Vector2( width, 58 * S );
        var at = ImGui.GetCursorScreenPos();
        var hit = ImGui.InvisibleButton( $"card{id}", size );
        var (hovered, draw) = (ImGui.IsItemHovered(), ImGui.GetWindowDrawList());
        if( !ready ) colour = Modern.Grey with { W = 0.55f };
        uint Shade( float alpha ) => ImGui.GetColorU32( colour with { W = alpha * colour.W } );
        draw.AddRectFilled( at, at + size, Shade( chosen ? 0.32f : hovered && ready ? 0.22f : 0.1f ), 7 * S );
        draw.AddRect( at, at + size, Shade( chosen ? 1 : hovered && ready ? 0.8f : 0.35f ), 7 * S, chosen ? 2 * S : 1 );
        var picture = icon.ToIconString();
        var font = ImGui.GetFontSize() * 1.35f;
        var wide = ImGui.CalcTextSize( picture ) * 1.35f;
        unsafe { draw.AddText( ImGui.GetFont().Handle, font, at + new Vector2( ( size.X - wide.X ) / 2, 9 * S ), Shade( 1 ), picture ); }
        var words = Gui.T( name );
        while( words.Length > 1 && ImGui.CalcTextSize( words ).X > size.X - 8 * S ) words = words.EndsWith( '…' ) ? words[..^2] + "…" : words[..^1] + "…";
        draw.AddText( at + new Vector2( ( size.X - ImGui.CalcTextSize( words ).X ) / 2, size.Y - ImGui.GetFontSize() - 7 * S ), ImGui.GetColorU32( ready ? ImGuiCol.Text : ImGuiCol.TextDisabled ), words );
        return hit;
    }

    private void DrawKeep( MtrlFile file, State state ) {
        if( !ImGui.BeginPopup( "keep-mine" ) ) return;
        void Keep( MtrlFile from, string? source ) => Try( state, () => { state.Chosen = null; MaterialLibrary.Save( MaterialPreset.From( from, state.Name, source ?? "" ) ); } );
        if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth( 260 * S );
        Gui.InputTextWithHint( "##name", "给预设起个名字¦A name for the preset", ref state.Name, 80 );
        var named = state.Name.Trim().Length > 0;
        if( Modern.Primary( FontAwesomeIcon.Check, "存下这个材质的设置¦Keep this material's", Modern.Blue, named ) ) { Keep( file, pathOf( file ) ); ImGui.CloseCurrentPopup(); }
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "从另一个 .mtrl 读取…¦From another .mtrl…", named ) ) {
            FileBrowserManager.OpenFileDialog( Gui.T( "选择材质文件¦Choose a material" ), "Material{.mtrl},.*", ( ok, path ) => {
                if( !ok ) return;
                Try( state, () => {
                    MtrlFile other;
                    try { other = ( MtrlFile )FormatRegistry.Parse( File.ReadAllBytes( path ), "x.mtrl", verify: false ); }
                    catch( Exception e ) when( e is not IOException ) { throw new ArgumentException( $"这个材质读不出来：{e.Message}¦The material cannot be read: {e.Message}" ); }
                    Keep( other, Path.GetFileName( path ) );
                    other.Dispose();
                } );
            } );
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>What the chosen preset would change, and the button that does.</summary>
    private void DrawPlan( MtrlFile file, State state, MaterialPreset preset ) {
        if( state.Plan == null || state.Planned != (preset.Id, state.Fill) ) (state.Plan, state.Planned) = (preset.Look( file, state.Fill, pathOf( file ) ), (preset.Id, state.Fill));
        var plan = state.Plan;
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        Modern.Card( "plan", () => {
            ImGui.TextUnformatted( Gui.T( preset.Name ) );
            ImGui.SameLine();
            ImGui.TextDisabled( Gui.T( $"参考 {Path.GetFileName( preset.Source )}¦from {Path.GetFileName( preset.Source )}" ).Replace( "%", "%%" ) );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( preset.Source );
            if( plan.Changes.Count == 0 ) Modern.Hint( FontAwesomeIcon.Check, "这个材质已经是这样设置的，不用改¦The material is already set up like this", Modern.Green );
            foreach( var change in plan.Changes ) Modern.Hint( FontAwesomeIcon.AngleRight, change );
            foreach( var warning in plan.Warnings ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, warning, Modern.Amber );
            if( plan.Missing.Exists( m => m.Default.Length > 0 ) ) Gui.Checkbox( "缺少的贴图用游戏的通用贴图补上¦Use the game's shared textures for missing ones", ref state.Fill );
            if( plan.Changes.Count > 0 ) {
                ImGui.Dummy( new Vector2( 0, 2 * S ) );
                if( Modern.Primary( FontAwesomeIcon.Check, "写入¦Write", Modern.Blue ) ) Try( state, () => { preset.Apply( file, state.Fill ); state.Chosen = null; } );
                Modern.Flow( "取消¦Cancel", true );
            }
            if( plan.Changes.Count > 0 ? Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) : Modern.Secondary( FontAwesomeIcon.Times, "收起¦Close" ) ) state.Chosen = null;
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if( plan.Changes.Count > 0 ) Gui.TextDisabled( "贴图和颜色表不变¦Textures and colours stay" );
        }, edge: Modern.Blue with { W = 0.5f } );
    }

    // ===== Textures =====

    private static string Said( string sampler ) => sampler switch {
        "g_SamplerNormal" => "法线¦Normal", "g_SamplerMask" => "遮罩¦Mask", "g_SamplerDiffuse" => "颜色¦Colour", "g_SamplerSpecular" => "高光¦Specular", "g_SamplerIndex" => "颜色表行号¦Colour row", _ => sampler,
    };

    private void DrawTextures( MtrlFile file, State state, MaterialSurvey survey ) {
        if( state.Samplers.Count == 0 ) Modern.Hint( "这个材质没有贴图¦The material has no textures" );
        var label = Label();
        foreach( var sampler in state.Samplers ) {
            ImGui.PushID( ( int )sampler.Id );
            Name( label, Said( sampler.Name ), sampler.Missing ? Modern.Amber : null, $"{sampler.Name}\n0x{sampler.Id:X8}{( sampler.Supported ? "" : Gui.T( "\n这个着色器不用它¦\nThis shader does not take it" ) )}", !sampler.Supported );
            var shared = survey.Shaders.TryGetValue( file.Shader.Value, out var use ) && use.Samplers.TryGetValue( $"0x{sampler.Id:X8}", out var known ) ? known.Shared : "";
            var fill = sampler.Missing && shared.Length > 0;
            ImGui.SetNextItemWidth( fill ? MathF.Max( 60 * S, ImGui.GetContentRegionAvail().X - Modern.Width( "用默认贴图补上¦Use the shared one", true ) - 6 * S ) : -1 );
            var path = sampler.Texture ?? "";
            if( sampler.Missing ) ImGui.PushStyleColor( ImGuiCol.TextDisabled, Modern.Amber );
            Gui.InputTextWithHint( "##path", sampler.Missing ? "缺贴图：填游戏路径¦Missing: type a game path" : "", ref path, 256 );
            if( sampler.Missing ) ImGui.PopStyleColor();
            // Written when typing ends, not at every letter
            if( ImGui.IsItemDeactivatedAfterEdit() && path.Trim().Length > 0 && path != sampler.Texture ) Try( state, () => MaterialSettings.SetTexture( file, sampler.Id, path ) );
            if( ImGui.IsItemHovered() && !string.IsNullOrEmpty( sampler.Texture ) ) file.ShowTexture( sampler.Texture );
            if( ImGui.IsItemHovered() && !ImGui.IsItemActive() && !string.IsNullOrEmpty( sampler.Texture ) ) TexThumbs.Tooltip( EffectMod.Resolve( sampler.Texture ) ?? sampler.Texture, sampler.Texture );
            if( fill ) {
                ImGui.SameLine( 0, 6 * S );
                if( Gui.Button( "用默认贴图补上¦Use the shared one" ) ) Try( state, () => MaterialSettings.SetTexture( file, sampler.Id, shared ) );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( shared );
            }
            ImGui.PopID();
        }
    }

    // ===== Constants =====

    private void DrawConstants( MtrlFile file, State state, ShaderFacts? facts, MaterialSurvey survey ) {
        // Without the survey nothing says what is common; what the file writes is the next best
        var counted = survey.Knows( file.Shader.Value );
        bool Common( MaterialSettings.Constant c ) => c.InFile || c.Name != null || counted && survey.Common( file.Shader.Value, c.Id );
        var filter = state.Filter ??= Show.Common;
        var (common, changed) = (state.Constants.Count( Common ), state.Constants.Count( c => c.Changed ));
        foreach( var (show, words, tip) in new[] {
            (Show.Common, $"常用 {common}¦Common {common}", counted ? "游戏里同类材质常改的，和这个文件写了的¦What the game's materials with this shader often change, and what this file writes" : "这个文件写了的，和用途已确认的¦What this file writes, and what is known" ),
            (Show.All, $"全部 {state.Constants.Count}¦All {state.Constants.Count}", facts == null ? "读不到着色器包，只有文件里写了的¦The package cannot be read: only what the file writes" : "着色器支持的每一个，没写的显示默认值¦Every one the shader takes; those not written show their default" ),
            (Show.Changed, $"已修改 {changed}¦Changed {changed}", "和默认值不同的¦What differs from its default") } ) {
            if( show != Show.Common ) Modern.Flow( ImGui.CalcTextSize( Gui.T( words ) ).X + 16 * S );
            if( Modern.ChipButton( $"##{show}", words, filter == show ? Modern.Blue : Modern.Grey ) ) state.Filter = show;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( tip );
        }
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##find", "搜索编号或名称¦Search by number or name", ref state.Query, 64 );
        var words2 = state.Query.Trim();
        var shown = state.Constants.Where( c => words2.Length > 0 ? $"{c.Id:X8} 0x{c.Id:X8} {c.Name?.Title} {c.Name?.Help} {c.Place}".Contains( words2, StringComparison.OrdinalIgnoreCase )
            : filter switch { Show.All => true, Show.Changed => c.Changed, _ => Common( c ) } ).OrderBy( c => c.Name == null ).ToList();
        if( shown.Count == 0 ) Modern.Hint( words2.Length > 0 ? "没有找到¦Nothing found" : filter == Show.Changed ? "都是默认值¦Everything has its default" : "这个文件没有写常量，点“全部”查看着色器支持的¦The file writes none; All has what the shader takes" );
        var label = Label();
        foreach( var constant in shown ) DrawConstant( file, state, constant, label );
        if( file.ConstantList.Count > 0 && facts != null ) {
            ImGui.Dummy( new Vector2( 0, 2 * S ) );
            if( Modern.Secondary( FontAwesomeIcon.Undo, "常量和着色器键全部恢复默认¦All constants and keys back to default" ) ) MaterialSettings.ResetAll( file );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "从文件里去掉，着色器就用自己的默认值。可以撤销¦Takes them out of the file, and the shader uses its own defaults. Can be undone" );
        }
    }

    private void DrawConstant( MtrlFile file, State state, MaterialSettings.Constant c, float label ) {
        ImGui.PushID( ( int )c.Id );
        var tip = c.Name != null ? $"{Gui.T( c.Name.Title )}\n{Gui.T( c.Name.Help )}\n" : Gui.T( "未确认：还不知道它在游戏里控制什么，改动后请到游戏里检查\n¦Not confirmed: what it does in the game is not known yet, so check changes there\n" );
        tip += $"0x{c.Id:X8}  {c.Place}\n" + Gui.T( c.Default == null ? "默认值未知¦Default unknown" : $"默认值 {Text( c.Default )}¦Default {Text( c.Default )}" ) + ( c.InFile ? "" : Gui.T( "\n文件里没有写，改动时自动加入¦\nNot in the file; a change adds it" ) );
        if( !c.Supported ) tip += Gui.T( "\n这个着色器没有这个常量，写了也不起作用¦\nThe shader has no such constant; writing it does nothing" );
        Name( label, c.Name?.Title ?? $"0x{c.Id:X8}", c.Changed ? Modern.Blue : null, tip, c.Name == null || !c.Supported );
        var side = ImGui.CalcTextSize( FontAwesomeIcon.Undo.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2 + 6 * S;
        var width = ImGui.GetContentRegionAvail().X - side;
        var end = ImGui.GetCursorPosX() + width + 4 * S;
        if( c.Current is { } now ) {
            var values = ( float[] )now.Clone();
            // What the file does not write is grey until it is changed
            if( !c.InFile ) ImGui.PushStyleColor( ImGuiCol.Text, ImGui.GetStyle().Colors[( int )ImGuiCol.TextDisabled] );
            var edited = Value( c, values, width );
            if( !c.InFile ) ImGui.PopStyleColor();
            if( edited ) {
                file.Command.Gesture = Gesture;
                try { Try( state, () => MaterialSettings.SetConstant( file, c.Id, values ) ); }
                finally { file.Command.Gesture = null; }
            }
        }
        else {
            ImGui.AlignTextToFramePadding();
            Gui.TextDisabled( "默认值未知¦Default unknown" );
            ImGui.SameLine();
            if( Gui.SmallButton( "写入¦Write" ) ) MaterialSettings.SetConstant( file, c.Id, new float[c.Count] );
        }
        if( c.InFile ) {
            ImGui.SameLine( end );
            if( Modern.Icon( FontAwesomeIcon.Undo, c.Default == null ? "从文件里去掉（默认值未知）¦Take it out of the file (its default is unknown)" : $"恢复默认 {Text( c.Default )}¦Back to the default, {Text( c.Default )}", "reset", Modern.Grey ) ) MaterialSettings.ResetConstant( file, c.Id );
        }
        ImGui.PopID();
    }

    private static bool Value( MaterialSettings.Constant c, float[] v, float width ) {
        ImGui.SetNextItemWidth( width );
        if( c.Name?.Kind == MaterialNames.Kind.Colour && v.Length >= 3 ) {
            var (rgb, flags) = (new Vector3( v[0], v[1], v[2] ), ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr);
            if( !ImGui.ColorEdit3( "##v", ref rgb, flags ) ) return false;
            (v[0], v[1], v[2]) = (rgb.X, rgb.Y, rgb.Z);
            return true;
        }
        if( c.Name?.Kind == MaterialNames.Kind.Switch && v.Length == 1 ) {
            var on = v[0] != 0;
            if( !ImGui.Checkbox( "##v", ref on ) ) return false;
            v[0] = on ? 1 : 0;
            return true;
        }
        switch( v.Length ) {
            case 1: return Scrub.Float( "##v", ref v[0] );
            case 2: { var p = new Vector2( v[0], v[1] ); var hit = Scrub.Float2( "##v", ref p ); (v[0], v[1]) = (p.X, p.Y); return hit; }
            case 3: { var p = new Vector3( v[0], v[1], v[2] ); var hit = Scrub.Float3( "##v", ref p ); (v[0], v[1], v[2]) = (p.X, p.Y, p.Z); return hit; }
            case 4: { var p = new Vector4( v[0], v[1], v[2], v[3] ); var hit = Scrub.Float4( "##v", ref p ); (v[0], v[1], v[2], v[3]) = (p.X, p.Y, p.Z, p.W); return hit; }
            default: { var hit = false; for( var i = 0; i < v.Length; i++ ) { ImGui.SetNextItemWidth( width ); hit |= Scrub.Float( $"##v{i}", ref v[i] ); } return hit; }
        }
    }

    private static string Text( float[] v ) => string.Join( ", ", v.Select( n => n.ToString( "0.###", System.Globalization.CultureInfo.InvariantCulture ) ) );

    // ===== Keys =====

    private void DrawKeys( MtrlFile file, State state ) {
        if( state.Keys.Count == 0 ) Modern.Hint( "这个着色器没有可选的键¦The shader has no keys to choose" );
        var label = Label();
        foreach( var key in state.Keys ) {
            ImGui.PushID( ( int )key.Id );
            Name( label, ShaderFacts.KeyName( key.Id ), key.Changed ? Modern.Blue : null, $"0x{key.Id:X8}\n" + Gui.T( key.Default is { } d ? $"默认 {ShaderFacts.KeyName( d )}¦Default {ShaderFacts.KeyName( d )}" : "默认值未知¦Default unknown" ), !key.Supported );
            var side = ImGui.CalcTextSize( FontAwesomeIcon.Undo.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2 + 6 * S;
            var end = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - side + 4 * S;
            ImGui.SetNextItemWidth( ImGui.GetContentRegionAvail().X - side );
            if( ImGui.BeginCombo( "##value", ShaderFacts.KeyName( key.Current ) + ( key.InFile ? "" : Gui.T( "（默认）¦ (default)" ) ) ) ) {
                foreach( var value in key.Values )
                    if( ImGui.Selectable( ShaderFacts.KeyName( value ) + ( value == key.Default ? Gui.T( "（默认）¦ (default)" ) : "" ), value == key.Current ) && ( value != key.Current || !key.InFile ) ) Try( state, () => MaterialSettings.SetKey( file, key.Id, value ) );
                ImGui.EndCombo();
            }
            if( key.InFile ) {
                ImGui.SameLine( end );
                if( Modern.Icon( FontAwesomeIcon.Undo, "恢复默认¦Back to the default", "reset", Modern.Grey ) ) MaterialSettings.ResetKey( file, key.Id );
            }
            ImGui.PopID();
        }
    }

    // ===== The rest =====

    private static void DrawMore( MtrlFile file ) {
        file.Shader.Draw();
        file.DrawFlags();
        void Part( string title, string id, Action draw ) {
            if( !ImGui.TreeNode( $"{Gui.T( title )}###{id}" ) ) return;
            if( ImGui.BeginChild( id, new Vector2( 0, 220 * S ), ImGuiChildFlags.Borders ) ) draw();
            ImGui.EndChild();
            ImGui.TreePop();
        }
        Part( "贴图列表¦Texture list", "texture-list", file.DrawTextures );
        Part( "UV 组¦UV sets", "uv-sets", file.DrawUvSets );
        Part( "颜色组¦Colour sets", "colour-sets", file.DrawColourSets );
    }

    // ===== Rows =====

    private static float Label() => Math.Clamp( ImGui.GetContentRegionAvail().X * 0.34f, 96 * S, 190 * S );

    /// <summary>The name at the start of a row, with a dot when it is changed; what follows goes on the same line.</summary>
    private static void Name( float width, string name, Vector4? dot, string tip, bool quiet ) {
        var (at, size) = (ImGui.GetCursorScreenPos(), new Vector2( width - 6 * S, ImGui.GetFrameHeight() ));
        ImGui.InvisibleButton( "label", size );
        if( ImGui.IsItemHovered() ) {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos( 340 * S );
            ImGui.TextUnformatted( tip );
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        var draw = ImGui.GetWindowDrawList();
        if( dot is { } colour ) draw.AddCircleFilled( at + new Vector2( 4 * S, size.Y / 2 ), 2.5f * S, ImGui.GetColorU32( colour ) );
        var words = Gui.T( name );
        while( words.Length > 2 && ImGui.CalcTextSize( words ).X > size.X - 12 * S ) words = words.EndsWith( '…' ) ? words[..^2] + "…" : words[..^1] + "…";
        draw.AddText( at + new Vector2( 12 * S, ( size.Y - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( quiet ? Modern.Grey : new Vector4( 0.82f, 0.83f, 0.85f, 1 ) ), words );
        ImGui.SameLine( width );
    }
}
