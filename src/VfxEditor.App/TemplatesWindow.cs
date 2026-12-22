using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Ready-made effects to start from: pick a picture, choose colours, size and length, and it opens as an effect of its own.</summary>
internal sealed unsafe class TemplatesWindow( HostUi ui ) {
    public bool IsOpen;
    private List<EffectTemplates.Template> All = [];
    private EffectTemplates.Template? Chosen;
    private Vector3 Main, Accent;
    private float Size = 1, Length = 1;
    private string Replaces = "", Problem = "", Group = "";
    private static readonly (string Id, string Text)[] Groups = [("", "全部¦All"), ("attack", "攻击¦Attacks"), ("support", "增益与防护¦Support"), ("mood", "装饰与氛围¦Decoration")];
    public const string Title = "特效模板¦Effect templates###EffectTemplates";
    /// <summary>After making one, only the settings stay, at the side, so that the effect can be seen.</summary>
    public bool Aside { get; private set; }
    private bool Moved;
    private (string Document, string Name)? Last; // the one made last, which can be made again with other settings

    /// <param name="id">The template to have chosen (self-test).</param>
    public void Open( string id = "" ) {
        IsOpen = true;
        Place( false );
        Problem = "";
        try { All = EffectTemplates.All(); }
        catch( Exception e ) { VfxEditor.Dalamud.Error( e, "Effect templates" ); Problem = e.Message; }
        if( ( All.FirstOrDefault( t => t.Id == id ) ?? ( Chosen == null ? All.FirstOrDefault() : null ) ) is { } first ) Choose( first );
    }

    private void Choose( EffectTemplates.Template template ) {
        if( Chosen?.Id == template.Id ) return;
        (Chosen, Main, Accent, Size, Length, Last, Problem) = (template, template.Main, template.Accent, 1, 1, null, "");
    }

    public void Draw() {
        if( !IsOpen ) return;
        var s = ImGuiHelpers.GlobalScale;
        var screen = ImGui.GetMainViewport();
        var when = Moved ? ImGuiCond.Always : ImGuiCond.FirstUseEver;
        var side = 300 * s;
        Moved = false;
        if( Aside ) {
            var width = side + ImGui.GetStyle().WindowPadding.X * 2;
            ImGui.SetNextWindowPos( screen.Pos + new Vector2( screen.Size.X - 20 * s, 60 * s ), when, new Vector2( 1, 0 ) );
            ImGui.SetNextWindowSize( Vector2.Min( new Vector2( width, 560 * s ), screen.Size * 0.92f ), when );
            ImGui.SetNextWindowSizeConstraints( new Vector2( width, 200 * s ), new Vector2( 4000 ) );
        }
        else {
            ImGui.SetNextWindowPos( screen.Pos + screen.Size / 2, when, new Vector2( 0.5f ) );
            ImGui.SetNextWindowSize( Vector2.Min( new Vector2( 1080, 640 ) * s, screen.Size * 0.92f ), when );
            ImGui.SetNextWindowSizeConstraints( new Vector2( 560, 380 ) * s, new Vector2( 4000 ) );
        }
        if( Gui.Begin( Title, ref IsOpen ) ) {
            var space = ImGui.GetContentRegionAvail();
            if( !Aside ) {
                ImGui.BeginGroup();
                var left = space.X - side - ImGui.GetStyle().ItemSpacing.X;
                var used = 0f;
                for( var n = 0; n < Groups.Length; n++ ) {
                    var (id, name) = Groups[n];
                    var text = $"{Gui.T( name )} {All.Count( t => id == "" || t.Group == id )}";
                    var wide = ImGui.CalcTextSize( text ).X + 16 * s;
                    if( n > 0 && used + 6 * s + wide <= left ) { ImGui.SameLine( 0, 6 * s ); used += 6 * s + wide; }
                    else used = wide;
                    if( Modern.ChipButton( $"##group{id}", text, Group == id ? Modern.Blue : Modern.Grey ) ) Group = id;
                }
                ImGui.Dummy( new Vector2( 0, 2 * s ) );
                if( ImGui.BeginChild( "##templates", new Vector2( left, ImGui.GetContentRegionAvail().Y ) ) ) DrawCards( s );
                ImGui.EndChild();
                ImGui.EndGroup();
                ImGui.SameLine();
            }
            if( ImGui.BeginChild( "##template", new Vector2( Aside ? space.X : side, space.Y ) ) ) DrawSettings( s );
            ImGui.EndChild();
        }
        ImGui.End();
    }

    private void Place( bool aside ) => (Aside, Moved) = (aside, true);

    private void DrawCards( float s ) {
        if( All.Count == 0 ) { Modern.Hint( "没有找到模板文件，安装可能不完整¦No templates found: the install may be incomplete" ); return; }
        var shown = All.Where( t => Group == "" || t.Group == Group ).ToList();
        var gap = 10 * s;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = Math.Clamp( ( int )( ( width + gap ) / ( 200 * s + gap ) ), 1, 4 );
        var cell = MathF.Floor( ( width - gap * ( columns - 1 ) ) / columns );
        var picture = new Vector2( cell, cell * 2 / 3 );
        var line = ImGui.GetTextLineHeight();
        var card = new Vector2( cell, picture.Y + line * 2 + 20 * s );
        for( var n = 0; n < shown.Count; n++ ) {
            var t = shown[n];
            if( n % columns != 0 ) ImGui.SameLine( 0, gap );
            ImGui.BeginGroup();
            var at = ImGui.GetCursorScreenPos();
            if( ImGui.InvisibleButton( $"##{t.Id}", card ) ) Choose( t );
            var hovered = ImGui.IsItemHovered();
            if( hovered ) Gui.SetTooltip( t.Help );
            var chosen = Chosen?.Id == t.Id;
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled( at, at + card, hovered ? 0xFF2D2E32u : 0xFF232325u, 8 * s );
            if( Dalamud.TextureProvider?.GetFromFile( t.Picture )?.GetWrapOrDefault() is { } wrap && wrap.Handle.Handle != 0 )
                draw.AddImageRounded( new ImTextureRef( null, wrap.Handle ), at, at + picture, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 8 * s, ImDrawFlags.RoundCornersTop );
            draw.PushClipRect( at, at + card - new Vector2( 8 * s, 0 ), true );
            draw.AddText( at + new Vector2( 10 * s, picture.Y + 7 * s ), 0xFFF2F2F2, Gui.T( t.Title ) );
            draw.AddText( at + new Vector2( 10 * s, picture.Y + 11 * s + line ), 0xFF96969A, Gui.T( t.Use ) );
            draw.PopClipRect();
            draw.AddRect( at, at + card, chosen ? ImGui.GetColorU32( Modern.Blue ) : 0xFF3A3A3Eu, 8 * s, 0, chosen ? 2.5f * s : 1 );
            ImGui.Dummy( new Vector2( 0, gap - ImGui.GetStyle().ItemSpacing.Y ) );
            ImGui.EndGroup();
        }
    }

    private void DrawSettings( float s ) {
        if( Chosen is not { } t ) return;
        if( Aside && Modern.Secondary( FontAwesomeIcon.ArrowLeft, "选别的模板¦Other templates" ) ) Place( false );
        Modern.Title( t.Title );
        Modern.Hint( t.Help );
        ImGui.Dummy( new Vector2( 0, 4 * s ) );

        Modern.Card( "##look", () => {
            Gui.ColorEdit3( "主色¦Main colour", ref Main, ImGuiColorEditFlags.NoInputs );
            ImGui.SameLine( 0, 18 * s );
            Gui.ColorEdit3( "辅色¦Second colour", ref Accent, ImGuiColorEditFlags.NoInputs );
            var field = ImGui.GetContentRegionAvail().X;
            Gui.TextDisabled( "大小¦Size" );
            ImGui.SetNextItemWidth( field );
            ImGui.SliderFloat( "##size", ref Size, EffectTemplates.SmallestSize, EffectTemplates.LargestSize, "%.2f ×", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp );
            Gui.TextDisabled( $"时长：{t.Frames * Length / 30:0.0} 秒¦Length: {t.Frames * Length / 30:0.0} s" );
            ImGui.SetNextItemWidth( field );
            ImGui.SliderFloat( "##length", ref Length, EffectTemplates.ShortestLength, Chosen?.Longest ?? EffectTemplates.LongestLength, "%.2f ×", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp );
            if( Modern.Secondary( FontAwesomeIcon.Undo, "恢复默认¦Defaults" ) ) (Main, Accent, Size, Length) = (t.Main, t.Accent, 1, 1);
        } );
        ImGui.Dummy( new Vector2( 0, 2 * s ) );

        Modern.Card( "##replaces", () => {
            Gui.TextDisabled( "替换游戏里的哪个特效（可不填）¦Game effect it replaces (optional)" );
            ImGui.SetNextItemWidth( ImGui.GetContentRegionAvail().X );
            Gui.InputTextWithHint( "##replaces", "vfx/….avfx", ref Replaces, 256 );
            if( Wrong() is { } why ) {
                ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
                Gui.TextWrapped( why );
                ImGui.PopStyleColor();
            }
            else Modern.Hint( "不填也行，导出模组时再填¦It can also be filled in when exporting the mod" );
        } );
        ImGui.Dummy( new Vector2( 0, 4 * s ) );

        var ready = ui.HasGameInstall && Wrong() == null;
        // At the side the usual next step is trying other settings on the one just made.
        var again = Aside ? Last : null;
        var wide = ImGui.GetContentRegionAvail().X;
        if( again != null ) {
            var pressed = Modern.Primary( FontAwesomeIcon.Sync, "按现在的设置重做¦Make it again like this", Modern.Blue, ready, wide );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "用新的颜色、大小、时长替换刚生成的特效；在那个特效里手动改过的内容会丢失¦Replaces the effect just made with one in these settings; changes made to it by hand are lost" );
            Spots.Mark( "template.make" );
            if( pressed ) Make( again );
            if( Modern.Secondary( FontAwesomeIcon.Plus, "另外再生成一个¦Make another one", ready ) ) Make( null );
        }
        else {
            var pressed = Modern.Primary( FontAwesomeIcon.Magic, "用这个模板生成¦Make this effect", Modern.Blue, ready, wide );
            Spots.Mark( "template.make" );
            if( pressed ) Make( null );
        }
        if( !ui.HasGameInstall ) Modern.Hint( "生成特效要读取游戏文件，请先在“界面 > 设置游戏目录”里选择游戏¦Making an effect reads game files: choose the game folder in View > Game Folder first" );
        if( Problem.Length > 0 ) {
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
            Gui.TextWrapped( Problem );
            ImGui.PopStyleColor();
        }
    }

    private string? Wrong() {
        var path = Replaces.Trim().ToLowerInvariant();
        if( path.Length == 0 || !ui.HasGameInstall ) return null;
        if( !path.EndsWith( ".avfx" ) ) return "应是 .avfx 结尾的游戏路径¦This should be a game path ending in .avfx";
        return VfxEditor.Dalamud.GameFileExists( path ) ? null : "游戏里没有这个特效¦The game has no such effect";
    }

    private void Make( (string Document, string Name)? before ) {
        if( Chosen is not { } t ) return;
        Problem = "";
        var made = ui.MakeTemplate( t.Id, new( Main, Accent, Size, Length, before?.Name, Replaces.Trim().ToLowerInvariant() ), before?.Document );
        if( made["ok"]?.GetValue<bool>() == true ) {
            Last = (made["data"]!["document"]!["id"]!.ToString(), made["data"]!["name"]!.ToString());
            if( !Aside ) Place( true );
        }
        else Problem = made["error"]?["message"]?.ToString() ?? "生成失败¦Failed";
    }
}
