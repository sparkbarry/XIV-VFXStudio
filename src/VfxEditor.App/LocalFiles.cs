using System.Numerics;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;
using Thing = VfxEditor.Standalone.Core.ModelSwap.Thing;

namespace VfxEditor.App;

/// <summary>What the pages that take files of one's own share: names for parts, the naming rules, looking up a thing.</summary>
internal static unsafe class LocalFiles {
    private static float S => ImGuiHelpers.GlobalScale;

    /// <summary>Small buttons side by side, one of them on; they wrap when there is no room.</summary>
    public static int Pills( string id, string[] names, int on ) {
        ImGui.PushID( id );
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 5 * S );
        ImGui.PushStyleVar( ImGuiStyleVar.ItemSpacing, new Vector2( 3, 3 ) * S );
        for( var i = 0; i < names.Length; i++ ) {
            var width = ImGui.CalcTextSize( Gui.T( names[i] ) ).X + 18 * S;
            if( i > 0 ) Modern.Flow( width );
            ImGui.PushStyleColor( ImGuiCol.Button, i == on ? Gui.Accent : new Vector4( 1, 1, 1, 0.06f ) );
            if( ImGui.Button( $"{Gui.T( names[i] )}###{i}", new Vector2( width, 0 ) ) ) on = i;
            ImGui.PopStyleColor();
        }
        ImGui.PopStyleVar( 2 );
        ImGui.PopID();
        return on;
    }

    /// <summary>The icon the game has for something, or a plain one.</summary>
    public static void Picture( Thing? t, float side ) {
        var wrap = t is { Icon: > 0 } ? global::VfxEditor.Dalamud.TextureProvider.GetFromGameIcon( t.Icon ).GetWrapOrDefault() : null;
        if( wrap != null && wrap.Handle != IntPtr.Zero ) ImGui.Image( new ImTextureRef( null, wrap.Handle ), new Vector2( side ) );
        else Box( t == null ? FontAwesomeIcon.Question : t.Creature ? FontAwesomeIcon.Paw : FontAwesomeIcon.Cube, side );
    }

    public static void Box( FontAwesomeIcon icon, float side, Vector4? colour = null ) {
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( at, at + new Vector2( side ), ImGui.GetColorU32( new Vector4( 1, 1, 1, 0.06f ) ), 5 * S );
        var text = icon.ToIconString();
        draw.AddText( at + ( new Vector2( side ) - ImGui.CalcTextSize( text ) ) / 2, colour is { } c ? ImGui.GetColorU32( c ) : ImGui.GetColorU32( ImGuiCol.TextDisabled ), text );
        ImGui.Dummy( new Vector2( side ) );
    }

    public static string RaceName( string race ) => race.Length == 0 ? "所有种族¦every race" : NameRules.All.Find( r => r.Id == race )?.Name ?? race;

    public static string RoleName( string role ) => role switch {
        "model" => "模型¦Model", "material" => "材质¦Material", "other" => "其他贴图¦Other texture",
        _ => NameRules.All.Find( r => r.Id == role )?.Name ?? role,
    };

    private static string Join( string a, string between, string b ) => $"{a.Split( '¦' )[0]}{between}{b.Split( '¦' )[0]}¦{a.Split( '¦' )[^1]}{between}{b.Split( '¦' )[^1]}";

    /// <summary>"颜色（漫反射）", and which one when there are more: "模型 · 人族女".</summary>
    public static string Label( ModelSwap.Part part, IEnumerable<ModelSwap.Part> all ) =>
        part.Race.Length > 0 ? Join( RoleName( part.Role ), " · ", RaceName( part.Race ) )
        : all.Count( p => p.Role == part.Role ) > 1 ? Join( RoleName( part.Role ), " · ", part.Name ) : RoleName( part.Role );

    public static string Label( ModelSwap.Place place, IEnumerable<ModelSwap.Part> all ) =>
        place.Part != null ? Label( place.Part, all ) : place.Race != null ? Join( "整件模型¦Whole model", " · ", RaceName( place.Race ) ) : "选它是哪一个…¦Pick which one it is…";

    /// <summary>A box to say what a file is, when its name did not or was wrong.</summary>
    public static ModelSwap.Place? Choose( string id, string file, ModelSwap.Place place, List<ModelSwap.Part> parts, float width ) {
        ModelSwap.Place? chosen = null;
        var open = place.Part == null && place.Race == null;
        ImGui.SetNextItemWidth( width );
        if( open ) ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
        var shown = ImGui.BeginCombo( id, Gui.T( Label( place, parts ) ) );
        if( open ) ImGui.PopStyleColor();
        if( !shown ) return null;
        if( file.EndsWith( ".mdl", StringComparison.OrdinalIgnoreCase ) && parts.Any( p => p.Race.Length > 0 ) )
            foreach( var race in new[] { "", "c0101", "c0201" } ) if( Gui.Selectable( $"{Label( new ModelSwap.Place( place.File, null, race ), parts )}###w{race}", place.Part == null && place.Race == race ) ) chosen = new( place.File, null, race );
        foreach( var part in parts.Where( p => ModelSwap.Fits( p, file ) ) ) if( Gui.Selectable( $"{Label( part, parts )}###{part.Path}", place.Part?.Path == part.Path ) ) chosen = new( place.File, part );
        if( Gui.Selectable( "先不填¦Leave it", open ) ) chosen = new( place.File, null );
        ImGui.EndCombo();
        return chosen;
    }

    // ===== The naming rules =====

    /// <summary>A button that opens the rules; true when one was changed.</summary>
    public static bool Rules() {
        if( Modern.Secondary( FontAwesomeIcon.Tags, "命名规则…¦Naming rules…" ) ) ImGui.OpenPopup( "##rules" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "文件名里有什么字，就当成什么贴图或哪个种族的模型¦What in a file's name makes it which texture, or which race's model" );
        ImGui.SetNextWindowSize( new Vector2( 480, 0 ) * S );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 14, 12 ) * S );
        var open = ImGui.BeginPopup( "##rules" );
        ImGui.PopStyleVar();
        if( !open ) return false;
        var changed = false;
        Gui.TextUnformatted( "贴图：看文件名的结尾¦Textures: how the name ends" );
        Modern.Hint( "例如 外套-D.png 是颜色贴图，外套_N_2k.png 是法线。用逗号分开，大小写都行；尺寸和版本号会跳过¦shirt-D.png is colour, shirt_N_2k.png a normal map. Separate with commas; case, sizes and version numbers do not matter" );
        ImGui.Spacing();
        void Row( NameRules.Rule rule ) {
            ImGui.PushID( rule.Id );
            ImGui.AlignTextToFramePadding();
            Gui.TextUnformatted( rule.Name );
            ImGui.SameLine( 150 * S );
            ImGui.SetNextItemWidth( -1 );
            var words = Typing == rule.Id ? Typed : string.Join( ", ", rule.Words );
            if( ImGui.InputText( "##words", ref words, 400 ) ) (Typing, Typed) = (rule.Id, words);
            if( ImGui.IsItemDeactivatedAfterEdit() ) { NameRules.Set( rule, Typed ); Typing = ""; changed = true; }
            ImGui.PopID();
        }
        foreach( var rule in NameRules.All.Where( r => !r.Race ).ToList() ) Row( rule );
        ImGui.Spacing();
        Gui.TextUnformatted( "模型：名字里有这些字，就是给这个种族的¦Models: a word anywhere in the name says the race" );
        Modern.Hint( "例如 裙子_女.mdl。名字里有 c0201 这样的编号时以编号为准；都没有就给所有种族¦dress_female.mdl. A code such as c0201 counts first; with neither, the model is for every race" );
        ImGui.Spacing();
        foreach( var rule in NameRules.All.Where( r => r.Race ).Take( 2 ).ToList() ) Row( rule );
        if( Gui.CollapsingHeader( "其他种族¦Other races" ) ) {
            if( ImGui.BeginChild( "##races", new Vector2( 0, 190 * S ) ) ) foreach( var rule in NameRules.All.Where( r => r.Race ).Skip( 2 ).ToList() ) Row( rule );
            ImGui.EndChild();
        }
        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.Undo, "恢复默认规则¦Default rules" ) ) { NameRules.Set( null, "" ); Typing = ""; changed = true; }
        ImGui.EndPopup();
        return changed;
    }
    private static string Typing = "", Typed = "";

    // ===== Looking up a thing =====

    /// <summary>A search box over everything with a model, with what it finds below.</summary>
    public sealed class Search {
        private string Query = "", For = "\0";
        private List<Thing> Found = [];
        private Task<List<Thing>>? Reading;

        public Thing? Draw( string hint, bool focus = false ) {
            Reading ??= Task.Run( ModelSwap.All );
            if( focus ) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth( -1 );
            var enter = Gui.InputTextWithHint( "##thing", Reading.IsCompleted ? hint : "正在读取游戏里的列表…¦Reading the game's lists…", ref Query, 64, ImGuiInputTextFlags.EnterReturnsTrue );
            if( !Reading.IsCompletedSuccessfully || Query.Trim().Length == 0 ) return null;
            if( For != Query ) {
                For = Query;
                var words = Query.Trim().Split( ' ', StringSplitOptions.RemoveEmptyEntries );
                Found = [.. Reading.Result.Where( t => words.All( w => t.Name.Contains( w, StringComparison.OrdinalIgnoreCase ) || t.About.Contains( w ) || t.Code == w ) ).OrderBy( t => t.Kind == "monster" ).ThenByDescending( t => t.Name.StartsWith( words[0], StringComparison.OrdinalIgnoreCase ) ).Take( 60 )];
            }
            if( Found.Count == 0 ) { Modern.Hint( FontAwesomeIcon.InfoCircle, "没有这个名字。试试只输入其中几个字¦Nothing by that name. Try just a part of it" ); return null; }
            Thing? picked = enter ? Found[0] : null;
            var side = 26 * S;
            ImGui.BeginChild( "##found", new Vector2( 0, Math.Min( Found.Count, 5 ) * ( side + ImGui.GetStyle().ItemSpacing.Y ) + 8 * S ) );
            foreach( var (t, i) in Found.Select( ( t, i ) => (t, i) ) ) {
                ImGui.PushID( i );
                var at = ImGui.GetCursorPos();
                if( ImGui.Selectable( "##t", false, ImGuiSelectableFlags.AllowOverlap, new Vector2( 0, side ) ) ) picked = t;
                var after = ImGui.GetCursorPos();
                ImGui.SetCursorPos( at );
                LocalFiles.Picture( t, side );
                ImGui.SameLine();
                ImGui.SetCursorPosY( at.Y + ( side - ImGui.GetTextLineHeight() ) / 2 );
                ImGui.TextUnformatted( t.Name );
                ImGui.SameLine();
                ImGui.SetCursorPosY( at.Y + ( side - ImGui.GetTextLineHeight() ) / 2 );
                Gui.TextDisabled( t.About.Length > 0 ? t.About : ModelSwap.Kinds.First( k => k.Id == t.Kind ).Name );
                ImGui.SetCursorPos( after );
                ImGui.PopID();
            }
            ImGui.Dummy( Vector2.Zero );
            ImGui.EndChild();
            if( picked != null ) Query = "";
            return picked;
        }
    }

    /// <summary>Small pictures of textures, read beside the drawing.</summary>
    public sealed class Thumbs {
        private readonly Dictionary<string, (object Data, Task<(int W, int H, byte[] Rgba)> Read, IDalamudTextureWrap? Wrap)> Known = [];

        public IDalamudTextureWrap? Of( string path, byte[] data ) => Of( path, data, () => TexImport.Picture( data, 256 ) );

        /// <summary>A picture on the disk, read again when it is saved.</summary>
        public IDalamudTextureWrap? OfFile( string file ) => Of( file, ModelSwap.TimeOf( file ), () => TexImport.Glance( file, File.ReadAllBytes( file ), 256 ) );

        /// <param name="data">What the picture is made from; another one is read anew.</param>
        public IDalamudTextureWrap? Of( string path, object data, Func<(int Width, int Height, byte[] Rgba)> read ) {
            if( !Known.TryGetValue( path, out var one ) || !Equals( one.Data, data ) ) {
                one.Wrap?.Dispose();
                Known[path] = one = (data, Task.Run( () => {
                    var picture = read();
                    // Its alpha is seldom opacity; shown it would hide the rest
                    for( var i = 3; i < picture.Rgba.Length; i += 4 ) picture.Rgba[i] = 255;
                    return picture;
                } ), null);
            }
            if( one.Wrap == null && one.Read.IsCompletedSuccessfully ) {
                var (w, h, rgba) = one.Read.Result;
                Known[path] = one = one with { Wrap = global::VfxEditor.Dalamud.TextureProvider.CreateFromRaw( RawImageSpecification.Rgba32( w, h ), rgba ) };
            }
            return one.Wrap;
        }

        public void Clear() {
            foreach( var one in Known.Values ) one.Wrap?.Dispose();
            Known.Clear();
        }
    }
}
