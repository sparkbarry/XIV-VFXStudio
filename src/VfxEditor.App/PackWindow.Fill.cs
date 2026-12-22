using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// Files put into an option by hand: once it is known whose they are, the naming rules say which game path each replaces
internal sealed partial class PackWindow {
    private ModelSwap.Thing? FillFor;
    private string FillOption = "", FillKey = "";
    private string FillAsked = "";
    private Task<(ModelSwap.Thing? Thing, List<ModelSwap.Part> Parts)>? FillReading;
    private List<ModelSwap.Part> FillParts = [];
    private readonly Dictionary<ModPack.PackFile, ModelSwap.Place> FillPlaces = [];
    private readonly LocalFiles.Search FillSearch = new();

    private static bool Useful( string file ) => TexImport.Is( file ) || Path.GetExtension( file ).ToLowerInvariant() is ".mdl" or ".mtrl";
    private static string CalledOf( ModPack.PackFile file ) => file.From.Length > 0 ? file.From : file.Stored;

    /// <summary>A file as the pack keeps it: a picture that replaces a texture is made one.</summary>
    private static string Stored( string file, string path ) {
        if( TexImport.IsGame( path ) && !TexImport.IsGame( file ) && TexImport.Is( file ) )
            return ModPack.Keep( TexImport.Convert( file, path, global::VfxEditor.Dalamud.GameFileExists( path ) ? global::VfxEditor.Dalamud.DataManager.GetFile( path ).Data : null ), path );
        return ModPack.Keep( File.ReadAllBytes( file ), path.Length > 0 ? path : file );
    }

    private void Fill( ModPack.Option option ) {
        var open = option.Files.Where( f => f.GamePath.Length == 0 && Useful( CalledOf( f ) ) ).ToList();
        if( open.Count == 0 ) { FillOption = ""; return; }
        if( FillOption != option.Id ) (FillOption, FillFor, FillParts, FillKey, FillAsked) = (option.Id, null, [], "", "");
        // Asked again as files come in, but not once someone has said whose they are not
        var asked = string.Join( "|", option.Files.Select( f => f.Stored + f.GamePath ) );
        if( FillFor == null && FillAsked != asked && FillReading == null ) {
            // A name such as c0201e0002_top, or what the option has already, tells whose they are
            FillAsked = asked;
            var names = open.Select( CalledOf ).Concat( option.Files.Where( f => f.GamePath.StartsWith( "chara/" ) ).Select( f => f.GamePath ) ).ToList();
            ReadParts( () => names.Select( ModelSwap.Guess ).FirstOrDefault( t => t != null ) );
        }
        if( FillReading is { IsCompleted: true } read ) {
            FillReading = null;
            if( read.IsCompletedSuccessfully ) (FillFor, FillParts, FillKey) = (read.Result.Thing, read.Result.Parts, "");
        }
        var key = $"{FillFor?.Key}|{string.Join( "|", open.Select( f => f.Stored + f.From ) )}";
        if( FillFor != null && key != FillKey ) {
            FillKey = key;
            FillPlaces.Clear();
            // Two files may be the same inside, so they are told apart by their place in the list
            foreach( var (place, i) in ModelSwap.Match( FillParts, open.Select( ( _, i ) => $"{i}{Path.GetExtension( CalledOf( open[i] ) )}" ), n => CalledOf( open[int.Parse( Path.GetFileNameWithoutExtension( n ) )] ) ).Select( ( p, i ) => (p, i) ) ) FillPlaces[open[i]] = place;
        }
        Modern.Card( "##fill", () => {
            Modern.Hint( FontAwesomeIcon.Magic, FillFor == null ? $"有 {open.Count} 个文件还没填游戏路径。说一下它们属于哪件装备（或宠物、坐骑），就能按文件名自动填好¦{open.Count} files have no game path yet. Say which gear, minion or mount they are for, and their names fill it in" : $"有 {open.Count} 个文件还没填游戏路径，按文件名对应如下¦{open.Count} files have no game path yet; going by their names:", Modern.Blue );
            ImGui.Spacing();
            if( FillReading != null ) { Modern.Hint( FontAwesomeIcon.HourglassHalf, "正在读取它的模型、材质和贴图…¦Reading its models, materials and textures…" ); return; }
            if( FillFor == null ) {
                if( FillSearch.Draw( "搜装备、武器、宠物、坐骑的名字¦Name of gear, a weapon, a minion or a mount" ) is { } picked ) ReadParts( () => picked );
                return;
            }
            LocalFiles.Picture( FillFor, 30 * S );
            ImGui.SameLine();
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + ( 30 * S - ImGui.GetTextLineHeight() ) / 2 );
            ImGui.TextUnformatted( FillFor.Name );
            ImGui.SameLine( 0, 14 * S );
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() - ( ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() ) / 2 );
            if( Modern.Secondary( FontAwesomeIcon.ExchangeAlt, "不是这件¦Not this one" ) ) { FillFor = null; return; }
            ImGui.Spacing();
            var tall = Math.Min( open.Count, 7 ) * ImGui.GetFrameHeightWithSpacing() + 4 * S;
            if( ImGui.BeginChild( "##places", new Vector2( 0, tall ) ) ) foreach( var (file, i) in open.Select( ( f, i ) => (f, i) ) ) {
                if( !FillPlaces.TryGetValue( file, out var place ) ) continue;
                ImGui.PushID( i );
                var half = ImGui.GetContentRegionAvail().X * 0.45f;
                var known = place.Part != null || place.Race != null;
                ImGui.AlignTextToFramePadding();
                ImGui.PushStyleColor( ImGuiCol.Text, known ? Modern.Green : Modern.Amber );
                ImGui.TextUnformatted( ( known ? FontAwesomeIcon.Check : FontAwesomeIcon.Question ).ToIconString() );
                ImGui.PopStyleColor();
                ImGui.SameLine( 24 * S );
                var at = ImGui.GetCursorScreenPos();
                ImGui.PushClipRect( at, at + new Vector2( half - 34 * S, ImGui.GetFrameHeight() ), true );
                ImGui.TextUnformatted( Path.GetFileName( CalledOf( file ) ) );
                ImGui.PopClipRect();
                ImGui.SameLine( half );
                if( LocalFiles.Choose( "##what", CalledOf( file ), place, FillParts, Math.Min( 360 * S, ImGui.GetContentRegionAvail().X ) ) is { } chosen ) FillPlaces[file] = chosen;
                ImGui.PopID();
            }
            ImGui.EndChild();
            var twice = FillPlaces.Where( p => p.Value.Part != null ).GroupBy( p => p.Value.Part!.Path ).Any( g => g.Count() > 1 );
            if( twice ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, "有两个文件选了同一项，只能留一个¦Two files are given the same place; only one can have it", Modern.Amber );
            ImGui.Spacing();
            var ready = open.Count( f => FillPlaces.TryGetValue( f, out var p ) && ( p.Part != null || p.Race != null ) );
            if( Modern.Primary( FontAwesomeIcon.Check, ready > 0 ? $"填好这 {ready} 个¦Fill in these {ready}" : "填好¦Fill in", Modern.Blue, ready > 0 && !twice && Working == null ) ) FillIn( option, FillFor );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "PNG、DDS 等图片会转成游戏用的 .tex；整件模型会带上种族设置¦Pictures such as PNG and DDS become the game's .tex; a whole model brings its race settings" );
            Modern.Flow( "命名…¦Names…", true );
            if( LocalFiles.Rules() ) FillKey = "";
        }, 0, Modern.Blue );
        ImGui.Spacing();
    }

    private void ReadParts( Func<ModelSwap.Thing?> which ) {
        FillReading = Task.Run( () => { var thing = which(); return (thing, thing == null ? [] : ModelSwap.Parts( thing )); } );
    }

    private void FillIn( ModPack.Option option, ModelSwap.Thing thing ) {
        var id = option.Id;
        var chosen = FillPlaces.Where( p => p.Value.Part != null || p.Value.Race != null ).Select( p => (p.Key.Stored, p.Key.From, p.Value) ).ToList();
        List<(string From, string Was, string Path, string Stored)> made = [];
        List<ModelSwap.Swap> models = [];
        List<string> failed = [], notes = [];
        Run( "正在填写…¦Filling in…", () => {
            foreach( var (stored, from, place) in chosen ) {
                try {
                    // The original has its materials beside it; the copy in the pack does as well when that is gone
                    var file = ModPack.PathOf( stored );
                    if( place.Part != null ) {
                        made.Add( (from, stored, place.Part.Path, ModPack.Keep( ModelSwap.Convert( place.Part, file ), place.Part.Path )) );
                        var (along, missing) = ModelSwap.Along( thing, place.Part, File.Exists( from ) ? from : file );
                        foreach( var (path, data) in along ) made.Add( (from, stored, path, ModPack.Keep( data, path )) );
                        notes.AddRange( missing );
                    }
                    else {
                        var model = ModelSwap.Prepare( thing, File.Exists( from ) ? from : file, place.Race );
                        models.Add( model );
                        notes.AddRange( model.Notes.Where( n => n.StartsWith( "没有找到" ) ) );
                        foreach( var (path, data) in model.Files ) made.Add( (from, stored, path, ModPack.Keep( data, path )) );
                    }
                }
                catch( Exception e ) { failed.Add( e is ArgumentException ? e.Message : $"{Path.GetFileName( from )}：{e.Message}¦{Path.GetFileName( from )}: {e.Message}" ); }
                Progress += 1f / chosen.Count;
            }
        }, () => Change( () => {
            if( Pack.Find( id ) is not { } to ) return;
            // What was given for a place itself goes before what only came along with a model
            foreach( var (from, was, path, stored) in made.OrderBy( m => Path.GetExtension( m.Path ) == Path.GetExtension( m.Was ) || TexImport.Is( m.Was ) ? 0 : 1 ).DistinctBy( m => m.Path ).ToList() ) {
                to.Files.RemoveAll( f => f.GamePath == path );
                if( to.Files.Find( f => f.GamePath.Length == 0 && f.Stored == was && f.From == from ) is { } row ) (row.GamePath, row.Stored, row.FromMod) = (path, stored, false);
                else to.Files.Add( new() { GamePath = path, Stored = stored, From = from } );
            }
            foreach( var model in models ) {
                foreach( var old in to.Settings.Where( s => ModelSwap.About( model, s ) ).ToList() ) old.Remove();
                foreach( var setting in model.Settings ) to.Settings.Add( setting.DeepClone() );
            }
            if( failed.Count > 0 ) Say( string.Join( "\n", failed.Select( Plain ) ), true );
            else Say( $"填好了 {chosen.Count} 个文件{( made.Count > chosen.Count ? $"，连同模型用到的材质共 {made.Count} 个" : "" )}¦{chosen.Count} files filled in{( made.Count > chosen.Count ? $"; {made.Count} with the materials the model needs" : "" )}" );
            if( notes.Count > 0 ) Say( string.Join( "\n", notes.Distinct().Select( Plain ) ), true );
        } ) );
    }
}
