using System.Text.RegularExpressions;
using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>The nodes selected in the effect being edited, shared by the outliner and the preview, with the keys both answer to.</summary>
internal sealed class EffectSelection {
    /// <summary>A node's name in the chosen language; names the user gave stay as they are.</summary>
    public static string NameOf( AvfxNode node ) {
        var text = node.GetText();
        if( !Gui.Chinese || !string.IsNullOrEmpty( node.Renamed ) ) return text;
        var kind = Regex.Match( text, @" \((\w+)\)$" );
        return global::VfxEditor.Localization.UiText.Text( kind.Success ? text[..kind.Index] : text ) + ( kind.Success ? " " + Kinds.GetValueOrDefault( kind.Groups[1].Value, kind.Groups[1].Value ) : "" );
    }

    private static readonly Dictionary<string, string> Kinds = new() {
        ["Quad"] = "平面", ["Decal"] = "贴花", ["DecalRing"] = "贴花圆环", ["Powder"] = "火花", ["Windmill"] = "风车", ["Line"] = "线条", ["Laser"] = "激光", ["Polyline"] = "光带", ["Disc"] = "圆盘",
        ["LightModel"] = "发光模型", ["Model"] = "模型", ["ModelSkin"] = "皮肤", ["Dissolve"] = "溶解", ["Parameter"] = "贴片", ["Polygon"] = "多边形",
        ["Point"] = "点", ["Cone"] = "圆锥", ["ConeModel"] = "锥面", ["SphereModel"] = "球面", ["CylinderModel"] = "圆柱面",
    };

    public static string BlendOf( AvfxParticle particle ) => Gui.Choice( particle.DrawModeType.Value ) ?? $"{particle.DrawModeType.Value}";

    public AvfxFile? File { get; private set; }
    public readonly List<AvfxNode> Nodes = [];
    /// <summary>The last one chosen: what single-node actions work on.</summary>
    public AvfxNode? Active => Nodes.Count > 0 ? Nodes[^1] : null;
    /// <summary>Keeps what is selected as a preset; asks for a name.</summary>
    public Action? Keep;
    public string Message { get; private set; } = "";
    private double MessageUntil;

    /// <summary>Counts changes made here, so a paused preview knows to catch up.</summary>
    public int Version { get; private set; }

    // ===== Labels and solo (After Effects' switches; in the editor only, not written into the effect) =====

    /// <summary>After Effects' label colours: none, red, yellow, aqua, pink, lavender, peach, sea foam, blue, green, purple, orange.</summary>
    public static readonly (string Name, uint Colour)[] Palette = [
        ("无¦None", 0), ("红¦Red", 0xFF4A4AC8), ("黄¦Yellow", 0xFF4AC8D8), ("青¦Aqua", 0xFFC8C04A), ("粉¦Pink", 0xFFB490E6), ("淡紫¦Lavender", 0xFFD8A0A8),
        ("桃¦Peach", 0xFF80B8F0), ("海绿¦Sea foam", 0xFFA8D8B0), ("蓝¦Blue", 0xFFE0703A), ("绿¦Green", 0xFF48B848), ("紫¦Purple", 0xFFB04A8E), ("橙¦Orange", 0xFF3A90F0),
    ];
    private readonly Dictionary<AvfxNode, int> Labels = new( ReferenceEqualityComparer.Instance );
    public uint LabelOf( AvfxNode node ) => Labels.TryGetValue( node, out var i ) ? Palette[i].Colour : 0;
    public void SetLabel( IEnumerable<AvfxNode> nodes, int index ) { foreach( var n in nodes ) { if( index == 0 ) Labels.Remove( n ); else Labels[n] = index; } SaveMarks(); }

    /// <summary>Locked nodes: not picked in the preview, left out of batch changes, their timeline rows not dragged.</summary>
    public readonly HashSet<AvfxNode> Locked = new( ReferenceEqualityComparer.Instance );
    /// <summary>Timeline rows locked in the layer view.</summary>
    public readonly HashSet<AvfxTimelineItem> LockedLayers = new( ReferenceEqualityComparer.Instance );

    public void ToggleLock( AvfxNode node ) {
        if( !Locked.Remove( node ) ) Locked.Add( node );
        SaveMarks();
    }

    public void ToggleLayerLock( AvfxTimelineItem item ) {
        if( !LockedLayers.Remove( item ) ) LockedLayers.Add( item );
        SaveMarks();
    }

    public void ToggleLayerSolo( AvfxTimelineItem item ) {
        if( !Standalone.Preview.AvfxRuntime.Soloed.Remove( item ) ) Standalone.Preview.AvfxRuntime.Soloed.Add( item );
        SaveMarks();
    }

    // ===== Kept between sessions, per effect file =====

    private sealed class Mark {
        public int Label { get; set; }
        public bool Solo { get; set; }
        public bool Lock { get; set; }
    }

    private static string MarksPath => Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "editor-marks.json" );
    private Dictionary<string, Dictionary<string, Mark>>? AllMarks;
    private string MarksKey = "";

    /// <summary>Where the effect came from (its game path or file), which names its marks; nothing for a new one not saved yet.</summary>
    private static string KeyOf( AvfxFile file ) {
        foreach( var doc in global::VfxEditor.Plugin.AvfxManager?.Managers.SelectMany( m => m.Documents ) ?? [] ) {
            if( doc.File != file ) continue;
            var summary = doc.AutomationSummary();
            return ( summary["source"]?.ToString() ?? "" ).Replace( "\\", "/" ).ToLowerInvariant();
        }
        return "";
    }

    private static string LayerId( AvfxTimelineItem item ) => $"{item.Timeline.GetWorkspaceId()}/{item.Timeline.Items.IndexOf( item )}";

    private void LoadMarks() {
        Labels.Clear();
        Locked.Clear();
        LockedLayers.Clear();
        Standalone.Preview.AvfxRuntime.Soloed.Clear();
        MarksKey = File == null ? "" : KeyOf( File );
        if( MarksKey.Length == 0 ) return;
        try { AllMarks ??= System.IO.File.Exists( MarksPath ) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Mark>>>( System.IO.File.ReadAllText( MarksPath ) ) : []; }
        catch { AllMarks = []; }
        if( AllMarks == null || !AllMarks.TryGetValue( MarksKey, out var marks ) ) return;
        foreach( var node in EffectBatch.All( File! ) ) {
            if( !marks.TryGetValue( node.GetWorkspaceId(), out var mark ) ) continue;
            if( mark.Label > 0 && mark.Label < Palette.Length ) Labels[node] = mark.Label;
            if( mark.Solo ) Soloed.Add( node );
            if( mark.Lock ) Locked.Add( node );
        }
        foreach( var timeline in File!.Main.Timelines ) foreach( var item in timeline.Items ) {
            if( !marks.TryGetValue( LayerId( item ), out var mark ) ) continue;
            if( mark.Solo ) Standalone.Preview.AvfxRuntime.Soloed.Add( item );
            if( mark.Lock ) LockedLayers.Add( item );
        }
    }

    private void SaveMarks() {
        if( File == null || MarksKey.Length == 0 ) return;
        AllMarks ??= [];
        var marks = new Dictionary<string, Mark>();
        Mark Of( string id ) => marks.TryGetValue( id, out var m ) ? m : marks[id] = new Mark();
        foreach( var (node, label) in Labels ) Of( node.GetWorkspaceId() ).Label = label;
        foreach( var node in Soloed ) Of( node.GetWorkspaceId() ).Solo = true;
        foreach( var node in Locked ) Of( node.GetWorkspaceId() ).Lock = true;
        foreach( var item in Standalone.Preview.AvfxRuntime.Soloed.Where( i => i.Timeline.File == File ) ) Of( LayerId( item ) ).Solo = true;
        foreach( var item in LockedLayers ) Of( LayerId( item ) ).Lock = true;
        if( marks.Count == 0 ) AllMarks.Remove( MarksKey ); else AllMarks[MarksKey] = marks;
        try { System.IO.File.WriteAllText( MarksPath, System.Text.Json.JsonSerializer.Serialize( AllMarks ) ); } catch { }
    }

    /// <summary>Nodes soloed in the outliner: the preview makes only them, what they make, and what leads to them.</summary>
    public readonly HashSet<AvfxNode> Soloed = new( ReferenceEqualityComparer.Instance );

    public void ToggleSolo( AvfxNode node ) {
        if( !Soloed.Remove( node ) ) Soloed.Add( node );
        UpdateSolo();
        SaveMarks();
        // What is already there was made before; play up to now again so the solo shows at once
        if( Standalone.Playback.Host is { } host ) host.Seek( host.Frame );
    }

    public void UpdateSolo() {
        Soloed.RemoveWhere( n => File == null || n.File != File );
        Standalone.Preview.AvfxRuntime.SetSolo( File!, Soloed );
    }
    public void Touch() => Version++;

    public EffectBatch Batch { get { Touch(); return new( File!, Nodes.Where( n => !Locked.Contains( n ) ) ); } }
    /// <summary>The selection without what moves along with a selected emitter anyway.</summary>
    public EffectBatch Movable {
        get {
            Touch();
            var carried = new HashSet<AvfxNode>();
            foreach( var emitter in Nodes.OfType<AvfxEmitter>() )
                carried.UnionWith( emitter.Particles.Select( i => ( AvfxNode )i.ParticleSelect.Selected ).Concat( emitter.Emitters.Select( i => ( AvfxNode )i.EmitterSelect.Selected ) ).Where( n => n != null && n != emitter ) );
            return new( File!, Nodes.Where( n => !carried.Contains( n ) && !Locked.Contains( n ) ) );
        }
    }

    public bool Has( AvfxNode node ) => Nodes.Contains( node );
    public string Note => ImGui.GetTime() < MessageUntil ? Message : "";

    public void Say( string message ) {
        Message = message;
        MessageUntil = ImGui.GetTime() + 4;
    }

    /// <summary>Follows the file being edited and forgets nodes that are gone.</summary>
    public void Follow( AvfxFile? file ) {
        if( file != File ) { Nodes.Clear(); Soloed.Clear(); File = file; LoadMarks(); UpdateSolo(); }
        File = file;
        if( file == null || Nodes.Count == 0 ) return;
        var there = EffectBatch.All( file ).ToHashSet();
        Nodes.RemoveAll( n => !there.Contains( n ) );
    }

    /// <summary>Counts clicks on nodes, so that one on a node already selected is noticed too.</summary>
    public int Clicks;

    public void Set( IEnumerable<AvfxNode> nodes ) {
        var next = nodes.ToList();
        Nodes.Clear();
        Nodes.AddRange( next );
    }

    /// <summary>A click: alone, or with Shift / Ctrl adding and removing.</summary>
    public void Click( AvfxNode? node, bool extend ) {
        if( !extend ) Nodes.Clear();
        if( node == null ) return;
        Clicks++;
        if( !Nodes.Remove( node ) || !extend ) Nodes.Add( node );
    }

    private static bool Pressed( ImGuiKey key, bool ctrl = false, bool shift = false, bool alt = false ) {
        var io = ImGui.GetIO();
        return io.KeyCtrl == ctrl && io.KeyShift == shift && io.KeyAlt == alt && ImGui.IsKeyPressed( key, false );
    }

    public static bool Key( ImGuiKey key, bool ctrl = false, bool shift = false, bool alt = false ) => Pressed( key, ctrl, shift, alt );

    /// <summary>Blender's keys for selecting, copying, hiding and deleting. True when one was used.</summary>
    /// <param name="all">What "all" means where the keys were pressed.</param>
    public bool HandleKeys( Func<IEnumerable<AvfxNode>> all, out bool duplicated ) {
        duplicated = false;
        if( File == null || ImGui.GetIO().WantTextInput ) return false;
        var frame = ImGui.GetFrameCount();
        if( Pressed( ImGuiKey.Z, ctrl: true ) && Playback.LastUndoFrame != frame ) { Playback.LastUndoFrame = frame; Say( File.Command.TryUndo() ? "撤销¦Undo" : "没有可撤销的¦Nothing to undo" ); }
        else if( ( Pressed( ImGuiKey.Z, ctrl: true, shift: true ) || Pressed( ImGuiKey.Y, ctrl: true ) ) && Playback.LastUndoFrame != frame ) { Playback.LastUndoFrame = frame; Say( File.Command.TryRedo() ? "重做¦Redo" : "没有可重做的¦Nothing to redo" ); }
        else if( Pressed( ImGuiKey.A ) ) Set( all() );
        else if( Pressed( ImGuiKey.A, alt: true ) ) Nodes.Clear();
        else if( Pressed( ImGuiKey.I, ctrl: true ) ) Set( all().Except( Nodes ) );
        else if( Pressed( ImGuiKey.H, alt: true ) ) Say( new EffectBatch( File, all() ).Show( true ) ? "全部显示¦All shown" : "没有隐藏的¦Nothing hidden" );
        else if( Nodes.Count == 0 ) return false;
        else if( Pressed( ImGuiKey.X ) || Pressed( ImGuiKey.Delete ) ) Delete();
        else if( Pressed( ImGuiKey.D, shift: true ) ) duplicated = Duplicate();
        else if( Pressed( ImGuiKey.H ) ) ToggleShown();
        else if( Pressed( ImGuiKey.H, shift: true ) ) Isolate();
        else return false;
        Touch();
        return true;
    }

    public void ToggleShown() => Batch.Show( Nodes.All( n => EffectBatch.Visible( File!, n ) == false ) );

    public void Isolate() {
        new EffectBatch( File!, Siblings().Except( Nodes ) ).Show( false );
        Touch();
    }

    private IEnumerable<AvfxNode> Siblings() => EffectBatch.All( File! ).Where( n => Nodes.Any( s => s.GetType() == n.GetType() ) );

    public void Delete() {
        var count = Nodes.Count;
        if( Batch.Delete() ) Say( $"已删除 {count} 个，Ctrl+Z 撤销¦Deleted {count}, Ctrl+Z to undo" );
        Nodes.Clear();
    }

    public bool Duplicate() {
        var copies = Batch.Duplicate();
        if( copies.Count == 0 ) return false;
        Set( copies );
        Say( $"已复制 {copies.Count} 个¦Duplicated {copies.Count}" );
        return true;
    }
}
