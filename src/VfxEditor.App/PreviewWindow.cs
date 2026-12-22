using System.Runtime.CompilerServices;
using global::Dalamud.Interface;
using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.FileManager;
using VfxEditor.Standalone.Preview;
using VfxEditor.Standalone.Core;
using Device = SharpDX.Direct3D11.Device;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Live preview of the AVFX file open in the active VFX editor. The runtime reads the parsed file directly,
/// so parameter edits show up on the next frame without reloading.
/// </summary>
internal sealed unsafe partial class PreviewWindow : IDisposable {
    public const string Title = "预览¦Preview###LivePreview";

    private readonly PreviewRenderer Renderer;
    private readonly PreviewLookPanel Look;
    /// <summary>The camera of the picture in use; <see cref="SplitView.Main"/> is the first picture's.</summary>
    private OrbitCamera Camera => Split.Camera;
    private AvfxRuntime Runtime;
    /// <summary>The other open effects, played with this one when asked.</summary>
    private readonly List<AvfxRuntime> Others = [];
    private bool PlayAll;
    private bool ShowTransform => Skill == null && Runtime != null;
    private TransformPanel Transform;
    public AvfxRuntime Effect => Skill == null ? Runtime : null;
    private AvfxFile CurrentFile;

    public bool IsOpen = true;
    private bool Playing = true;
    private bool Loop = true;
    private float Speed = 1f;
    private const int FramesPerSecond = SkillTimeline.FramesPerSecond; // AVFX files and skill timelines share the clock
    private int LoopLength = 300;         // frames before restarting an effect that never ends
    private int? CustomLength;            // explicit user playback upper limit (overrides 300 / Skill.Length)
    private double Accumulator;
    private int SeekTarget = -1;
    private readonly PreviewSound Sound = new();
    private readonly Dictionary<(string, int), float[]?> SoundShapes = [];

    /// <summary>How loud a sound of a skill is at each frame (its peak, 0..1), for drawing it on a timeline; null when it cannot be read.</summary>
    public float[]? SoundShape( string path, int index ) {
        if( SoundShapes.TryGetValue( (path, index), out var known ) ) return known;
        float[]? shape = null;
        try {
            if( Sound.Find( path, index ) is { Samples: { Length: > 0 } samples } ) {
                const int perFrame = 48000 / 30 * 2; // stereo samples in a frame
                shape = new float[( samples.Length + perFrame - 1 ) / perFrame];
                for( var i = 0; i < samples.Length; i++ ) shape[i / perFrame] = Math.Max( shape[i / perFrame], Math.Abs( samples[i] ) );
            }
        }
        catch( Exception e ) { Dalamud.Error( e, $"Sound shape {path}" ); }
        return SoundShapes[(path, index)] = shape;
    }
    private bool SoundOn = !Environment.GetCommandLineArgs().Contains( "--capture" ); // self-tests stay quiet

    /// <summary>The sounds heard in this playback, for replacing one.</summary>
    private readonly List<(string Path, int Index)> HeardSounds = [];
    public Action<string, int> ReplaceSound = ( _, _ ) => { };

    private void Hear( string path, int index ) {
        if( !HeardSounds.Contains( (path, index) ) ) { HeardSounds.Add( (path, index) ); if( HeardSounds.Count > 12 ) HeardSounds.RemoveAt( 0 ); }
        if( SoundOn && Playing && SeekTarget < 0 ) Sound.Play( path, index );
    }

    private readonly CharacterPanel Characters;
    /// <summary>The material editor's side of the preview: marks, clicks on gear, dyes.</summary>
    public readonly MaterialView Material;
    public readonly EffectSelection Selection = new();
    internal readonly ViewportTools Tools;
    private int SeenVersion;
    public Action ToggleOutliner, OpenGraph;

    private readonly nint Hwnd;
    private string PropError = "";

    public PreviewWindow( Device device, nint hwnd ) {
        Renderer = new PreviewRenderer( device );
        Look = new PreviewLookPanel( device, Renderer );
        Playback.Host = new Controls( this );
        Playback.Tools = DrawPlayTools;
        PoseTimeline.Sound = DrawSoundTools;
        Characters = new CharacterPanel( hwnd );
        Material = new( Renderer ) { Changed = () => {
            MtrlStamp++;
            MdlMaterials.Forget();
            CharacterSetup.Current.Apply();
        } };
        Hwnd = hwnd;
        Tools = new ViewportTools( Selection, () => Camera ) { Seen = place => Renderer.Pick( Runtime, Camera, place ) };
        Transform = new TransformPanel( Selection, Tools );
        MdlMaterials.OpenMtrl = OpenMaterialBytes;
        Skeletons.Focus = FocusBone;
        LoadSplit();
    }

    public nint Output => Renderer.Output;
    public PreviewRenderer RendererForCapture => Renderer;

    /// <summary>Puts the camera at a target, turn, tilt and distance (self-test).</summary>
    public void SetCamera( Vector3 target, float yaw, float pitch, float distance ) => (Split.Main.Target, Split.Main.Yaw, Split.Main.Pitch, Split.Main.Distance) = (target, yaw, pitch, distance);

    /// <summary>What is being looked at, for projects.</summary>
    public JsonObject View {
        get => new() {
            ["camera"] = new JsonArray( Split.Main.Target.X, Split.Main.Target.Y, Split.Main.Target.Z, Split.Main.Yaw, Split.Main.Pitch, Split.Main.Distance ),
            ["skill"] = Skill == null || !SkillPath.EndsWith( ".tmb", StringComparison.OrdinalIgnoreCase ) ? null : SkillPath, ["speed"] = Speed, ["loop"] = Loop, ["physics"] = PhysicsSway.Enabled,
            ["showOutlines"] = ShowOutlines, ["outlineColor"] = new JsonArray( OutlineColor.X, OutlineColor.Y, OutlineColor.Z, OutlineColor.W ),
        };
        set {
            if( value["camera"] is JsonArray { Count: 6 } c ) {
                float At( int i ) => c[i]!.GetValue<float>();
                (Split.Main.Target, Split.Main.Yaw, Split.Main.Pitch, Split.Main.Distance) = (new Vector3( At( 0 ), At( 1 ), At( 2 ) ), At( 3 ), At( 4 ), At( 5 ));
            }
            Speed = value["speed"]?.GetValue<float>() ?? 1;
            Loop = value["loop"]?.GetValue<bool>() ?? true;
            PhysicsSway.Enabled = value["physics"]?.GetValue<bool>() ?? true;
            ShowOutlines = value["showOutlines"]?.GetValue<bool>() ?? true;
            if( value["outlineColor"] is JsonArray { Count: 4 } oc ) OutlineColor = new( oc[0]!.GetValue<float>(), oc[1]!.GetValue<float>(), oc[2]!.GetValue<float>(), oc[3]!.GetValue<float>() );
            if( value["skill"]?.ToString() is { Length: > 0 } skill ) PlaySkill( skill );
            else CloseSkill();
        }
    }

    /// <summary>Drawn over the preview in either mode, with whether the mouse is over it.</summary>
    public Action<ImDrawListPtr, bool>? Above;
    /// <summary>Posing bones (the pose studio's pose mode): clicks go to bones, not to the effect's parts.</summary>
    public bool PoseMode;
    /// <summary>Something over the image holds the mouse (a gizmo being dragged): the camera stays still.</summary>
    public Func<bool>? Grabbing;
    /// <summary>The camera's view matrix, and where it is.</summary>
    public Matrix4x4 CameraView => Eye.View;
    public Vector3 CameraPosition => Matrix4x4.Invert( Eye.View, out var inverse ) ? inverse.Translation : Vector3.Zero;
    private Vector2 LastCorner, LastSize = Vector2.One;
    /// <summary>The top left of the picture on the screen (pixels of the render start there).</summary>
    public Vector2 ViewCorner => LastCorner;

    /// <summary>Where a point in the scene is on the screen.</summary>
    public Vector2? ScreenOf( Vector3 world ) {
        var clip = Vector4.Transform( new Vector4( world, 1 ), Eye.View * Eye.Projection( LastSize.X / LastSize.Y ) );
        if( clip.W <= 0.01f ) return null;
        var ndc = new Vector2( clip.X, clip.Y ) / clip.W;
        return LastCorner + new Vector2( ( ndc.X + 1 ) / 2 * LastSize.X, ( 1 - ndc.Y ) / 2 * LastSize.Y );
    }

    /// <summary>The character the pose window moves, and the frame it is at.</summary>
    public ActorRig? Caster => Skill?.Scene.Caster ?? Runtime?.Scene.Caster;
    private (int Version, float Time, bool Any) Posed;

    private (int Version, object? Source) Sampled;
    private readonly Dictionary<int, Matrix4x4[]> Samples = [];

    /// <summary>
    /// The caster's bones (model space) at any frame, without moving the preview there: for onion skins and motion
    /// paths. Kept until a key changes or another skill or effect plays.
    /// </summary>
    public Matrix4x4[]? PoseAt( int frame ) {
        object? source = Skill != null ? Skill : Runtime;
        if( Sampled != (PoseLayer.Version, source) ) { Samples.Clear(); Sampled = (PoseLayer.Version, source); }
        if( Samples.TryGetValue( frame, out var pose ) ) return pose;
        if( Samples.Count > 400 ) Samples.Clear();
        if( Skill != null ) pose = Skill.PoseAt( frame );
        else if( Runtime?.Scene.Caster is { Skeleton: { } skeleton } ) {
            var idle = PreviewScene.ActorIdle is { } i && i.Length == skeleton.Count ? i : skeleton.ReferencePose;
            var local = ( VfxEditor.Standalone.Core.BoneTransform[] )idle.Clone();
            PoseLayer.Apply( local, skeleton, frame );
            pose = skeleton.WorldMatrices( local );
        }
        if( pose != null ) Samples[frame] = pose;
        return pose;
    }

    private float RigidClock;

    /// <summary>Bakes rigid-body physics (with live wind) into a new PoseLayer, whether playing a skill or posing idle.</summary>
    public (int Frames, int Bones, int Keys)? BakeRigidBodies( int from, int to, string layerName ) {
        if( Skill != null ) return Skill.BakeRigidBodies( from, to, layerName );
        if( Runtime?.Scene.Caster is not { Skeleton: { } skeleton } ) return null;
        var idle = PreviewScene.ActorIdle is { } i && i.Length == skeleton.Count ? i : skeleton.ReferencePose;
        return PoseRigidBody.BakeToLayer( skeleton, frame => {
            var local = ( VfxEditor.Standalone.Core.BoneTransform[] )idle.Clone();
            PoseLayer.Apply( local, skeleton, frame );
            return local;
        }, from, to, layerName );
    }

    /// <summary>With an effect alone the character stands still; hand-made pose changes and rigid-body physics still show on it.</summary>
    private void PoseCaster() {
        if( Runtime?.Scene.Caster is not { Skeleton: { } skeleton } caster ) return;
        var rigidActive = PoseRigidBody.Enabled && PoseRigidBody.Bodies.Count > 0;
        var now = (PoseLayer.Version, Runtime.Time, PoseLayer.Any);
        if( !rigidActive && ( now == Posed || !now.Any && !Posed.Any ) ) return;
        Posed = now;
        var idle = PreviewScene.ActorIdle is { } i && i.Length == skeleton.Count ? i : skeleton.ReferencePose;
        var local = ( VfxEditor.Standalone.Core.BoneTransform[] )idle.Clone();
        PoseLayer.Apply( local, skeleton, Runtime.Time );
        if( rigidActive ) {
            RigidClock += Math.Clamp( ImGui.GetIO().DeltaTime, 0f, 0.1f );
            if( RigidClock >= 1f / 30f ) {
                RigidClock = 0f;
                PoseRigidBody.Advance( local, skeleton, ( float )ImGui.GetTime() );
            }
            PoseRigidBody.Apply( local );
        }
        caster.SetPose( skeleton.WorldMatrices( local ) );
    }

    /// <summary>Every other open effect gets its own copy of the simulation, started with this one.</summary>
    private void SyncOthers( AvfxFile main ) {
        var wanted = PlayAll ? ( Plugin.AvfxManager?.Managers.SelectMany( m => m.Documents ).Select( d => d.File ).Where( f => f != null && f != main ).Distinct().ToList() ?? [] ) : [];
        if( wanted.Count == Others.Count && wanted.Zip( Others ).All( p => p.First == p.Second.File ) ) return;
        Others.Clear();
        foreach( var file in wanted ) {
            var other = new AvfxRuntime( file );
            for( var i = 0; i < ( int )Runtime.Time; i++ ) other.Step();
            Others.Add( other );
        }
    }

    private static AvfxFile ActiveFile() {
        var group = Plugin.AvfxManager;
        if( group == null ) return null;
        var manager = group.LastFocusedManager;
        if( manager?.ActiveFile != null ) return manager.ActiveFile;
        return group.Managers.Select( m => m.ActiveFile ).FirstOrDefault( f => f != null );
    }

    /// <summary>The game path of the open effect: what it replaces, or where it was read from in the game.</summary>
    private static string ActivePath() {
        var group = Plugin.AvfxManager;
        var manager = group?.LastFocusedManager?.ActiveFile != null ? group.LastFocusedManager : group?.Managers.FirstOrDefault( m => m.ActiveFile != null );
        if( manager?.ActiveDocument?.AutomationSummary() is not { } doc ) return null;
        var replace = doc["replace"]?.ToString();
        if( !string.IsNullOrEmpty( replace ) ) return replace;
        return doc["sourceType"]?.ToString() == "Local" ? null : doc["source"]?.ToString();
    }

    /// <summary>Opens the .pap of the skill's animation at that animation.</summary>
    public Action<string, string> EditMotion = ( _, _ ) => { };

    /// <summary>Advances the simulation by real time and renders the frame (called once per UI frame).</summary>
    private string SeenSkeletons = "";

    public void Update( float deltaSeconds ) {
        UpdateSplit( deltaSeconds );
        Selection.Follow( OnOption ? null : ActiveFile() ); // an option is looked at, not edited
        // A skeleton opened or closed in its editor: the character takes its bones, or drops them
        var skeletons = string.Join( "|", Plugin.SklbManager?.Managers.SelectMany( m => m.Documents ).Where( d => d.File != null ).Select( d => d.AutomationSummary()["source"]?.ToString() ) ?? [] );
        if( skeletons != SeenSkeletons ) {
            var first = SeenSkeletons.Length == 0 && skeletons.Length == 0;
            SeenSkeletons = skeletons;
            if( !first ) CharacterSetup.Current.Apply();
        }
        // A physics file that is opened on its own is shown at work, as an effect is.
        var physics = PhysicsView.Open();
        if( physics?.File != SeenPhysics ) {
            SeenPhysics = physics?.File;
            if( physics is { } opened && ( Physics.Path.Length > 0 || Skill == null && ActiveFile() == null ) ) PlayPhysics( opened.Path );
            else if( physics == null && Physics.Path.Length > 0 ) CloseSkill();
        }
        FollowEditor( physics );
        ReturnToMoment();
        if( !Playing || !SoundOn ) Sound.Stop();
        if( Skill != null ) {
            UpdateSkill( deltaSeconds );
            return;
        }
        var file = Alone ?? ActiveFile();
        if( file != CurrentFile ) {
            CurrentFile = file;
            Runtime = file == null ? null : new AvfxRuntime( file ) { Heard = Hear };
            Sound.Refresh();
            Accumulator = 0;
        }
        if( Runtime == null ) { Others.Clear(); return; }
        SyncOthers( file );
        PoseCaster();
        // Edits made with the tools show in a paused preview too.
        if( SeenVersion != Selection.Version && !Playing && SeekTarget < 0 ) SeekTarget = ( int )Runtime.Time;
        SeenVersion = Selection.Version;

        if( SeekTarget >= 0 ) {
            Runtime.Reset();
            foreach( var other in Others ) other.Reset();
            for( var i = 0; i < SeekTarget; i++ ) { Runtime.Step(); foreach( var other in Others ) other.Step(); }
            SeekTarget = -1;
            Accumulator = 0;
        }
        else if( Playing ) {
            Accumulator += Math.Clamp( deltaSeconds, 0f, 0.1f ) * FramesPerSecond * Speed;
            var steps = Math.Min( ( int )Accumulator, 4 );
            var length = Length;
            Accumulator -= ( int )Accumulator;
            if( Playback.Wrap( Runtime.Time ) is { } back ) { SeekTarget = back; return; }
            for( var i = 0; i < steps; i++ ) {
                Runtime.Step();
                foreach( var other in Others ) other.Step();
                var hitCustom = CustomLength is { } cap && Runtime.Time >= cap;
                var hitAuto = CustomLength == null && ( Runtime.Finished || Runtime.Time >= length && !( Runtime.Endless && Runtime.Particles.Count > 0 ) );
                if( hitCustom || hitAuto ) {
                    if( Loop ) {
                        Runtime.Reset();
                        foreach( var other in Others ) other.Reset();
                        Sound.Stop();
                    }
                    else if( hitCustom ) {
                        Playing = false;
                        break;
                    }
                }
            }
        }
    }

    public void Draw() {
        if( !IsOpen ) return;
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize( new Vector2( 640, 560 ) * scale, ImGuiCond.FirstUseEver );
        FullKeys();
        if( !BeginView( out var ended ) ) {
            if( !ended ) ImGui.End();
            return;
        }

        if( Gui.Modern ) DrawViewBar();
        else DrawToolbar();

        var avail = ImGui.GetContentRegionAvail();
        var statusHeight = Gui.Modern ? Math.Max( Under, ImGui.GetFrameHeightWithSpacing() ) : ImGui.GetFrameHeightWithSpacing() + ( ShowTransform ? TransformPanel.Height : 0 );
        var size = new Vector2( MathF.Max( 16, avail.X ), MathF.Max( 16, avail.Y - statusHeight ) );
        var rendering = FrameProfile.Now;
        FollowTrack();
        var outlined = OutlineSelection();
        var imagePos = ImGui.GetCursorScreenPos();
        Material.Update( ModelShown ?? WornGear, MtrlStamp );
        RenderPictures( imagePos, size );
        FrameProfile.Add( "    3D render (CPU)", rendering );
        DrawPictures( outlined );
        if( Playback.AutoKey ) { // auto key on: a red frame, and what it does
            var frame = ImGui.GetWindowDrawList();
            frame.AddRect( imagePos, imagePos + size, Playback.RecordColor, 0, 0, 3 );
            var note = Gui.T( "● 自动关键帧：移动、旋转、缩放会在当前帧 K 帧¦● Auto key: moving, turning and sizing key this frame" );
            frame.AddText( imagePos + new Vector2( size.X - ImGui.CalcTextSize( note ).X - 10, size.Y - ImGui.GetTextLineHeight() - 8 ), Playback.RecordColor, note );
        }

        if( Gui.Modern && Corner != null ) DrawCorner( imagePos );
        if( ModelShown != null || ModelNote.Length > 0 ) {
            var note = Gui.T( ModelNote ) + "\n" + Gui.T( "拖动旋转视角，滚轮缩放¦Drag to turn the view, wheel to zoom" ) + Gui.T(
                OnOption || GearAlone && !OnlyPiece ? "；没有找到游戏，所以只有模型，没有角色¦; no game found, so it is the model alone, without a character"
                : GearAlone ? "；关掉“只看这件”，角色就回来¦; turn off Only this piece to have the character back"
                : "；切回其他编辑器时角色回来¦; the character comes back with another editor" );
            if( Material.Say( Gui.ShownEditor?.Group == ( object? )Plugin.MtrlManager ) is { Length: > 0 } about ) note += "\n" + about;
            ImGui.GetWindowDrawList().AddText( imagePos + new Vector2( 10, 10 + LabelHeight ), 0xFFDDDDDD, note );
        }
        else if( CurrentFile == null && Skill == null ) {
            var front = Gui.Modern ? Gui.ShownEditor : null;
            var text = OptionsAtLeft && !OnOption ? "在左边点一个选项，就会在这里看到它的效果¦Choose an option on the left to see it here"
                : OnOption ? "这里没有可以显示的¦Nothing to show here"
                : Space is MaterialWorkspace && ( front == null || front.Group == ( object? )Plugin.MtrlManager || front.Group == ( object? )Plugin.MdlManager || front.Group == ( object? )Plugin.ShpkManager ) ? Gear == null ? "在左边选一件装备，就会穿在角色身上¦Pick a piece of gear on the left to see it worn"
                    : "没有找到游戏，角色显示不出来；勾上“只看这件”可以看模型¦No game found, so there is no character to wear it; tick Only this piece to see the model"
                : Space is SkillWorkspace ? "在左边点一个技能，就会在这里播放¦Click a skill on the left to play it here"
                : front == null || front.Group == ( object? )Plugin.AvfxManager ? "在特效编辑器中打开一个 .avfx 文件¦Open an .avfx file in the VFX editor"
                : front.Group == ( object? )Plugin.PhybManager || front.Group == ( object? )Plugin.SklbManager || front.Group == ( object? )Plugin.PapManager || front.Group == ( object? )Plugin.TmbManager ? $"在右边打开一个 .{front.Extension} 文件，就会在这里显示¦Open a .{front.Extension} file on the right to see it here"
                : $".{front.Extension} 文件没有 3D 预览¦.{front.Extension} files have no 3D preview";
            var textSize = Gui.CalcTextSize( text );
            ImGui.GetWindowDrawList().AddText( Pictures[Split.Shown.First()].Corner + ( Pictures[Split.Shown.First()].Size - textSize ) / 2, 0xFFBBBBBB, Gui.T( text ) );
        }

        if( Gui.Modern ) DrawUnder();
        else {
            if( ShowTransform ) Transform.Draw();
            DrawStatus();
        }
        ImGui.End();
    }

    /// <summary>What the timeline and curve editors see of the preview.</summary>
    private sealed class Controls( PreviewWindow preview ) : IPlayback {
        public int Frame => preview.SeekTarget >= 0 ? preview.SeekTarget : ( int )( preview.Skill?.Time ?? preview.Runtime?.Time ?? 0 );
        public int Length => preview.Length;
        public bool Playing { get => preview.Playing; set => preview.Playing = value; }
        public bool Loop { get => preview.Loop; set => preview.Loop = value; }
        public float Speed { get => preview.Speed; set => preview.Speed = value; }
        public bool HasCustomLength => preview.CustomLength.HasValue;
        public void SetLength( int? frames ) => preview.SetCustomLength( frames );
        public void Seek( int frame ) { preview.SeekTarget = Math.Clamp( frame, 0, Length ); preview.Playing = false; }
        public float? AgeOf( AvfxNode node ) => preview.Skill != null || node?.File != preview.CurrentFile ? null : preview.Runtime?.AgeOf( node );
    }

    private void SetCustomLength( int? frames ) {
        if( frames is { } f && f > 0 ) {
            var clamped = Math.Clamp( f, 10, 30000 );
            CustomLength = clamped;
            LoopLength = clamped;
            if( Skill != null ) Skill.CustomLength = clamped;
        }
        else {
            CustomLength = null;
            LoopLength = 300;
            if( Skill != null ) Skill.CustomLength = null;
        }
    }

    /// <summary>The whole of it: effects that never end are cut off, longer ones are not.</summary>
    private int Length => CustomLength is { } cap
        ? cap
        : Skill != null ? ( int )Skill.Skill.Length : CurrentFile == null ? LoopLength
        : Math.Max( Runtime is { Endless: true } ? ( ( int )Runtime.Time / LoopLength + 1 ) * LoopLength : LoopLength, CurrentFile.Main.Timelines.Select( t => Playback.StartOf( t ) + t.Items.Select( i => i.EndTime.Value ).DefaultIfEmpty( 0 ).Max() + 30 ).DefaultIfEmpty( 0 ).Max() );

    // ===== Outlines of what is selected =====

    private bool ShowOutlines = true;
    private Vector4 OutlineColor = new( 1.0f, 0.61f, 0.17f, 1.0f );

    /// <summary>
    /// The particle nodes to outline: the selected particles, and those that selected emitters (and the emitters under them)
    /// make, as After Effects outlines a whole layer. The value says whether it belongs to the active node (brighter).
    /// </summary>
    private Dictionary<AvfxNode, bool> OutlineSelection() {
        var wanted = new Dictionary<AvfxNode, bool>( ReferenceEqualityComparer.Instance );
        if( !ShowOutlines ) {
            Renderer.Outline.Clear();
            return wanted;
        }
        void Add( AvfxNode node, bool active, int depth ) {
            if( depth > 8 ) return;
            if( node is AvfxParticle ) wanted[node] = active || wanted.GetValueOrDefault( node );
            else if( node is AvfxEmitter emitter ) {
                foreach( var item in emitter.Particles ) if( item.ParticleSelect.Selected is { } p ) Add( p, active, depth + 1 );
                foreach( var item in emitter.Emitters ) if( item.EmitterSelect.Selected is { } c && c != emitter ) Add( c, active, depth + 1 );
            }
            else if( node is AvfxTimeline timeline ) foreach( var item in timeline.Items ) if( item.EmitterSelect.Selected is { } e ) Add( e, active, depth + 1 );
        }
        foreach( var node in Selection.Nodes ) Add( node, node == Selection.Active, 0 );
        Renderer.Outline.Clear();
        foreach( var node in wanted.Keys ) Renderer.Outline.Add( node );
        return wanted;
    }

    /// <summary>Each outlined particle's hull, using the configured colour and opacity (#14).</summary>
    private void DrawOutlines( Vector2 corner, Vector2 size, Dictionary<AvfxNode, bool> outlined, List<(AvfxNode Node, Vector2[] Hull)> outlines ) {
        if( !ShowOutlines || outlines.Count == 0 || OutlineColor.W <= 0.005f ) return;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect( corner, corner + size, true );
        var baseCol = ImGui.ColorConvertFloat4ToU32( OutlineColor );
        var activeVec = new Vector4( MathF.Min( 1, OutlineColor.X + 0.25f ), MathF.Min( 1, OutlineColor.Y + 0.25f ), MathF.Min( 1, OutlineColor.Z + 0.25f ), OutlineColor.W );
        var activeCol = ImGui.ColorConvertFloat4ToU32( activeVec );
        var shadowCol = ImGui.ColorConvertFloat4ToU32( new Vector4( 0, 0, 0, OutlineColor.W * 0.56f ) );
        foreach( var (node, hull) in outlines ) {
            if( hull.Length == 0 ) continue;
            var colour = outlined.GetValueOrDefault( node ) ? activeCol : baseCol;
            var points = hull.Select( h => corner + new Vector2( h.X, h.Y ) * size ).ToArray();
            if( points.Length == 1 ) { draw.AddCircle( points[0], 5, colour, 0, 2 ); continue; }
            if( points.Length == 2 ) { draw.AddLine( points[0], points[1], shadowCol, 4 ); draw.AddLine( points[0], points[1], colour, 2 ); continue; }
            for( var i = 0; i < points.Length; i++ ) draw.AddLine( points[i], points[( i + 1 ) % points.Length], shadowCol, 4 );
            for( var i = 0; i < points.Length; i++ ) draw.AddLine( points[i], points[( i + 1 ) % points.Length], colour, 2 );
        }
        draw.PopClipRect();
    }

    /// <summary>The classic interface's; the docked one has <see cref="DrawViewBar"/> and <see cref="DrawUnder"/>.</summary>
    private void DrawToolbar() {
        // The time has one bar, the timeline panel's; only when that is closed does the preview keep its own
        var ownBar = !Playback.TimelineBelow;
        if( ownBar ) {
            if( Playback.PlayButton( Playing ) ) Playing = !Playing;
            ImGui.SameLine();
            if( Gui.Tool( FontAwesomeIcon.StepBackward, "重播¦Restart" ) ) { if( Skill != null ) Skill.Reset(); else Runtime?.Reset(); }
            ImGui.SameLine();
            if( Gui.Tool( FontAwesomeIcon.StepForward, "单帧¦Step" ) ) { Playing = false; if( Skill != null ) Skill.Step(); else Runtime?.Step(); }
            ImGui.SameLine();
            Gui.Toggle( FontAwesomeIcon.Redo, "循环¦Loop", ref Loop );
            ImGui.SameLine();
            Playback.AutoKeyButton();
            ImGui.SameLine();
        }
        ImGui.SetNextItemWidth( 90 * ImGuiHelpers.GlobalScale );
        if( Gui.BeginCombo( "##speed", $"{Speed:0.##}x" ) ) {
            foreach( var s in new[] { 0.1f, 0.25f, 0.5f, 1f, 2f } ) if( Gui.Selectable( $"{s:0.##}x", s == Speed ) ) Speed = s;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        DrawSkillButton(); // then a second row of display options
        ImGui.SameLine();
        DrawSendButtons();
        Gui.Toggle( FontAwesomeIcon.VolumeUp, "声音¦Sound", ref SoundOn );
        ImGui.SameLine();
        Gui.Toggle( FontAwesomeIcon.User, "显示角色¦Show the actors", ref Renderer.ShowCharacters ); // standalone: on the bar, not only in the Show… menu
        ImGui.SameLine();
        if( HeardSounds.Count > 0 ) {
            if( Gui.Tool( FontAwesomeIcon.Music, $"这次播放里的 {HeardSounds.Count} 个声音：试听、替换¦The {HeardSounds.Count} sounds of this playback: listen, replace" ) ) Gui.OpenPopup( "##sounds" );
            ImGui.SameLine();
        }
        SoundsPopup();
        if( Gui.Tool( FontAwesomeIcon.Mountain, "环境：地面、遮挡、背景¦Surroundings: ground, occlusion, background" ) ) Gui.OpenPopup( "##environment" );
        if( ImGui.BeginPopup( "##environment" ) ) {
            DrawEnvironment();
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.Video, "视图：透视/正交、前后左右顶底、镜头书签¦View: perspective or flat, the six sides, saved views" ) ) Gui.OpenPopup( "##views" );
        if( ImGui.BeginPopup( "##views" ) ) {
            DrawViews();
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.ThLarge, "分屏：同时从几个方向看¦Split: look from several sides at once" ) ) Gui.OpenPopup( "##split" );
        if( ImGui.BeginPopup( "##split" ) ) {
            SplitMenu?.Invoke();
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.Eye, "显示…¦Show…" ) ) Gui.OpenPopup( "##show" );
        if( ImGui.BeginPopup( "##show" ) ) {
            Gui.Checkbox( "网格¦Grid", ref Renderer.ShowGrid );
            Gui.Checkbox( "模型显示材质贴图¦Models with their textures", ref Renderer.ShowTextures );

            Gui.Checkbox( "同时播放所有打开的特效¦Play every open effect together", ref PlayAll );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "特效面板里打开的每个 .avfx 都一起播放，从同一帧开始¦Each .avfx open in the effect editor plays too, from the same frame" );
            Gui.Checkbox( "角色¦Actors", ref Renderer.ShowCharacters );
            Gui.Checkbox( "绑定点¦Bind points", ref Renderer.ShowBindPoints );
            Gui.Checkbox( "镜头震动和模糊¦Camera shake and blur", ref Renderer.ShowCamera );
            ImGui.Separator();
            Gui.Checkbox( "显示选中方块/描边¦Show selection outline", ref ShowOutlines );
            if( ShowOutlines ) {
                ImGui.SetNextItemWidth( 180 * ImGuiHelpers.GlobalScale );
                ImGui.ColorEdit4( Gui.T( "方块颜色与透明度¦Outline colour" ) + "##OutlineColor", ref OutlineColor, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf );
            }
            ImGui.EndPopup();
        }
        if( Skill == null && Runtime != null ) foreach( var trigger in Runtime.Triggers.Take( 4 ) ) {
            ImGui.SameLine();
            if( Gui.Button( $"触发 {trigger}¦Trigger {trigger}" ) ) { Runtime.Fire( trigger ); Playing = true; }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( trigger == 0 ? "游戏让特效结束时的触发：看它怎么收尾¦Pulled when the game stops the effect: shows how it ends" : "特效里定义的触发¦A trigger the effect defines" );
        }
        if( Physics.Path.Length == 0 && ( Skill?.Scene ?? Runtime?.Scene ) is { } scene ) {
            ImGui.SameLine();
            ImGui.SetNextItemWidth( 110 * ImGuiHelpers.GlobalScale );
            var distance = scene.TargetDistance;
            if( Gui.SliderFloat( "##target", ref distance, 1, 30, "目标 %.1fm¦target %.1fm" ) ) scene.TargetDistance = distance;
        }
        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.Home, "重置视角¦Reset view" ) ) ResetView();
        ImGui.SameLine();
        Characters.DrawButton();
        ImGui.SameLine();
        Material.DrawButtons();

        ImGui.SameLine();
        if( Gui.Tool( FontAwesomeIcon.SlidersH, "校准¦Calibrate" ) ) Gui.OpenPopup( "##calibration" );
        if( ImGui.BeginPopup( "##calibration" ) ) {
            DrawCalibration();
            ImGui.EndPopup();
        }

        if( !ownBar ) return;
        var frame = ( int )( Skill?.Time ?? Runtime?.Time ?? 0 );
        ImGui.SetNextItemWidth( -1 );
        if( Gui.SliderInt( "##time", ref frame, 0, Length, "帧 %d¦frame %d" ) ) {
            SeekTarget = frame;
            Playing = false;
        }
    }

    private void SoundsPopup() {
        if( ImGui.BeginPopup( "##sounds" ) ) {
            Gui.TextDisabled( "播放时听到的声音¦Sounds heard while playing" );
            for( var i = 0; i < HeardSounds.Count; i++ ) {
                var (path, index) = HeardSounds[i];
                ImGui.PushID( i );
                if( Gui.SmallButton( "试听¦Listen" ) ) Sound.Play( path, index );
                ImGui.SameLine();
                if( Gui.SmallButton( "替换…¦Replace…" ) ) { ImGui.CloseCurrentPopup(); ReplaceSound( path, index ); }
                ImGui.SameLine();
                ImGui.TextUnformatted( $"{System.IO.Path.GetFileName( path )}  #{index}" );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( path );
                ImGui.PopID();
            }
            ImGui.EndPopup();
        }
    }

    private void DrawStatus() {
        if( Skill != null ) {
            Gui.TextDisabled( $"{SkillPath} · {Skill.Time:0}/{Length} ({Skill.Time / FramesPerSecond:0.00}s) · 特效 {Skill.Effects.Count} · 粒子 {Skill.Effects.Sum( e => e.Particles.Count )}¦{SkillPath} · {Skill.Time:0}/{Length} ({Skill.Time / FramesPerSecond:0.00}s) · effects {Skill.Effects.Count} · particles {Skill.Effects.Sum( e => e.Particles.Count )}" );
            if( Skill.Skill.Notes.Count > 0 ) {
                ImGui.SameLine();
                Gui.TextColored( new Vector4( 1, 0.75f, 0.4f, 1 ), $"{Skill.Skill.Notes.Count} 项提示¦{Skill.Skill.Notes.Count} notes" );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( string.Join( '|', Skill.Skill.Notes.Distinct() ).Replace( '|', ( char )10 ) );
            }
            return;
        }
        if( Runtime == null ) {
            Gui.TextDisabled( "无文件¦No file" );
            return;
        }
        Gui.TextDisabled( $"第 {Runtime.Time:0} 帧（{Runtime.Time / FramesPerSecond:0.00} 秒） · 发射器 {Runtime.Emitters.Count} · 粒子 {Runtime.Particles.Count}¦frame {Runtime.Time:0} ({Runtime.Time / FramesPerSecond:0.00}s) · emitters {Runtime.Emitters.Count} · particles {Runtime.Particles.Count}" );
        if( Runtime.Warning != null ) {
            ImGui.SameLine();
            Gui.TextColored( new Vector4( 1, 0.7f, 0.3f, 1 ), Runtime.Warning );
        }
        var held = Runtime.Held.Where( h => h.Key.ChildLimit.Value == h.Value ).Select( h => h.Key ).ToList();
        if( held.Count > 0 ) {
            ImGui.SameLine();
            Gui.TextColored( new Vector4( 1, 0.6f, 0.4f, 1 ), $"{held.Count} 个发射器达到子对象上限（点击调高）¦{held.Count} emitters at their child limit (click to raise)" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "游戏里同时存在的粒子不会超过这个数，多的不会出现：¦In the game no more than this many are there at once:" + ( char )10 + string.Join( ( char )10, held.Select( e => $"{EffectSelection.NameOf( e )}  {e.ChildLimit.Value}" ) ) );
            if( ImGui.IsItemClicked() ) {
                VfxEditor.Standalone.Core.EffectRepair.RaiseLimits( CurrentFile );
                SeekTarget = ( int )Runtime.Time; // at once, not from the next time round
                Selection.Touch();
            }
        }
        if( Renderer.BelowGround.Count > 0 ) {
            ImGui.SameLine();
            var hidden = Renderer.BelowGround.Values.Sum();
            Gui.TextColored( Modern.Amber, $"{FontAwesomeIcon.Mountain.ToIconString()} {hidden} 个粒子在地面下¦{FontAwesomeIcon.Mountain.ToIconString()} {hidden} particles under the ground" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( Gui.T( "这些粒子开了深度测试，又在地面以下，游戏里会被地形挡住看不见（比如星落的地面特效）。把它们的位置抬高到地面以上，或关掉深度测试。在“环境”里可以临时关掉地面遮挡来查看：¦These particles test depth and are under the ground, so the game's terrain hides them. Lift them above the ground or turn off their depth test. Switch off ground occlusion under Surroundings to look at them:" )
                + ( char )10 + string.Join( ( char )10, Renderer.BelowGround.OrderByDescending( b => b.Value ).Take( 12 ).Select( b => $"{b.Key.GetText()}  ×{b.Value}" ) ) );
        }
        if( Renderer.Missing.Count > 0 ) {
            ImGui.SameLine();
            Gui.TextColored( new Vector4( 1, 0.6f, 0.4f, 1 ), $"缺少 {Renderer.Missing.Count} 张贴图¦{Renderer.Missing.Count} textures missing" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "找不到这些贴图，暂时显示为白色。在“贴图”里替换，或打开它们所在的工程：¦Not found, shown white. Replace them under Textures, or open the project they belong to:" + ( char )10 + string.Join( ( char )10, Renderer.Missing ) );
        }
        if( Renderer.Skipped.Count > 0 ) {
            ImGui.SameLine();
            Gui.TextColored( new Vector4( 1, 0.75f, 0.4f, 1 ), "未绘制：¦not drawn: " + string.Join( ", ", Renderer.Skipped.Select( x => $"{x.Key}×{x.Value}" ) ) );
        }
        Look.DrawStatus();
        ImGui.SameLine();
        Gui.TextDisabled( " · 近似预览，非游戏实际效果¦approximate preview" );
    }

    private void HandleCameraInput( Vector2 pos, Vector2 size ) {
        var io = ImGui.GetIO();
        if( ImGui.IsItemHovered() && io.MouseWheel != 0 ) Split.Zoom( io.MouseWheel );
        if( !ImGui.IsItemActive() || Tools.Busy || Physics.Busy || Grabbing?.Invoke() == true ) return;
        var middle = ImGui.IsMouseDragging( ImGuiMouseButton.Middle );
        if( middle && io.KeyCtrl ) Split.Zoom( -io.MouseDelta.Y * 0.05f );
        else if( middle && io.KeyShift || ImGui.IsMouseDragging( ImGuiMouseButton.Right ) ) Split.Pan( io.MouseDelta.X, io.MouseDelta.Y );
        else if( middle || ImGui.IsMouseDragging( ImGuiMouseButton.Left, 4 ) ) Split.Turn( io.MouseDelta.X, io.MouseDelta.Y );
    }

    private void HandleKeys() {
        static bool Key( ImGuiKey key, bool ctrl = false, bool shift = false ) => EffectSelection.Key( key, ctrl, shift );
        var last = Length;
        var now = ( int )( Skill?.Time ?? Runtime?.Time ?? 0 );
        void Seek( int frame ) { SeekTarget = Math.Clamp( frame, 0, last ); Playing = false; }
        if( SkeletonInFront && Key( ImGuiKey.F ) ) FocusBone();
        if( Key( ImGuiKey.Space ) ) Playing = !Playing;
        else if( Key( ImGuiKey.LeftArrow ) ) Seek( now - 1 );
        else if( Key( ImGuiKey.RightArrow ) ) Seek( now + 1 );
        else if( Key( ImGuiKey.LeftArrow, shift: true ) ) Seek( 0 );
        else if( Key( ImGuiKey.RightArrow, shift: true ) ) Seek( last );
        else if( Key( ImGuiKey.Home ) ) ResetView();
        else if( ModelShown != null && Key( ImGuiKey.J ) ) Material.On = !Material.On;
        else if( Key( ImGuiKey.N ) ) ToggleOutliner?.Invoke();
        else if( Key( ImGuiKey.K, shift: true ) ) Playback.AutoKey = !Playback.AutoKey;
        else if( Key( ImGuiKey.Tab ) ) OpenGraph?.Invoke();
        // The numeric keypad's views, also on the number row: from the front, the side and above; Ctrl from the other way.
        // As in Blender (auto perspective): these views are flat until the view is turned by hand; 5 switches flat and deep.
        foreach( var back in new[] { false, true } ) foreach( var (a, b, yaw, pitch) in new[] { (ImGuiKey.Keypad1, ImGuiKey.Key1, 0f, 0f), (ImGuiKey.Keypad3, ImGuiKey.Key3, MathF.PI / 2, 0f), (ImGuiKey.Keypad7, ImGuiKey.Key7, 0f, 1.5f) } )
            if( Key( a, ctrl: back ) || Key( b, ctrl: back ) ) SetView( back ? pitch > 0 ? yaw : yaw + MathF.PI : yaw, back && pitch > 0 ? -pitch : pitch );
        if( Key( ImGuiKey.Keypad5 ) || Key( ImGuiKey.Key5 ) ) (Camera.Orthographic, Camera.FlatByView) = (!Camera.Orthographic, false);
        // Alt + 1…9: the saved views
        for( var n = 0; n < 9; n++ )
            if( ImGui.GetIO().KeyAlt && ( ImGui.IsKeyPressed( ImGuiKey.Key1 + n, false ) || ImGui.IsKeyPressed( ImGuiKey.Keypad1 + n, false ) ) && n < Bookmarks.Count ) Camera.GoTo( Bookmarks[n] );
    }

    /// <summary>Front, side or top: turned there smoothly, flat until turned by hand.</summary>
    private void SetView( float yaw, float pitch ) {
        Camera.GoTo( Camera.Mark( "" ) with { Yaw = yaw, Pitch = pitch, Orthographic = true } );
        Camera.FlatByView = true;
    }

    // ===== A camera animation (MMD) =====

    /// <summary>The view there was before the camera animation took it, and how often the view had been turned by hand by then.</summary>
    private (OrbitCamera.Bookmark View, float Fov, int ByHand)? BeforeTrack;

    /// <summary>While a motion plays with a camera animation, the view is the animation's; turning it by hand lets go and carries on from there.</summary>
    private void FollowTrack() {
        var motion = Physics.Path.Length == 0 && ModelShown == null && ( Skill != null || PoseMode );
        if( BeforeTrack is { } taken && Split.Main.ByHand != taken.ByHand ) {
            CameraTrack.Follow = false;
            BeforeTrack = null;
            Split.Main.Fov = taken.Fov;
            if( !Split.Main.FlatByView ) Split.Main.Orthographic = taken.View.Orthographic;
        }
        if( motion && !Split.Frozen( 0 ) && CameraTrack.Follow && CameraTrack.Current?.At( Skill?.Time ?? Runtime?.Time ?? 0 ) is { } shot ) {
            BeforeTrack ??= (Split.Main.Mark( "" ), Split.Main.Fov, Split.Main.ByHand);
            Split.Main.Show( Caster is { } caster ? shot.Placed( Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position ) ) : shot );
        }
        else if( BeforeTrack is { } before ) {
            BeforeTrack = null;
            Split.Main.Fov = before.Fov;
            Split.Main.Up = Vector3.UnitY;
            Split.Main.GoTo( before.View );
        }
    }

    // ===== Saved views =====

    private static string BookmarksFile => System.IO.Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "cameras.json" );
    private List<OrbitCamera.Bookmark>? SavedViews;
    private string NewViewName = "";
    private int Renaming = -1;

    private List<OrbitCamera.Bookmark> Bookmarks {
        get {
            if( SavedViews != null ) return SavedViews;
            try { SavedViews = File.Exists( BookmarksFile ) ? System.Text.Json.JsonSerializer.Deserialize<List<OrbitCamera.Bookmark>>( File.ReadAllText( BookmarksFile ), ViewJson ) ?? [] : []; }
            catch { SavedViews = []; }
            return SavedViews;
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions ViewJson = new() { WriteIndented = true, IncludeFields = true };

    private void SaveViews() {
        try { File.WriteAllText( BookmarksFile, System.Text.Json.JsonSerializer.Serialize( Bookmarks, ViewJson ) ); }
        catch( Exception e ) { Dalamud.Error( e, "Saving views" ); }
    }

    /// <summary>The view menu: deep or flat, the six sides, and the saved views.</summary>
    private void DrawViews() {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SeparatorText( Gui.T( "投影¦Projection" ) );
        if( Modern.Primary( FontAwesomeIcon.Cube, "透视¦Perspective", !Camera.Orthographic ? Modern.Blue : Modern.Grey ) ) (Camera.Orthographic, Camera.FlatByView) = (false, false);
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.BorderAll, "正交¦Orthographic", Camera.Orthographic ? Modern.Blue : Modern.Grey ) ) (Camera.Orthographic, Camera.FlatByView) = (true, false);
        ImGui.PushTextWrapPos( ImGui.GetCursorPosX() + 330 * s );
        ImGui.TextDisabled( Gui.T( "数字键 5 切换；1/3/7 前/右/顶视图（Ctrl 反方向）自动变正交，拖动旋转后恢复透视¦Key 5 switches; 1/3/7 front/right/top (Ctrl: the other way) go flat until you turn the view" ) );
        ImGui.PopTextWrapPos();
        ImGui.SeparatorText( Gui.T( "视图¦Views" ) );
        var sides = CameraSide.All;
        for( var i = 0; i < sides.Length; i++ ) {
            if( i % 3 != 0 ) ImGui.SameLine();
            if( ImGui.Button( Gui.T( sides[i].Name ), new Vector2( 70 * s, 0 ) ) ) SetView( sides[i].Yaw, sides[i].Pitch );
        }
        if( CameraTrack.Current is { } track ) {
            ImGui.SeparatorText( Gui.T( "镜头动画¦Camera animation" ) );
            var follow = CameraTrack.Follow;
            if( ImGui.Checkbox( $"{Gui.T( "跟随¦Follow" )} {track.Name}###followtrack", ref follow ) ) CameraTrack.Follow = follow;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "播放动作时预览按导入的镜头走。手动转动视角会自动取消¦The preview follows the imported camera while the motion plays. Turning the view by hand lets go" );
        }
        ImGui.SeparatorText( Gui.T( "镜头书签¦Saved views" ) );
        var views = Bookmarks;
        if( views.Count == 0 ) ImGui.TextDisabled( Gui.T( "还没有保存的镜头。调好视角后在下面起名保存¦No saved views yet: set the view, then name and save it below" ) );
        for( var i = 0; i < views.Count; i++ ) {
            ImGui.PushID( i );
            var view = views[i];
            if( Renaming == i ) {
                var name = view.Name;
                ImGui.SetNextItemWidth( 200 * s );
                if( ImGui.IsWindowAppearing() || !ImGui.IsAnyItemActive() ) ImGui.SetKeyboardFocusHere();
                if( ImGui.InputText( "##rename", ref name, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll ) || ImGui.IsItemDeactivated() ) {
                    views[i] = view with { Name = name.Trim().Length > 0 ? name.Trim() : view.Name };
                    Renaming = -1;
                    SaveViews();
                }
            }
            else if( ImGui.Selectable( $"{( i < 9 ? $"Alt+{i + 1}  " : "" )}{view.Name}{( view.Orthographic ? Gui.T( "（正交）¦ (flat)" ) : "" )}", false, ImGuiSelectableFlags.NoAutoClosePopups, new Vector2( 230 * s, 0 ) ) ) Camera.GoTo( view );
            if( Renaming != i ) {
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.Pen, "改名¦Rename", "rename" ) ) Renaming = i;
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.Sync, "用当前视角覆盖¦Replace with the view now", "update" ) ) { views[i] = Camera.Mark( view.Name ); SaveViews(); }
                ImGui.SameLine();
                if( i > 0 && Modern.Icon( FontAwesomeIcon.ArrowUp, "上移¦Move up", "up" ) ) { (views[i - 1], views[i]) = (views[i], views[i - 1]); SaveViews(); }
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.Trash, "删除¦Delete", "delete" ) ) { views.RemoveAt( i ); SaveViews(); ImGui.PopID(); break; }
            }
            ImGui.PopID();
        }
        ImGui.SetNextItemWidth( 200 * s );
        var add = Gui.InputTextWithHint( "##newview", $"{Gui.T( "镜头¦View" )} {views.Count + 1}", ref NewViewName, 64, ImGuiInputTextFlags.EnterReturnsTrue );
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.Bookmark, "保存当前视角¦Save this view", Modern.Blue ) || add ) {
            views.Add( Camera.Mark( NewViewName.Trim().Length > 0 ? NewViewName.Trim() : $"{Gui.T( "镜头¦View" )} {views.Count + 1}" ) );
            NewViewName = "";
            SaveViews();
        }
    }

    // ===== Whole skills =====

    private SkillPlayer Skill;
    private string SkillPath = "";
    /// <summary>The skill being played, for the arrangement window.</summary>
    /// <summary>Why a mod's own shader is not shown, for those that are not.</summary>
    public IEnumerable<string> ShaderProblems => Renderer.ShaderProblems;
    public SkillPlayer? PlayingSkill => Skill;
    public string PlayingSkillPath => SkillPath;
    private string SkillBones = "";
    private string SkillQuery = "";
    private string SkillError = "";
    private List<(string Path, string Label)> SkillChoices = [];

    /// <summary>Plays an action timeline (chara/action/….tmb): its animations and all its effects.</summary>
    public void PlaySkill( string path ) => Play( path, () => SkillTimeline.Load( path, CharacterSetup.Current.Race ) );

    /// <summary>Plays one animation of a .pap with its embedded timeline.</summary>
    public void PlayClip( byte[] pap, int clip, string name ) => Play( name, () => SkillTimeline.OfClip( pap, clip, CharacterSetup.Current.Race, name ) );

    public readonly PhysicsView Physics = new();
    public readonly SkeletonPanel Skeletons = new();
    private VfxEditor.PhybFormat.PhybFile SeenPhysics;

    /// <summary>Shows the open .phyb moving a character.</summary>
    public void PlayPhysics( string path ) {
        SkillError = "";
        try {
            var fresh = path != Physics.Path;
            var timeline = Physics.Start( path );
            Play( System.IO.Path.GetFileName( path ), () => timeline, true );
            Skill.Endless = true;
            Again = () => PlayPhysics( path );
            if( PhysicsView.Open() is { } open ) Physics.Show( Skill, open.File, Split, fresh );
        }
        catch( Exception e ) { SkillError = e.Message; }
    }

    // ===== The preview follows the editor in front =====

    private object? FrontWas;
    private string SkeletonShown = "";
    private (string Source, int Changes, HashSet<string> Names) SkeletonBones = ("", 0, []);

    /// <summary>
    /// With the physics editor in front its file is shown at work, with the skeleton editor the character stands with its
    /// bones drawn (those of the open file marked), and back with the effect editor the effect plays again.
    /// </summary>
    private void FollowEditor( (VfxEditor.PhybFormat.PhybFile File, string Path)? physics ) {
        if( !Gui.Modern || FollowGear( Gui.ShownEditor?.Group ) || StaysOnOption( Gui.ShownEditor?.Group ) || Gui.ShownEditor?.Group is not { } front ) return;
        var came = front != FrontWas;
        if( came && FrontWas == ( object? )Plugin.SklbManager && Physics.Path.Length == 0 ) CharacterSetup.GiveBack(); // the user's own again
        FrontWas = front;
        if( front == ( object? )Plugin.PhybManager ) {
            if( physics is { } open && open.Path != Physics.Path ) PlayPhysics( open.Path );
            if( came ) Renderer.ShowCharacters = true;
        }
        else if( front == ( object? )Plugin.SklbManager ) {
            var doc = Plugin.SklbManager.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
            var source = doc?.AutomationSummary()["source"]?.ToString() ?? "";
            if( came ) Renderer.ShowCharacters = true;
            if( doc != null && (source, doc.File.Command.Changes) != (SkeletonBones.Source, SkeletonBones.Changes) ) SkeletonBones = (source, doc.File.Command.Changes, [.. doc.File.Bones?.Bones.Select( b => b.Name.Value ) ?? []]);
            // Someone to wear it: standing, when nothing else is playing
            if( doc != null && ( Skill == null && Runtime == null || came && Physics.Path.Length > 0 || SkeletonShown.Length > 0 ) && SkeletonShown != source ) {
                Physics.Close();
                CharacterSetup.GiveBack();
                PhysicsStage.Dress( source );
                StandFor( source );
            }
            else if( came && SkeletonShown.Length > 0 && SkeletonShown == source ) PhysicsStage.Dress( source );
        }
        else if( front == ( object? )Plugin.PapManager ) {
            // An animation shows by itself: the one chosen in the editor (the one the file was opened for at first), again
            // when another is chosen or the file is replaced (back from Blender)
            var doc = Plugin.PapManager.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
            if( doc?.File is { } pap && pap.Havok.Length >= 16 ) {
                global::VfxEditor.Standalone.Editor.PapMotionPanel.Choose( pap );
                if( !global::VfxEditor.Standalone.Editor.PapMotionPanel.Front( pap ) && ( pap.AnimationsDropdown.GetSelected() ?? pap.Animations.FirstOrDefault() ) is { } item ) {
                    var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( pap ), item.GetName(), pap.Command.Changes);
                    var edited = key.Item1 == ClipShown.File && key.Item2 == ClipShown.Clip;
                    if( key != ClipShown && !( edited && ImGui.IsAnyItemActive() ) ) {
                        // The same animation, changed (posed, fitted, undone): it goes on from where it is
                        var (at, running, stood) = (Skill == null ? 0 : ( int )Skill.Time, Playing, StandingCreature?.Code);
                        ClipShown = key;
                        try {
                            PlayClip( pap.ToBytes(), pap.Animations.IndexOf( item ), item.GetName() );
                            if( edited ) (SeekTarget, Playing) = (at, running);
                            if( StandingCreature?.Code != stood ) FramePerson(); // a mouse and a dragon need another distance
                        }
                        catch( Exception e ) { Dalamud.Error( e, "Animation preview" ); }
                    }
                }
            }
        }
        else if( front == ( object? )Plugin.TmbManager ) {
            // A skill's timeline plays by itself, with the edits made to it
            var doc = Plugin.TmbManager.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
            var source = doc?.AutomationSummary()["source"]?.ToString() ?? "";
            if( source.EndsWith( ".tmb", StringComparison.OrdinalIgnoreCase ) && !System.IO.Path.IsPathRooted( source ) && source != TimelineShown ) {
                TimelineShown = source;
                // One that plays already goes on from where it is
                try { if( Skill == null || !source.Equals( PlayingSkillPath, StringComparison.OrdinalIgnoreCase ) ) PlaySkill( source ); }
                catch( Exception e ) { Dalamud.Error( e, "Timeline preview" ); }
            }
        }
        else if( front == ( object? )Plugin.MdlManager ) ShowModelFile();
        else if( front == ( object? )Plugin.MtrlManager ) ShowMaterialModelFile();
        if( front != ( object? )Plugin.MdlManager && front != ( object? )Plugin.MtrlManager && ModelShown != null ) PutModelAway();
        if( front == ( object? )Plugin.AvfxManager && came && ( Physics.Path.Length > 0 || SkeletonShown.Length > 0 ) ) {
            CloseSkill();
            SkeletonShown = "";
        }
    }

    // ===== A model file on its own (or paired with an open .mtrl) =====

    private SceneProp? ModelShown;
    private (int File, string Source, string Mod, int MtrlStamp) ModelKey;
    private bool ActorsWereHidden;
    public string ModelNote = "";
    private double LastMtrlProbe;
    private int MtrlStamp;
    private int LastMtrlCmdHash;

    /// <summary>Returns live bytes of a .mtrl currently open in the material editor if its game/replace path or filename matches.</summary>
    private static byte[]? OpenMaterialBytes( string path ) {
        if( Plugin.MtrlManager == null || string.IsNullOrEmpty( path ) || SkillReplace.Paused || EffectMod.Shown != null ) return null;
        var norm = path.Replace( '\\', '/' ).TrimStart( '/' );
        var fileName = System.IO.Path.GetFileName( norm );
        foreach( var manager in Plugin.MtrlManager.Managers ) {
            foreach( var doc in manager.Documents ) {
                if( doc?.File == null ) continue;
                var sum = doc.AutomationSummary();
                var rep = ( sum["replace"]?.ToString() ?? "" ).Replace( '\\', '/' ).TrimStart( '/' );
                var src = ( sum["source"]?.ToString() ?? "" ).Replace( '\\', '/' ).TrimStart( '/' );
                if( rep.Equals( norm, StringComparison.OrdinalIgnoreCase ) || src.Equals( norm, StringComparison.OrdinalIgnoreCase )
                    || ( fileName.Length > 0 && ( System.IO.Path.GetFileName( rep ).Equals( fileName, StringComparison.OrdinalIgnoreCase ) || System.IO.Path.GetFileName( src ).Equals( fileName, StringComparison.OrdinalIgnoreCase ) ) ) ) {
                    try { return doc.File.ToBytes(); }
                    catch { return null; }
                }
            }
        }
        return null;
    }

    /// <summary>Detects edits to open .mtrl files (throttled ~4Hz) so 3D equipment models hot-reload their material colors.</summary>
    private void PollMtrlEdits() {
        var now = ImGui.GetTime();
        if( now - LastMtrlProbe < 0.25 ) return;
        LastMtrlProbe = now;
        var h = new HashCode();
        if( Plugin.MtrlManager != null ) {
            foreach( var manager in Plugin.MtrlManager.Managers ) {
                foreach( var doc in manager.Documents ) {
                    if( doc?.File == null ) continue;
                    h.Add( System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( doc.File ) );
                    h.AddBytes( doc.File.ToBytes() ); // all of it: one colour is six bytes
                }
            }
        }
        if( h.ToHashCode() is var seen && seen != LastMtrlCmdHash ) {
            LastMtrlCmdHash = seen;
            MtrlStamp++;
            MdlMaterials.Forget();
        }
    }

    /// <summary>
    /// The .mdl open in the model editor, shown by itself where the character stands (the character steps aside while
    /// it is), with its materials' colours; the camera turns to it when another is opened.
    /// </summary>
    private void ShowModelFile() {
        PollMtrlEdits();
        var doc = Plugin.MdlManager.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
        if( doc?.File is not { } file ) { if( ModelShown != null ) PutModelAway(); return; }
        var summary = doc.AutomationSummary();
        var replace = summary["replace"]?.ToString();
        var source = !string.IsNullOrEmpty( replace ) ? replace : ( summary["source"]?.ToString() ?? "model.mdl" );
        var mod = EffectMod.Current?.Source ?? "";
        var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( file ), source, mod, MtrlStamp);
        if( key == ModelKey && ModelShown != null ) return;
        var reframe = ModelShown == null || ModelKey.File != key.Item1 || ModelKey.Source != key.Item2;
        DisplayModelProp( source, file.ToBytes(), key, reframe, liveMtrl: false );
    }

    /// <summary>When editing a .mtrl, automatically previews its matching .mdl equipment/weapon model with live material edits.</summary>
    private void ShowMaterialModelFile() {
        PollMtrlEdits();
        var doc = Plugin.MtrlManager?.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
        if( doc?.File == null ) { if( ModelShown != null ) PutModelAway(); return; }
        var summary = doc.AutomationSummary();
        var replace = summary["replace"]?.ToString();
        var mtrlPath = !string.IsNullOrEmpty( replace ) ? replace : ( summary["source"]?.ToString() ?? "" );
        var mdlPath = MdlMaterials.ModelForMaterial( mtrlPath );
        if( string.IsNullOrEmpty( mdlPath ) ) { if( ModelShown != null ) PutModelAway(); return; }
        var mod = EffectMod.Current?.Source ?? "";
        var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( doc.File ), mdlPath, mod, MtrlStamp);
        if( key == ModelKey && ModelShown != null ) return;
        var reframe = ModelShown == null || ModelKey.Source != mdlPath;
        if( ModelBytes( mdlPath ) is not { } data ) { if( ModelShown != null ) PutModelAway(); return; }
        DisplayModelProp( mdlPath, data, key, reframe, liveMtrl: true );
    }

    /// <summary>A model as it is now: what stands in for it, or the game's; null when it cannot be read.</summary>
    private static byte[]? ModelBytes( string path ) {
        try {
            var local = EffectMod.Resolve( path ) ?? GameOverlay.Resolve( path );
            return local != null ? System.IO.File.ReadAllBytes( local ) : Dalamud.GameFileExists( path ) ? Dalamud.DataManager.GetFile( path )?.Data : null;
        }
        catch { return null; }
    }

    private void DisplayModelProp( string source, byte[] data, (int File, string Source, string Mod, int MtrlStamp) key, bool reframe, bool liveMtrl ) {
        var first = ModelShown == null;
        RemoveModelProp();
        ModelKey = key;
        try {
            ModelShown = SceneProps.Add( source, data );
            ModelShown.Position = Vector3.Zero;
            if( !liveMtrl && Gui.Modern ) Gui.ToFront( Title );
            if( first ) ActorsWereHidden = Stage.HideActors;
            Stage.HideActors = true;
            var model = ModelShown.Model;
            var low = new Vector3( float.MaxValue );
            var high = new Vector3( float.MinValue );
            foreach( var (p, _) in model.Triangles ) { low = Vector3.Min( low, p ); high = Vector3.Max( high, p ); }
            if( reframe ) {
                var extent = Math.Max( 0.05f, ( high - low ).Length() );
                foreach( var camera in Split.Free ) {
                    camera.Stop(); // a view on its way would win
                    (camera.Target, camera.Distance) = (( low + high ) / 2, extent * 1.4f + 0.2f);
                }
            }
            var prefix = liveMtrl ? "实时材质联动预览 " : "";
            var prefixEn = liveMtrl ? "Live material preview: " : "";
            ModelNote = $"{prefix}{System.IO.Path.GetFileName( source )}：{model.TriangleCount} 个三角形，{model.Parts.Count} 个材质，{( high - low ).X:0.00}×{( high - low ).Y:0.00}×{( high - low ).Z:0.00} m"
                + $"¦{prefixEn}{System.IO.Path.GetFileName( source )}: {model.TriangleCount} triangles, {model.Parts.Count} materials, {( high - low ).X:0.00}×{( high - low ).Y:0.00}×{( high - low ).Z:0.00} m";
        }
        catch( Exception e ) {
            ModelShown = null;
            ModelNote = $"模型显示不出来：{e.Message}¦The model could not be shown: {e.Message}";
        }
    }

    private void RemoveModelProp() {
        if( ModelShown != null ) SceneProps.All.Remove( ModelShown );
        ModelShown = null;
    }

    /// <summary>Back from the model editor: the model goes, the character comes back.</summary>
    private void PutModelAway() {
        RemoveModelProp();
        Stage.HideActors = ActorsWereHidden;
        ModelKey = default;
        ModelNote = "";
    }

    /// <summary>The animation (file and name) and the skill timeline last shown by themselves, so they start once.</summary>
    private (int File, string Clip, int Changes) ClipShown;
    private string TimelineShown = "";

    // ===== Something being replaced =====

    private CharacterSetup? Dressed; // the character shown wearing what is replaced; the user's own waits
    private string? SwapShown;

    /// <summary>Shows a piece of gear worn, or a creature in its idle, as it is now or as it was before it was replaced; null puts the character back as it was.</summary>
    public void ShowThing( ModelSwap.Thing? thing, bool original ) {
        SkillReplace.Paused = original;
        (Gear, GearBefore, GearStamp, ModelKey) = (thing, original, MtrlStamp, default);
        try {
            if( Dressed != null && CharacterSetup.Current == Dressed ) CharacterSetup.GiveBack();
            Dressed = null;
            var setup = CharacterSetup.Current;
            if( thing == null ) {
                if( SkillPath == SwapShown ) CloseSkill();
                SwapShown = null;
                if( ModelShown != null ) PutModelAway();
                return;
            }
            var again = SwapShown == thing.Name && SkillPath == thing.Name; // the view stays as it was turned
            SwapShown = thing.Name;
            Creature.Forget();
            ModelSwap.Show( thing );
            Renderer.ShowCharacters = IsOpen = true;
            float middle = 1, far = 3.2f;
            if( thing.Creature ) {
                if( ModelSwap.IdleOf( thing ) is not { } path || CharacterSetup.ReadCharacterFile( path ) is not { } pap ) return;
                var idle = Posables.Idle( new PapClips( pap, path ).Clips );
                Play( thing.Name, () => SkillTimeline.OfClip( pap, idle, setup.Race, thing.Name ) );
                if( Skill?.Skill.Actor?.Model is { Triangles.Count: > 0 } model ) {
                    var tall = Math.Clamp( model.Triangles.Max( t => t.Position.Y ), 0.1f, 30 );
                    (middle, far) = (tall / 2, tall * 2 + 0.6f);
                }
            }
            else {
                Dressed = Newtonsoft.Json.JsonConvert.DeserializeObject<CharacterSetup>( Newtonsoft.Json.JsonConvert.SerializeObject( setup ) )!;
                Dressed.Race = ModelSwap.RaceFor( thing, setup.Race );
                foreach( var path in ModelSwap.ModelsFor( thing, Dressed.Race ) ) {
                    if( CharacterSetup.SlotOf( path )?.Slot is not { } slot ) continue;
                    if( thing.Kind == "offHand" ) slot = EquipSlot.OffHand;
                    Dressed.Parts[slot] = new() { Path = path };
                }
                CharacterSetup.Borrow( Dressed );
                StandFor( thing.Name );
                SkeletonShown = "";
                if( thing.Kind is "head" or "ears" or "neck" ) (middle, far) = (1.55f, 1.4f);
            }
            if( Skill != null ) Skill.Endless = true;
            if( !again && !( GearAlone && ModelShown != null ) ) Split.Show( new( "", new Vector3( 0, middle, 0 ), 0.5f, 0.12f, far, false ) );
        }
        catch( Exception e ) { SkillError = e.Message; Dalamud.Error( e, "Model swap preview" ); }
        finally {
            SkillReplace.Paused = false;
            if( original ) MdlMaterials.Forget();
        }
    }

    /// <summary>What stands in the preview instead of a person; null for a person.</summary>
    public Creature? StandingCreature => Skill?.Skill.Actor;

    /// <summary>A minion, mount, monster or weapon stands in the preview to be posed.</summary>
    /// <returns>Why it does not, or empty.</returns>
    public string ShowCreature( ModelSwap.Thing thing ) {
        Renderer.ShowCharacters = true;
        Play( thing.Name, () => Posables.Stand( thing ) );
        if( SkillError.Length > 0 ) return SkillError;
        if( Skill != null ) Skill.Endless = true;
        FramePerson();
        return "";
    }

    /// <summary>The open animation plays on whom it was made for; without one the character stands.</summary>
    public void ShowOwn( VfxEditor.PapFormat.PapFile? animation ) {
        if( animation != null && ( animation.AnimationsDropdown.GetSelected() ?? animation.Animations.FirstOrDefault() ) is { } item ) PlayClip( animation.ToBytes(), animation.Animations.IndexOf( item ), item.GetName() );
        else StandFor( "idle" );
        FramePerson();
    }

    /// <summary>The one a skill is aimed at: in the way while posing.</summary>
    public void ShowTarget( bool on ) => Renderer.ShowTarget = on;

    /// <summary>Looks at the whole character from a little to the side, filling most of the picture's height.</summary>
    public void FramePerson() {
        if( StandingCreature is { } creature ) {
            // All of it, whatever its shape
            var points = creature.Model.Triangles.Count > 0 ? creature.Model.Triangles.Select( t => new Vector3( t.Position.X, t.Position.Y, t.Position.Z ) ) : creature.Skeleton.WorldMatrices().Select( m => m.Translation );
            var (low, high) = (new Vector3( float.MaxValue ), new Vector3( float.MinValue ));
            foreach( var p in points ) (low, high) = (Vector3.Min( low, p ), Vector3.Max( high, p ));
            Split.Show( new( "", ( low + high ) / 2, 0.7f, 0.15f, Math.Clamp( ( high - low ).Length(), 0.2f, 60 ) / 1.6f / MathF.Tan( Camera.Fov / 2 ), false ) );
            return;
        }
        var tall = PreviewScene.ActorModel is { Height: > 0.2f } model ? model.Height : Caster is { Skeleton: { } skeleton } ? skeleton.WorldMatrices().Max( m => m.Translation.Y ) : 1.75f;
        Split.Show( new( "", new Vector3( 0, tall / 2, 0 ), 0.45f, 0.08f, tall / 0.7f / ( 2 * MathF.Tan( Camera.Fov / 2 ) ), false ) );
    }

    /// <summary>Stands the default character in idle stance when entering Pose Mode with nothing loaded yet.</summary>
    public void EnsureIdleCharacter() {
        if( Caster != null ) return;
        Renderer.ShowCharacters = true;
        StandFor( "idle" );
    }

    private void StandFor( string source ) {
        SkeletonShown = source;
        if( StandInBody.On ) {
            if( PreviewScene.ActorSkeleton == null ) CharacterSetup.Current.Apply();
            Play( System.IO.Path.GetFileName( source ), () => SkillTimeline.Still( source, 120 ) );
            if( Skill != null ) Skill.Endless = true;
            return;
        }
        var motions = PhysicsStage.Motions( null );
        if( motions.Count == 0 ) return;
        var (_, pap, clip) = motions.FirstOrDefault( m => m.Label.Contains( "Idle" ) && !m.Label.Contains( "Battle" ) ) is { Pap: not null } idle ? idle : motions[0];
        var name = System.IO.Path.GetFileName( source );
        Play( name, () => SkillTimeline.OfClip( Dalamud.DataManager.GetFile( pap ).Data, clip, CharacterSetup.Current.Race, name ) );
        if( Skill != null ) Skill.Endless = true;
    }

    private static VfxEditor.SklbFormat.SklbFile? OpenSkeleton => Plugin.SklbManager.Managers.Select( m => m.ActiveDocument?.File ).FirstOrDefault( f => f?.Bones != null );
    private bool SkeletonInFront => Gui.Modern && Gui.ShownEditor?.Group == ( object? )Plugin.SklbManager;

    private static bool PhysicsInFront => Gui.Modern && Gui.ShownEditor?.Group == ( object? )Plugin.PhybManager;

    /// <summary>With the skeleton editor in front: every bone of the character, those of the open file brighter, the one chosen marked with what it hangs on.</summary>
    private void DrawSkeleton( ImDrawListPtr draw, bool hovered ) {
        if( !SkeletonInFront || Caster is not { Skeleton: { } skeleton } caster ) return;
        var file = OpenSkeleton;
        var chosen = file?.Bones.Chosen;
        var (picked, above) = (chosen?.Name.Value, chosen?.Parent?.Name.Value);
        var waiting = BonePick.Waiting;
        var mouse = ImGui.GetMousePos();
        string? nearest = null;
        var best = waiting ? 16f : 12f;
        for( var i = 0; i < skeleton.Count; i++ ) {
            var name = skeleton.Names[i];
            if( ScreenOf( caster.Bone( name ) ) is not { } at ) continue;
            var own = SkeletonBones.Names.Contains( name );
            var parent = skeleton.Parents[i];
            var faint = picked != null && !waiting && name != picked && name != above;
            if( parent >= 0 && ScreenOf( caster.Bone( skeleton.Names[parent] ) ) is { } up ) draw.AddLine( up, at, name == picked ? 0xFF52B8F2 : own ? faint ? 0x7040C8FF : 0xC040C8FF : 0x40FFFFFF, name == picked ? 3 : own ? 1.5f : 1 );
            draw.AddCircleFilled( at, name == picked ? 6 : name == above ? 5 : own ? 3 : 2, name == picked ? 0xFFFFB45A : name == above ? 0xFF52B8F2 : own ? faint ? 0x9040C8FF : 0xFF40C8FF : 0x90FFFFFF );
            var distance = Vector2.Distance( at, mouse );
            if( distance < best && ( !waiting || BonePick.Fits( name ) ) ) (best, nearest) = (distance, name);
        }
        Vector2? Place( string? name ) => name == null || skeleton.IndexOf( name ) < 0 ? null : ScreenOf( caster.Bone( name ) );
        void Name( string? name, uint color, bool left = false ) {
            if( Place( name ) is not { } at ) return;
            at += new Vector2( left ? -9 - ImGui.CalcTextSize( name! ).X : 9, -9 );
            draw.AddText( at + new Vector2( 1 ), 0xC0000000, name );
            draw.AddText( at, color, name );
        }
        // Side by side, so that they do not run into each other
        var leftmost = Place( picked ) is { } p1 && Place( above ) is { } p2 && p1.X < p2.X;
        Name( above, 0xFF52B8F2, !leftmost && above != null && picked != null );
        Name( picked, 0xFFFFB45A, leftmost );
        if( BonePick.Shown is { } over && skeleton.IndexOf( over ) >= 0 && ScreenOf( caster.Bone( over ) ) is { } there ) { draw.AddCircle( there, 8, 0xFFFFB45A, 0, 2.5f ); Name( over, 0xFFFFB45A ); }
        if( waiting ) draw.AddText( LastCorner + new Vector2( 12, 9 + LabelHeight ), 0xFFFFFFFF, Gui.T( "点一根骨骼，Esc 取消¦Click a bone, Esc to stop" ) );
        if( !hovered || nearest == null ) return;
        // A click chooses the bone, or gives it to the field that waits for one
        if( ImGui.IsMouseReleased( ImGuiMouseButton.Left ) && Vector2.Distance( ImGui.GetIO().MouseClickedPos[0], mouse ) < 4 && !BonePick.Offer( nearest ) && file?.Bones.Named( nearest ) is { } bone ) {
            file.Bones.Chosen = bone;
            VfxEditor.Standalone.Reveal.Show( bone );
        }
        if( nearest != picked && ScreenOf( caster.Bone( nearest ) ) is { } p ) {
            draw.AddCircle( p, 7, 0xFFFFFFFF, 0, 2 );
            draw.AddText( p + new Vector2( 8, -8 ), 0xFFFFFFFF, nearest + ( VfxEditor.Standalone.Editor.BoneNames.Of( nearest ) is { } c ? " " + c : "" ) );
        }
    }

    /// <summary>Goes up to the bone chosen in the skeleton editor.</summary>
    private void FocusBone() {
        if( Caster is not { Skeleton: { } skeleton } caster || OpenSkeleton?.Bones.Chosen is not { } bone || skeleton.IndexOf( bone.Name.Value ) < 0 ) return;
        var at = caster.Bone( bone.Name.Value );
        foreach( var camera in Split.Free ) camera.GoTo( camera.Goal with { Target = at, Distance = Math.Min( camera.Goal.Distance, 0.9f ) } );
    }

    /// <summary>The physics file's parts, in the outliner's place.</summary>
    public bool PhysicsPanel() => Physics.Path.Length > 0 && Physics.Panel();

    /// <summary>The list of the physics or skeleton file being worked on, in the pose panel's place. False when neither is in front.</summary>
    public bool RigPanel( VfxEditor.FileManager.FileManagerGroupBase? working ) {
        if( working == ( object? )Plugin.PhybManager && Plugin.PhybManager.Managers.Select( m => m.ActiveDocument?.File ).FirstOrDefault( f => f != null ) is { } physics ) Physics.DrawList( physics );
        else if( working == ( object? )Plugin.SklbManager && OpenSkeleton is { } skeleton ) Skeletons.DrawTree( skeleton );
        else return false;
        return true;
    }

    private void CloseSkill() {
        Skill = null;
        Physics.Close();
        CharacterSetup.HoldWeapon( null );
    }

    private Action Again = () => { };

    private void Play( string path, Func<SkillTimeline> load, bool physics = false ) {
        try {
            if( !physics ) Physics.Close();
            Again = () => Play( path, load );
            var distance = ( Skill?.Scene ?? Runtime?.Scene )?.TargetDistance ?? 6;
            SkillBones = CharacterSetup.Current.SkeletonKey;
            PhysicsSway.OpenFile = OpenPhysics;
            HeardSounds.Clear();
            if( path != SkillPath ) CustomLength = null;
            Skill = new SkillPlayer( load(), distance ) { OpenFile = OpenEffect, Heard = Hear, CustomLength = CustomLength };
            Sound.Refresh();
            SkillPath = path;
            SkillError = "";
            Playing = true;
            IsOpen = true;
            Accumulator = 0;
        }
        catch( Exception e ) { SkillError = e.Message; }
    }

    /// <summary>The physics file open in the editor for a path: the game's own, or a local file of the same name.</summary>
    private static VfxEditor.PhybFormat.PhybFile OpenPhysics( string path ) {
        foreach( var manager in Plugin.PhybManager.Managers ) foreach( var doc in manager.Documents ) {
            var source = doc.AutomationSummary()["source"]?.ToString();
            if( doc.File != null && source != null && System.IO.Path.GetFileName( source ).Equals( System.IO.Path.GetFileName( path ), StringComparison.OrdinalIgnoreCase ) ) return doc.File;
        }
        return null;
    }

    /// <summary>The editor's copy of an effect, so edits to it show the next time the skill reaches it.</summary>
    private static AvfxFile OpenEffect( string path ) {
        if( EffectMod.Shown != null ) return null; // an option of a pack is seen as it is in the pack
        var file = global::VfxEditor.Standalone.Core.EffectMod.Resolve( path );
        foreach( var manager in Plugin.AvfxManager.Managers ) foreach( var doc in manager.Documents ) {
            var source = doc.AutomationSummary()["source"]?.ToString();
            // One's own effect that was put in place of the skill's names the skill's path as what it replaces
            if( doc.File != null && ( path.Equals( doc.AutomationSummary()["replace"]?.ToString(), StringComparison.OrdinalIgnoreCase )
                || source != null && ( source.Equals( path, StringComparison.OrdinalIgnoreCase ) || source.Equals( file, StringComparison.OrdinalIgnoreCase ) ) ) ) return doc.File;
        }
        return null;
    }

    /// <summary>Reads the playing skill's files again, staying at the frame and paused or playing as it is.</summary>
    public void ReloadSkill() {
        if( Skill == null || Physics.Path.Length > 0 ) return;
        var (at, running, error) = (SeekTarget >= 0 ? SeekTarget : ( int )Skill.Time, Playing, SkillError);
        Again();
        (SeekTarget, Playing) = (at, running);
    }

    /// <summary>The preview shows the open effect by itself again.</summary>
    public void LeaveSkill() { if( Skill != null && Physics.Path.Length == 0 ) CloseSkill(); }

    /// <summary>Why the last skill did not play; empty when it did.</summary>
    public string SkillProblem => SkillError;

    private void UpdateSkill( float deltaSeconds ) {
        if( SkillBones != CharacterSetup.Current.SkeletonKey ) {
            // Other bones, the same moment
            if( Physics.Path.Length > 0 ) Again(); else ReloadSkill();
            SkillBones = CharacterSetup.Current.SkeletonKey;
        }
        if( SeekTarget >= 0 ) {
            Skill.Reset();
            while( Skill.Time < SeekTarget ) Skill.Step();
            SeekTarget = -1;
            Accumulator = 0;
        }
        else if( Playing ) {
            Accumulator += deltaSeconds * FramesPerSecond * Speed;
            var steps = Math.Min( ( int )Accumulator, 8 );
            Accumulator -= ( int )Accumulator;
            if( Playback.Wrap( Skill.Time ) is { } back ) { SeekTarget = back; return; }
            for( var i = 0; i < steps; i++ ) {
                if( Skill.Finished ) {
                    if( Loop ) Skill.Reset();
                    else { Playing = false; break; }
                }
                Skill.Step();
            }
            // Effects step 30 times a second; the body moves smoothly in between.
            Skill.Scene.Refresh();
            Skill.Pose( Math.Max( 0, Skill.Time - 1 + ( float )Accumulator ) );
        }
        else if( Physics.Path.Length > 0 && Skill.Sway != null ) {
            // Paused while trying out physics: the body holds still, so bones are easy to pick, but the chains go on
            // moving, so pulling at one shows how it swings
            PhysicsClock += deltaSeconds * FramesPerSecond;
            var steps = Math.Min( ( int )PhysicsClock, 4 );
            PhysicsClock -= ( int )PhysicsClock;
            for( var i = 0; i < steps; i++ ) Skill.Pose( Math.Max( 0, Skill.Time - 1 + ( float )Accumulator ), true, true );
        }
    }

    private double PhysicsClock;

    /// <summary>Sends what is being edited to Blender (Ctrl+B); null when there is no link.</summary>
    public Action? SendBlender;
    public Func<bool> BlenderConnected = () => false;
    /// <summary>Shows the changed files in the running game, through the bridge plugin.</summary>
    public Action? SendGame;
    public Action? StopGame;
    public Func<bool> IsLive = () => false;
    public Action<bool> SetLive = _ => { };
    /// <summary>What "send to game" plays, for its tooltip.</summary>
    public Func<string?> GamePlays = () => null;
    /// <summary>Where an effect plays in the game, and whether it loops.</summary>
    public GameStagingMenu? Staging;

    /// <summary>Starts a new row when the button would not fit after what is already on this one.</summary>
    private static void Fit( string label ) {
        var width = ImGui.CalcTextSize( Gui.T( label ) ).X + ImGui.GetStyle().FramePadding.X * 2;
        if( ImGui.GetContentRegionAvail().X < width ) ImGui.NewLine();
    }

    private void DrawSendButtons() {
        if( SendBlender != null ) {
            Fit( "发送到 Blender¦Send to Blender" );
            var connected = BlenderConnected();
            if( connected ) ImGui.PushStyleColor( ImGuiCol.Text, Playback.PlayingColorV );
            if( Gui.Button( "发送到 Blender¦Send to Blender" ) ) SendBlender();
            if( connected ) ImGui.PopStyleColor();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( ( connected ? "Blender 已连接（绿色）。" : "Blender 未连接：打开装了 FFXIV VFX 插件的 Blender。" )
                + "\n在动作编辑器里发送当前动作（带角色），在骨架编辑器里发送骨骼，其他时候发送特效（选中了发射器或粒子时只发选中的）。\n在 Blender 侧栏 FFXIV 页点“发送回编辑器”就会回到这里。快捷键 Ctrl+B"
                + "¦" + ( connected ? "Blender is connected (green). " : "Blender is not connected: open Blender with the FFXIV VFX add-on. " )
                + "Sends the animation (with the character) from the animation editor, the skeleton from the skeleton editor, otherwise the effect (only the selected emitters or particles, if any).\nSend to editor in Blender's FFXIV sidebar brings it back. Ctrl+B" );
            ImGui.SameLine();
        }
        if( SendGame != null ) {
            Fit( "发送到游戏¦Send to game" );
            var what = GamePlays();
            if( Gui.Button( "发送到游戏¦Send to game" ) ) SendGame();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把改过的文件作为临时模组放进正在运行的游戏，再播放" + ( what ?? "正在编辑的内容" )
                + "（需要游戏里的 VFX Studio 插件，/vfxstudio 查看状态）¦Puts the changed files into the running game as a temporary mod, then plays what is being edited (needs the VFX Studio plugin in the game; /vfxstudio shows it)" );
            ImGui.SameLine();
            if( Staging != null ) {
                Fit( Staging.Label );
                Staging.Draw();
                ImGui.SameLine();
            }
            Fit( "实时同步¦Live" );
            var live = IsLive();
            if( Gui.Checkbox( "实时同步¦Live", ref live ) ) SetLive( live );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "每次改动停手 0.6 秒后自动发送到游戏并重新播放¦Sends each change to the game 0.6 s after it and plays it again" );
            ImGui.SameLine();
            Fit( "停止¦Stop" );
            if( Gui.Button( "停止¦Stop##game" ) ) StopGame?.Invoke();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "停止游戏里正在播放的内容，循环的特效也会停下¦Stops what plays in the game, looping effects too" );
        }
    }

    private void DrawSkillButton() {
        if( Physics.Path.Length == 0 && Gui.Button( Skill == null ? "技能…¦Skill…" : "切换技能…¦Change skill…" ) ) {
            SearchSkills();
            Gui.OpenPopup( "##skills" );
        }
        // An effect plays in its skill: with the character's animation and the skill's other effects
        if( Skill == null && Physics.Path.Length == 0 && ActivePath() is { } effect ) {
            var owners = SkillIndex.ForEffect( effect );
            if( owners.Count > 0 ) {
                ImGui.SameLine();
                if( owners.DistinctBy( s => s.Timeline ).Count() == 1 ) {
                    if( Gui.Button( $"在技能里播放：{owners[0].Name}¦Play in its skill: {owners[0].Name}" ) ) PlaySkill( owners[0].Timeline );
                }
                else {
                    if( Gui.Button( $"在技能里播放（{owners.Count}）…¦Play in a skill ({owners.Count})…" ) ) Gui.OpenPopup( "##owners" );
                    if( ImGui.BeginPopup( "##owners" ) ) {
                        foreach( var skill in owners.Take( 60 ) )
                            if( Gui.Selectable( $"{skill.Name}  {skill.Job}{( skill.Pvp ? " PvP" : "" )}##{skill.Id}" ) ) { PlaySkill( skill.Timeline ); ImGui.CloseCurrentPopup(); }
                        ImGui.EndPopup();
                    }
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "角色做这个技能的动作，这个特效（含正在改的）和技能的其他特效一起播放¦The character performs the skill; this effect, as edited, plays with the others" );
            }
        }
        if( Skill != null ) {
            if( Physics.Path.Length == 0 ) ImGui.SameLine();
            if( Gui.Button( Physics.Path.Length > 0 ? "退出物理¦Close physics" : "退出技能¦Close skill" ) ) { CloseSkill(); return; }
            if( Physics.Path.Length == 0 && Skill.Skill.Motions.FirstOrDefault() is { } motion && Skill.Skill.PapOf( motion ) is { } pap ) {
                ImGui.SameLine();
                if( Gui.Button( "编辑动作¦Edit animation" ) ) EditMotion( pap, motion.Clip.Name );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"在动作编辑器里打开 {motion.Clip.Name}（{pap}）¦Open {motion.Clip.Name} ({pap}) in the animation editor" );
            }
            if( Gui.Modern ) ImGui.SameLine();
            if( Physics.Path.Length > 0 && Physics.Controls( Skill ) ) PlayPhysics( Physics.Path );
            if( Physics.Path.Length > 0 ) return;
            Gui.Checkbox( "摇摆¦Physics", ref PhysicsSway.Enabled );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "头发和衣物按物理文件摆动（近似）。打开角色的 .phyb 编辑，这里立即生效¦Hair and clothes sway by the .phyb files; one open in the editor is used live" );
            if( PhysicsSway.Enabled ) {
                ImGui.SameLine();
                ImGui.SetNextItemWidth( 140 * ImGuiHelpers.GlobalScale );
                var wind = MathF.Abs( PhysicsSway.Steady.Z );
                if( Gui.SliderFloat( "##wind", ref wind, 0, 20, "风 %.0f¦wind %.0f" ) ) PhysicsSway.Steady = new Vector3( 0, 0, -wind );
            }
        }
        if( Physics.Path.Length == 0 && PhysicsView.Open() is { } file ) {
            ImGui.SameLine();
            if( Gui.Button( "物理¦Physics" ) ) PlayPhysics( file.Path );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在角色上预览打开的 .phyb¦Shows the open .phyb on a character" );
        }
        SkillPicker();
    }

    private void SkillPicker() {
        ImGui.SetNextWindowSize( new Vector2( 620, 460 ) * ImGuiHelpers.GlobalScale );
        if( !ImGui.BeginPopup( "##skills" ) ) return;
        Gui.TextDisabled( "播放整段技能：角色动作加全部特效¦Play a whole skill: the animation and every effect" );
        ImGui.SetNextItemWidth( -1 );
        if( Gui.InputTextWithHint( "##query", "搜索，或输入 chara/action/….tmb¦search, or type a path", ref SkillQuery, 256 ) ) SearchSkills();
        if( SkillError.Length > 0 ) Gui.TextColored( new Vector4( 1, 0.5f, 0.4f, 1 ), SkillError );
        ImGui.BeginChild( "##list" );
        foreach( var (path, label) in SkillChoices ) {
            if( !Gui.Selectable( label + "##" + path, path == SkillPath ) ) continue;
            PlaySkill( path );
            if( SkillError.Length == 0 ) ImGui.CloseCurrentPopup();
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    private void SearchSkills() {
        var words = SkillQuery.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
        bool Match( string text ) => words.All( w => text.Contains( w, StringComparison.OrdinalIgnoreCase ) );
        SkillChoices = [.. global::VfxEditor.Standalone.Core.EffectMod.Files( "tmb" ).Where( e => SkillTimeline.IsSkill( e.GamePath ) )
            .Select( e => (e.GamePath, $"{e.Option}   {e.GamePath[13..]}") ).Where( x => Match( x.Item2 ) )];
        if( words.Length > 0 ) SkillChoices.AddRange( global::VfxEditor.Standalone.Core.SkillCatalog.Search( SkillQuery ).Take( 100 ).Select( s => (s.Timeline, $"{s.Name}  {s.Job}{( s.Pvp ? " PvP" : "" )}##{s.Id}") ) );
        SkillChoices.AddRange( global::VfxEditor.Standalone.Core.PathIndex.Search( SkillQuery.Length > 0 ? SkillQuery : "chara/action", "tmb" ).Where( SkillTimeline.IsSkill ).Take( 300 ).Select( p => (p, p[13..]) ) );
        if( SkillTimeline.IsSkill( SkillQuery ) ) SkillChoices.Insert( 0, (SkillQuery.Trim(), SkillQuery) );
    }

    public void Dispose() { Sound.Dispose(); Look.Dispose(); Renderer.Dispose(); DisposeSplit(); }

    /// <summary>The ground and what is behind: how it looks, how high it is, and whether it hides effects as the game's terrain does.</summary>
    private void DrawEnvironment() {
        var s = ImGuiHelpers.GlobalScale;
        Modern.Title( "环境¦Surroundings", 1.15f );
        ImGui.Spacing();
        Look.Draw();
        ImGui.Separator();
        Gui.Checkbox( "地面遮挡特效（和游戏一致）¦The ground hides effects (as in the game)", ref Renderer.GroundOccludes );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "游戏里地形会挡住地面以下的特效，软粒子在和地面相交处会淡出。打开后预览也这样，地面看不见时同样生效。¦In the game the terrain hides what is under it, and soft particles fade where they meet it. On, the preview does the same, with the ground shown or not." );
        Gui.Checkbox( "显示地面¦Show the ground", ref Renderer.ShowGround );
        ImGui.SameLine();
        Gui.ColorEdit3( "##groundcolour", ref Unsafe.As<Vector4, Vector3>( ref Renderer.GroundColor ), ImGuiColorEditFlags.NoInputs );
        ImGui.SetNextItemWidth( 220 * s );
        var opacity = Renderer.GroundColor.W;
        if( Gui.SliderFloat( "地面不透明度¦Ground opacity", ref opacity, 0, 1, "%.2f" ) ) Renderer.GroundColor.W = opacity;
        ImGui.SetNextItemWidth( 220 * s );
        Gui.SliderFloat( "地面高度（米）¦Ground height (m)", ref Renderer.GroundHeight, -2, 2, "%.2f" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "角色站在 0。调高可以模拟站在低处、台阶，看特效会不会穿进地里¦The character stands at 0. Raise it to see what sinks into higher ground or steps" );
        if( Gui.SmallButton( "高度归零¦Height to 0" ) ) Renderer.GroundHeight = 0;
        ImGui.Separator();
        Gui.Checkbox( "网格¦Grid", ref Renderer.ShowGrid );
        Gui.ColorEdit4( "背景¦Background", ref Renderer.Background, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha );
        ImGui.SameLine();
        foreach( var (name, colour) in new[] { ("深灰¦Dark", new Vector4( 0.11f, 0.115f, 0.13f, 1 )), ("中灰¦Grey", new Vector4( 0.35f, 0.35f, 0.37f, 1 )), ("黑¦Black", new Vector4( 0, 0, 0, 1 )), ("天空¦Sky", new Vector4( 0.45f, 0.6f, 0.78f, 1 )) } ) {
            if( Gui.SmallButton( name ) ) Renderer.Background = colour;
            ImGui.SameLine();
        }
        ImGui.NewLine();

        ImGui.Separator();
        Modern.Title( "场景模型¦Scene models", 1.1f );
        if( Modern.Primary( FontAwesomeIcon.Cube, "导入模型…¦Import a model…", Modern.Green ) && NativeDialogs.OpenFile( Hwnd, "模型¦Models", "*.mdl;*.glb;*.gltf;*.fbx;*.obj" ) is { } path ) {
            try { SceneProps.Add( path ); PropError = ""; }
            catch( Exception e ) { PropError = e.Message; }
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把 .mdl（模组或游戏的）、glTF、FBX、OBJ 放进预览，看特效和它的关系。模组浏览器和“游戏里的角色”里的 .mdl 也可以直接放进来¦Put a .mdl (from a mod or the game), glTF, FBX or OBJ in the preview to see the effect against it. The mod browser and Character in the game can put .mdl files here too" );
        if( PropError.Length > 0 ) Gui.TextColored( Modern.Red, PropError );
        if( SceneProps.All.Count == 0 ) Gui.TextDisabled( "还没有场景模型¦No scene models yet" );
        for( var i = 0; i < SceneProps.All.Count; i++ ) {
            var prop = SceneProps.All[i];
            ImGui.PushID( $"prop{i}" );
            Gui.Checkbox( "##visible", ref prop.Visible );
            ImGui.SameLine();
            ImGui.TextUnformatted( $"{prop.Name}  ·  {prop.Model.TriangleCount:N0} △" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( prop.Source );
            ImGui.SameLine();
            var remove = Modern.Icon( FontAwesomeIcon.Trash, "移除¦Remove", "remove", Modern.Red );
            ImGui.SetNextItemWidth( 260 * s );
            Gui.DragFloat3( "位置¦Position", ref prop.Position, 0.01f );
            ImGui.SetNextItemWidth( 260 * s );
            Gui.DragFloat3( "旋转¦Rotation", ref prop.Rotation, 0.5f );
            ImGui.SetNextItemWidth( 120 * s );
            Gui.DragFloat( "缩放¦Scale", ref prop.Scale, 0.01f, 0.01f, 100 );
            ImGui.SameLine();
            Gui.Checkbox( "跟着角色¦Follow the character", ref prop.OnCharacter );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "打开后位置相对于施法者，角色移动时一起移动¦On: placed relative to the caster and moves with them" );
            ImGui.PopID();
            if( remove ) { SceneProps.All.RemoveAt( i ); break; }
        }
    }
}
