using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// The page for files of one's own: every part of the thing in a row, each to be given another file
internal sealed unsafe partial class ModelSwapWindow {
    private bool Local;
    private readonly NewModelPanel New;
    private List<ModelSwap.Part> Parts = [];
    private Task<List<ModelSwap.Part>>? Listing;
    private string ListedFor = "";
    private readonly LocalFiles.Thumbs Small = new();

    private sealed record Ready( ModelSwap.Thing For, List<(string Path, string File, byte[] Data, Dictionary<string, byte[]> Along)> Files, List<ModelSwap.Swap> Models, List<string> Same, List<string> Failed );
    private Task<Ready>? Converting;
    private bool Watched;
    private readonly List<string> Dropped = [];
    private readonly List<string> Held = []; // new models that wait until it is said what they are for
    private List<string> Later = []; // pictures that wait for the materials that came with them
    private List<ModelSwap.Place> Unplaced = [];
    private ModelSwap.Part? HoveredPart, DroppedOn;
    private int HoveredFrame;
    private double WatchedAt;

    private static bool Useful( string file ) => GearImport.Is( file ) || TexImport.Is( file ) || Path.GetExtension( file ).ToLowerInvariant() is ".mdl" or ".mtrl";

    /// <summary>A file or folder dropped on the window.</summary>
    public bool TakeDrop( string path ) {
        if( !IsOpen || ImGui.GetFrameCount() - HoveredFrame > 3 ) return false;
        var files = Directory.Exists( path ) ? [.. Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories ).Where( Useful )] : Useful( path ) ? new List<string> { path } : [];
        if( files.Count == 0 ) return false;
        Dropped.AddRange( files );
        DroppedOn = HoveredPart;
        return true;
    }

    /// <summary>A model sent from elsewhere, such as Blender: as if it had been dropped on the window. It waits when nothing is picked yet.</summary>
    public void Receive( string file ) {
        (IsOpen, DroppedOn) = (true, null);
        Held.Clear();
        Dropped.Add( file );
    }

    /// <summary>What was dropped since the last frame, all at once.</summary>
    private void TakeDropped() {
        if( Held.Count > 0 && Target != null ) { Dropped.InsertRange( 0, Held ); Held.Clear(); }
        if( Dropped.Count == 0 || Reading?.IsCompletedSuccessfully != true ) return;
        if( Target == null ) {
            if( Dropped.Select( ModelSwap.Guess ).FirstOrDefault( t => t != null ) is not { } thing ) {
                Status = "先选要改的装备，再把文件拖进来。文件名像 c0201e0002_top.mdl 这样时能自己认出来¦Pick what to change first, then drop the files. Names such as c0201e0002_top.mdl say it themselves";
                if( Dropped.FindLast( GearImport.Is ) is { } model ) {
                    Held.Clear();
                    Held.AddRange( Dropped.Where( f => f == model || !GearImport.Is( f ) ) );
                    Status = $"{Path.GetFileName( model )} 收到了。选一件要换成它的装备¦{Path.GetFileName( model )} is here. Pick the gear it is to stand in for";
                }
                Dropped.Clear();
                return;
            }
            (Kind, SourceKind, Query) = (thing.Kind, thing.Kind, "");
            Choose( thing );
        }
        Local = true;
        if( Busy || Parts.Count == 0 ) { Refresh(); return; }
        List<string> files = [.. Dropped];
        Dropped.Clear();
        if( New.IsOpen ) { New.Take( files ); return; }
        Give( files, files.Count == 1 && DroppedOn != null && ModelSwap.Fits( DroppedOn, files[0] ) ? DroppedOn : null ); // a picture that lands on a model goes by its name
    }

    private bool Busy => New.Working || Converting != null || Working != null || Listing != null;

    private void Refresh() {
        if( Target is not { } thing || Listing != null || ListedFor == thing.Key && Parts.Count > 0 ) return;
        if( ListedFor != thing.Key ) { Parts = []; Unplaced = []; }
        ListedFor = thing.Key;
        Listing = Task.Run( () => ModelSwap.Parts( thing ) );
    }

    private void Give( List<string> files, ModelSwap.Part? on = null ) {
        Status = "";
        if( on == null && files.Find( GearImport.Is ) is { } model ) {
            if( files.Count( GearImport.Is ) > 1 ) Status = $"一次放一个新模型，先用 {Path.GetFileName( model )}¦One new model at a time; {Path.GetFileName( model )} goes first";
            New.Start( Target!, model, [.. files.Where( f => !GearImport.Is( f ) )] );
            return;
        }
        if( on != null && files is [var one] && !ModelSwap.Fits( on, one ) ) { Status = $"{Path.GetFileName( one )} 不能放在这一行¦{Path.GetFileName( one )} does not go there"; return; }
        // Models and materials first: they say which textures there are
        var first = on == null ? files.Where( f => !TexImport.Is( f ) ).ToList() : [];
        if( first.Count > 0 ) { Later = [.. files.Except( first )]; files = first; }
        var places = on != null ? [new( files[0], on )] : ModelSwap.Match( Parts, files );
        Unplaced.RemoveAll( u => files.Contains( u.File ) );
        Unplaced.AddRange( places.Where( p => p.Part == null && p.Race == null ) );
        Work( [.. places.Where( p => p.Part != null || p.Race != null )], on == null );
    }

    private void Work( List<ModelSwap.Place> places, bool skipSame, bool watched = false ) {
        if( places.Count == 0 || Target is not { } thing ) return;
        Watched = watched;
        Converting = Task.Run( () => {
            Ready ready = new( thing, [], [], [], [] );
            Parallel.ForEach( places, new ParallelOptions { MaxDegreeOfParallelism = 3 }, place => {
                try {
                    if( place.Part == null ) { var model = ModelSwap.Prepare( thing, place.File, place.Race ); lock( ready ) ready.Models.Add( model ); return; }
                    if( skipSame && ModelSwap.Same( place.Part, place.File ) ) { lock( ready ) ready.Same.Add( place.File ); return; }
                    var data = ModelSwap.Convert( place.Part, place.File );
                    var along = ModelSwap.Along( thing, place.Part, place.File ).Files;
                    lock( ready ) ready.Files.Add( (place.Part.Path, place.File, data, along) );
                }
                catch( Exception e ) { lock( ready ) ready.Failed.Add( e is ArgumentException ? e.Message : $"{Path.GetFileName( place.File )}：{e.Message}¦{Path.GetFileName( place.File )}: {e.Message}" ); }
            } );
            return ready;
        } );
    }

    private void FinishLocal() {
        if( Listing is { IsCompleted: true } listed ) {
            Listing = null;
            if( listed.IsCompletedSuccessfully ) Parts = listed.Result;
            else { Status = $"没有读到它的文件：{listed.Exception!.InnerException!.Message}¦Its files could not be read: {listed.Exception.InnerException.Message}"; Later.Clear(); }
            if( Later.Count > 0 && Parts.Count > 0 && Converting == null ) { var files = Later; Later = []; Give( files ); }
        }
        if( Converting is not { IsCompleted: true } done ) return;
        Converting = null;
        if( !done.IsCompletedSuccessfully ) { if( done.IsFaulted ) Status = done.Exception!.InnerException!.Message; return; }
        // They belong to the gear they were given for, though another may have been chosen meanwhile
        var (ready, thing, more) = (done.Result, done.Result.For, Later.Count > 0);
        var here = thing == Target;
        if( !here && more ) {
            Status = $"有 {Later.Count} 张贴图没有换到 {thing.Name} 上，因为中途换了一件；选回它再拖一次¦{Later.Count} pictures were not put on {thing.Name}, as another piece was chosen meanwhile; go back to it and drop them again";
            Later = [];
        }
        foreach( var model in ready.Models ) {
            var old = MadeFor( thing );
            ModelSwap.Add( model );
            if( old != null ) ModelSwap.Carry( old, model );
        }
        // What was given for a place itself goes over what came with a model
        foreach( var (path, file, data, along) in ready.Files.OrderBy( f => !f.Path.EndsWith( ".mdl" ) ) ) ModelSwap.Put( thing, path, file, data, along );
        if( ready.Failed.Count > 0 ) Status = string.Join( "\n", ready.Failed.Select( f => Gui.T( f ) ) );
        var count = ready.Files.Count + ready.Models.Count;
        if( count > 0 ) {
            Toasts.Show( Gui.T( Watched ? $"{Path.GetFileName( ready.Files.Select( f => f.File ).Concat( ready.Models.Select( m => m.File ) ).First() )} 有改动，已更新¦{Path.GetFileName( ready.Files.Select( f => f.File ).Concat( ready.Models.Select( m => m.File ) ).First() )} changed; updated" : $"换上了 {count} 个文件{( ready.Same.Count > 0 ? $"，{ready.Same.Count} 个没有改动" : "" )}¦{count} files put in place{( ready.Same.Count > 0 ? $"; {ready.Same.Count} are unchanged" : "" )}" ) );
            if( here ) Look( thing );
        }
        else if( here && ready.Failed.Count == 0 && ready.Same.Count > 0 && !more ) Status = $"这 {ready.Same.Count} 个文件和现在的一样，没有要换的¦These {ready.Same.Count} files are what is there already";
        if( here && ( count > 0 || more ) ) { ListedFor = ""; var keep = (Parts, Unplaced); Refresh(); (Parts, Unplaced) = keep; }
    }

    /// <summary>A model from Blender is ready to be put in place.</summary>
    private void Placed( ModelSwap.Swap swap, bool watched ) {
        var old = MadeFor( swap.Target );
        ModelSwap.Add( swap );
        if( old != null ) ModelSwap.Carry( old, swap );
        (Local, ListedFor, Status) = (true, "", "");
        Toasts.Show( Gui.T( watched ? $"{Path.GetFileName( swap.File )} 有改动，已更新¦{Path.GetFileName( swap.File )} changed; updated" : $"{Path.GetFileName( swap.File )} 换上了，满意就“存为选项”¦{Path.GetFileName( swap.File )} is in place; keep it with \"Save as option\"" ) );
        if( Target?.Key == swap.Target.Key ) Look( swap.Target );
    }

    /// <summary>A file saved again in another program is read again.</summary>
    private void Watch() {
        if( Busy || New.IsOpen || Target is not { } thing || MadeFor( thing ) is not { } made || ImGui.GetTime() - WatchedAt < 1 ) return;
        WatchedAt = ImGui.GetTime();
        bool Changed( string file, DateTime time ) => file.Length > 0 && ModelSwap.TimeOf( file ) is var now && now != default && now != time && DateTime.UtcNow - now > TimeSpan.FromSeconds( 0.7 );
        if( made.Import != null && Changed( made.File, made.FileTime ) ) { made.FileTime = ModelSwap.TimeOf( made.File ); New.Again( made ); return; }
        if( Changed( made.File, made.FileTime ) ) { made.FileTime = ModelSwap.TimeOf( made.File ); Work( [new( made.File, null, made.FileRace )], false, true ); return; }
        var changed = made.Local.Where( l => l.Key.EndsWith( ".mdl" ) == l.Value.File.EndsWith( ".mdl", StringComparison.OrdinalIgnoreCase ) && Changed( l.Value.File, l.Value.Time ) ).ToList();
        if( changed.Count == 0 || Parts.Count == 0 ) return;
        foreach( var (path, local) in changed ) made.Local[path] = (local.File, ModelSwap.TimeOf( local.File ));
        Work( [.. changed.Select( c => new ModelSwap.Place( c.Value.File, Parts.Find( p => p.Path == c.Key ) ) ).Where( p => p.Part != null )], false, true );
    }

    private void DrawLocal() {
        Refresh();
        var thing = Target!;
        var made = MadeFor( thing );
        if( New.IsOpen && New.For?.Key != thing.Key ) New.Close();
        if( New.IsOpen ) { New.Draw(); return; }
        if( made != null ) {
            Modern.Card( "##done", () => {
                var row = ImGui.GetCursorPosY();
                ImGui.SetCursorPosY( row + 6 * S - ImGui.GetStyle().FramePadding.Y );
                var before = LocalFiles.Pills( "compare", ["换后¦After", "换前¦Before"], Before ? 1 : 0 ) == 1;
                if( before != Before ) Look( thing, before );
                ImGui.SameLine( 0, 14 * S );
                ImGui.SetCursorPosY( row );
                if( Modern.Primary( FontAwesomeIcon.Save, "存为选项¦Save as option", Modern.Blue ) ) saveOption();
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "放进模组，成为一个可选的款式（Ctrl+D）¦Put it into the mod as a variant (Ctrl+D)" );
                if( made.Import != null ) {
                    Modern.Flow( "模型设置…¦Model settings…", true );
                    if( ImGui.GetCursorPosY() < row + 12 * S ) ImGui.SetCursorPosY( row );
                    if( Modern.Secondary( FontAwesomeIcon.SlidersH, "模型设置…¦Model settings…", !Busy ) ) New.Edit( made );
                    if( ImGui.IsItemHovered() ) Gui.SetTooltip( "重新指定材质、贴图和骨骼¦Choose its materials, pictures and bones again" );
                }
                Modern.Flow( "全部换回原版¦All back as it was", true );
                if( ImGui.GetCursorPosY() < row + 12 * S ) ImGui.SetCursorPosY( row );
                if( Modern.Secondary( FontAwesomeIcon.Undo, "全部换回原版¦All back as it was" ) ) { Undo( made ); ListedFor = ""; }
            }, 0, Modern.Green );
            ImGui.Spacing();
        }
        if( Modern.Primary( FontAwesomeIcon.Cube, "放入新模型…¦New model…", made == null ? Modern.Blue : new Vector4( 0.27f, 0.29f, 0.33f, 1 ), !Busy ) && NativeDialogs.OpenFile( owner, "Blender 导出的模型（glTF、FBX）¦A model from Blender (glTF, FBX)", GearImport.Patterns ) is { Length: > 0 } fresh ) Give( [fresh] );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "自己做的衣服、武器或配饰：.glb、.gltf 或 .fbx¦Gear you made yourself: .glb, .gltf or .fbx" );
        Modern.Flow( "选文件…¦Choose files…", true );
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "选文件…¦Choose files…", !Busy ) && NativeDialogs.OpenFiles( owner, "图片、材质、模型¦Pictures, materials, models", TexImport.Patterns + ";*.mtrl;*.mdl;" + GearImport.Patterns ) is { Count: > 0 } picked ) Give( picked );
        Modern.Flow( "全部导出…¦Take files out…", true );
        if( Modern.Secondary( FontAwesomeIcon.FileExport, "全部导出…¦Take files out…", !Busy && Parts.Count > 0 ) && NativeDialogs.OpenFolder( owner, "把模型、材质和贴图（.png）放到哪个文件夹¦Folder for the models, materials and textures (.png)" ) is { } folder ) {
            var parts = Parts;
            Toasts.Show( Gui.T( $"正在导出 {parts.Count} 个文件…¦Taking {parts.Count} files out…" ) );
            Task.Run( () => ModelSwap.Export( parts, folder ) ).ContinueWith( t => Told = t.IsFaulted ? $"没有导出完：{t.Exception!.InnerException!.Message}¦Not all were taken out: {t.Exception.InnerException.Message}" : $"已导出 {t.Result} 个文件。改好后把整个文件夹拖回来，没改过的会跳过¦{t.Result} files taken out. Edit them and drop the folder back; what is untouched is skipped" );
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "贴图存成 .png，改完直接拖回来就能换上¦Textures become .png; edit them and drop them back" );
        Modern.Flow( "命名…¦Names…", true );
        if( LocalFiles.Rules() && Unplaced.Count > 0 ) { List<string> again = [.. Unplaced.Select( u => u.File )]; Unplaced.Clear(); Give( again ); }
        if( Told is { } told ) { Told = null; Toasts.Show( Gui.T( told ) ); }
        Modern.Hint( "把图片、.mtrl、.mdl 或新做的 .glb、.fbx 拖进来，会按文件名自动对应；拖到某一行上就只换那一行。换上后在别的软件里再保存，这里会自动更新¦Drop pictures, .mtrl, .mdl or a new .glb or .fbx here: names decide where they go; dropped on a row they replace that one. Saved again in another program, they update by themselves" );
        ImGui.Spacing();

        foreach( var place in Unplaced.ToList() ) {
            ImGui.PushID( place.File );
            ImGui.AlignTextToFramePadding();
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
            ImGui.TextUnformatted( FontAwesomeIcon.Question.ToIconString() );
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.TextUnformatted( Path.GetFileName( place.File ) );
            ImGui.SameLine();
            ImGui.SetCursorPosX( Math.Max( ImGui.GetCursorPosX(), ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 260 * S ) );
            if( LocalFiles.Choose( "##what", place.File, place, Parts, 220 * S ) is { } chosen ) { Unplaced.Remove( place ); Work( [.. new[] { chosen }.Where( c => c.Part != null || c.Race != null )], false ); }
            ImGui.SameLine();
            if( Modern.Icon( FontAwesomeIcon.Times, "不用这个文件¦Leave this file out", "no" ) ) Unplaced.Remove( place );
            ImGui.PopID();
        }
        if( Unplaced.Count > 0 ) ImGui.Spacing();

        if( Parts.Count == 0 ) { if( Listing != null ) Modern.Hint( FontAwesomeIcon.HourglassHalf, "正在读取它的模型、材质和贴图…¦Reading its models, materials and textures…" ); else Modern.Hint( FontAwesomeIcon.InfoCircle, "它没有可以换的文件¦It has no files to replace" ); return; }
        HoveredPart = null;
        var others = ModelSwap.Swaps.Count( s => s.Target.Key != thing.Key );
        var keep = others == 0 ? 0 : ( Math.Min( others, 4 ) + 1.6f ) * ImGui.GetFrameHeightWithSpacing();
        var notes = made?.Notes.Take( 3 ).ToList() ?? [];
        keep += notes.Count * ImGui.GetTextLineHeightWithSpacing() * 2.2f;
        if( ImGui.BeginChild( "##parts", new Vector2( 0, Math.Max( 240 * S, ImGui.GetContentRegionAvail().Y - keep - 4 * S ) ), ImGuiChildFlags.Borders ) ) {
            var group = "";
            foreach( var part in Parts.ToList() ) {
                var title = part.Picture ? "贴图¦Textures" : part.Role == "material" ? "材质¦Materials" : "模型¦Models";
                if( title != group ) { if( group.Length > 0 ) ImGui.Spacing(); Gui.TextDisabled( group = title ); }
                PartRow( part, made );
            }
        }
        ImGui.EndChild();
        foreach( var note in notes ) Note( note );
    }
    private string? Told;

    private static void Note( string note ) => Modern.Hint( note.Contains( "也会一起变" ) || note.StartsWith( "模型是给" ) ? FontAwesomeIcon.InfoCircle : FontAwesomeIcon.ExclamationTriangle, note, note.Contains( "也会一起变" ) || note.StartsWith( "模型是给" ) ? Modern.Blue : Modern.Amber );

    private void PartRow( ModelSwap.Part part, ModelSwap.Swap? made ) {
        ImGui.PushID( part.Path );
        var side = 44 * S;
        var at = ImGui.GetCursorPos();
        var top = ImGui.GetCursorScreenPos();
        var wide = ImGui.GetContentRegionAvail().X;
        var over = ImGui.IsWindowHovered( ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) && ImGui.IsMouseHoveringRect( top, top + new Vector2( wide, side + 6 * S ) );
        if( over ) {
            HoveredPart = part;
            ImGui.GetWindowDrawList().AddRectFilled( top - new Vector2( 4, 3 ) * S, top + new Vector2( wide + 4 * S, side + 3 * S ), ImGui.GetColorU32( new Vector4( 1, 1, 1, 0.05f ) ), 5 * S );
        }
        RowMarks( part, top, wide, side );
        var local = made != null && made.Local.TryGetValue( part.Path, out var found ) ? found.File : null;
        if( part.Picture && part.Data != null && Small.Of( part.Path, part.Data ) is { } wrap && wrap.Handle != IntPtr.Zero ) {
            var fit = side / Math.Max( wrap.Width, wrap.Height );
            var size = new Vector2( wrap.Width, wrap.Height ) * fit;
            ImGui.GetWindowDrawList().AddRectFilled( top, top + new Vector2( side ), ImGui.GetColorU32( new Vector4( 0, 0, 0, 0.35f ) ), 4 * S );
            ImGui.SetCursorPos( at + ( new Vector2( side ) - size ) / 2 );
            ImGui.Image( new ImTextureRef( null, wrap.Handle ), size );
            if( ImGui.IsItemHovered() && ImGui.BeginTooltip() ) {
                ImGui.Image( new ImTextureRef( null, wrap.Handle ), new Vector2( wrap.Width, wrap.Height ) * ( 320 * S / Math.Max( wrap.Width, wrap.Height ) ) );
                ImGui.EndTooltip();
            }
        }
        else LocalFiles.Box( part.Data == null ? FontAwesomeIcon.ExclamationTriangle : part.Picture ? FontAwesomeIcon.Image : part.Role == "material" ? FontAwesomeIcon.Palette : FontAwesomeIcon.Cube, side, part.Data == null ? Modern.Amber : null );

        RowDot( part, top, side );
        var icon = ImGui.CalcTextSize( FontAwesomeIcon.Undo.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2 + 4 * S;
        var words = at.X + side + 10 * S;
        var icons = local != null ? 3 : 2;
        var room = wide - ( words - at.X ) - icon * icons - 8 * S;
        var line = ImGui.GetTextLineHeight();
        ImGui.PushClipRect( top, top + new Vector2( words - at.X + room, side ), true );
        ImGui.SetCursorPos( new Vector2( words, at.Y + side / 2 - line - 1 * S ) );
        Gui.TextUnformatted( LocalFiles.Label( part, part.Picture || part.Role == "material" ? [] : Parts ) );
        if( part.Picture && part.Data != null ) {
            var about = TexImport.About( part.Data );
            ImGui.SameLine();
            // The format goes first when the column is narrow; the tooltip has it all
            if( ImGui.GetCursorPosX() + ImGui.CalcTextSize( about ).X > words + room ) about = about.Split( ' ' )[0];
            ImGui.TextDisabled( about );
        }
        ImGui.SetCursorPos( new Vector2( words, at.Y + side / 2 + 2 * S ) );
        if( local != null ) {
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Green );
            ImGui.TextUnformatted( $"{FontAwesomeIcon.Check.ToIconString()} {Path.GetFileName( local )}" );
            ImGui.PopStyleColor();
        }
        else if( part.Data == null ) { ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber ); Gui.TextUnformatted( $"缺少 {part.Name}，请给它一个文件¦{part.Name} is missing: give it a file" ); ImGui.PopStyleColor(); }
        else ImGui.TextDisabled( part.Name );
        ImGui.PopClipRect();
        if( over && ImGui.IsMouseHoveringRect( top + new Vector2( side + 6 * S, 0 ), top + new Vector2( words - at.X + room, side ) ) ) ImGui.SetTooltip( ( local != null ? $"{local}\n→ {part.Path}" : part.Path ) + ( part.Picture && part.Data != null ? "\n" + TexImport.About( part.Data ) : "" ) + RowHelp( part ) );
        if( over && ImGui.IsMouseHoveringRect( top, top + new Vector2( words - at.X + room, side ) ) ) RowClick( part );

        ImGui.SetCursorPos( new Vector2( at.X + wide - icon * icons, at.Y + ( side - ImGui.GetFrameHeight() ) / 2 ) );
        var back = local != null && Modern.Icon( FontAwesomeIcon.Undo, "换回原来的¦Back as it was", "back" );
        if( local != null ) ImGui.SameLine( 0, 4 * S );
        if( Modern.Icon( FontAwesomeIcon.FolderOpen, "换成本地文件…¦Use a local file…", "use" ) && !Busy && NativeDialogs.OpenFile( owner, "替换成¦Replace with", part.Picture ? TexImport.Patterns : $"*{Path.GetExtension( part.Path )}" ) is { } file ) Give( [file], part );
        ImGui.SameLine( 0, 4 * S );
        ImGui.BeginDisabled( part.Data == null );
        if( Modern.Icon( FontAwesomeIcon.Download, part.Picture ? "导出这张图（.png 或 .tex）…¦Take this picture out (.png or .tex)…" : "导出这个文件…¦Take this file out…", "out" ) ) {
            var name = ModelSwap.ExportName( part );
            if( NativeDialogs.SaveFile( owner, "导出¦Take out", Path.GetExtension( name )[1..], name ) is { } to ) {
                try { ModelSwap.ExportOne( part, to ); Toasts.Show( Gui.T( $"已导出 {Path.GetFileName( to )}¦{Path.GetFileName( to )} taken out" ) ); }
                catch( Exception e ) { Status = $"没有导出：{e.Message}¦Not taken out: {e.Message}"; }
            }
        }
        ImGui.EndDisabled();
        if( back && !Busy ) {
            ModelSwap.TakeBack( Target!, part.Path );
            ListedFor = "";
            Look( Target! );
        }
        ImGui.SetCursorPos( new Vector2( at.X, at.Y + side + 6 * S ) );
        ImGui.Dummy( Vector2.Zero );
        ImGui.PopID();
    }
}
