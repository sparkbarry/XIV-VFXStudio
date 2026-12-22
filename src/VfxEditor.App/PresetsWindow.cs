using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Formats.AvfxFormat.Assign;
using VfxEditor.Parsing;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VFXEditor.Formats.AvfxFormat.Curve;
using static VfxEditor.AvfxFormat.Enums;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// After Effects' Effects and Presets: ready-made movements to drop on a layer. Each is dragged onto a node in the outliner,
/// or applied to what is selected; every one is a single undo step and writes ordinary keys, which the timeline then shows.
/// </summary>
internal sealed class PresetsWindow( EffectSelection selection ) {
    /// <summary>The preset being dragged (the outliner takes it when it is dropped on a node).</summary>
    public static Preset? Dragging;

    internal sealed record Preset( string Name, string Help, string Group, Func<PresetsWindow, AvfxFile, List<AvfxNode>, string?> Apply );

    private string Filter = "";

    private static readonly Preset[] All = [
        new( "淡入淡出¦Fade in and out", "粒子出现时从透明变实，消失前再变透明（按粒子寿命）¦The particle fades in when it appears and out before it goes (over its life)", "透明度¦Opacity", ( w, f, n ) => w.Fade( f, n, true, true ) ),
        new( "淡入¦Fade in", "粒子出现时从透明变实¦The particle fades in when it appears", "透明度¦Opacity", ( w, f, n ) => w.Fade( f, n, true, false ) ),
        new( "淡出¦Fade out", "粒子消失前变透明¦The particle fades out before it goes", "透明度¦Opacity", ( w, f, n ) => w.Fade( f, n, false, true ) ),
        new( "闪烁¦Flicker", "透明度快速一明一暗地循环¦The opacity flickers on and off, over and over", "透明度¦Opacity", ( w, f, n ) => w.Flicker( f, n ) ),
        new( "弹出¦Pop in", "出现时从 0 放大，稍微超过再回到原大小¦Grows from nothing, a little past its size and back", "缩放¦Scale", ( w, f, n ) => w.Pop( f, n ) ),
        new( "缩小消失¦Shrink away", "消失前缩小到 0（按粒子寿命）¦Shrinks to nothing before it goes (over its life)", "缩放¦Scale", ( w, f, n ) => w.Shrink( f, n ) ),
        new( "上下浮动¦Float up and down", "在原位置上下轻轻浮动，2 秒一个来回（像月球那几个球）¦Bobs gently up and down where it is, once every 2 seconds (as the moon orbs)", "运动¦Motion", ( w, f, n ) => w.Float( f, n ) ),
        new( "自转¦Spin", "绕竖直轴转圈，2 秒一圈¦Turns round the upright axis, once every 2 seconds", "运动¦Motion", ( w, f, n ) => w.Spin( f, n ) ),
        new( "圆周运动¦Orbit", "绕当前位置水平转圈，半径 1 米，2 秒一圈¦Goes round where it is, level, 1 m out, once every 2 seconds", "运动¦Motion", ( w, f, n ) => new EffectBatch( f, n ).Circle( new Orbit() ) ? null : "选粒子、发射器或灯光¦Pick particles, emitters or lights" ),
        new( "精灵图动画 4×4¦Sprite sheet 4×4", "把第一张贴图当作 4×4 的序列帧循环播放，每格 2 帧（其他尺寸在“贴图库”里）¦Plays the first texture as a 4×4 sheet, 2 frames a cell, looping (other sizes in the texture library)", "贴图¦Texture", ( w, f, n ) => n.OfType<AvfxParticle>().ToList() is { Count: > 0 } p ? new EffectBatch( f, [.. p] ).Flipbook( 4, 4, 0, 2, true ) ? null : "没能设置¦Could not set it" : "选粒子¦Pick particles" ),
    ];

    /// <summary>The list, drawn in the shelf under the outline.</summary>
    public unsafe void Body() {
        if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) && !ImGui.IsMouseReleased( ImGuiMouseButton.Left ) ) Dragging = null;
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##filter", "搜索预设¦Search presets", ref Filter, 64 );
        var file = selection.File;
        var chosen = selection.Nodes.Where( n => n is AvfxParticle or AvfxEmitter or AvfxEffector ).ToList();
        Gui.TextDisabled( file == null ? "先打开一个特效¦Open an effect first"
            : chosen.Count > 0 ? $"拖到大纲或预览里，或双击应用到选中的 {chosen.Count} 个¦Drag onto the outliner or the preview, or double click to apply to the {chosen.Count} selected"
            : "拖到大纲或预览里的粒子、发射器上¦Drag onto a particle or emitter in the outliner or the preview" );
        ImGui.Separator();
        foreach( var group in All.Where( p => Filter.Length == 0 || Gui.T( p.Name ).Contains( Filter, StringComparison.OrdinalIgnoreCase ) || p.Name.Contains( Filter, StringComparison.OrdinalIgnoreCase ) ).GroupBy( p => p.Group ) ) {
            if( !ImGui.CollapsingHeader( Gui.T( group.Key ), ImGuiTreeNodeFlags.DefaultOpen ) ) continue;
            foreach( var preset in group ) {
                ImGui.Selectable( $"  {Gui.T( preset.Name )}###{preset.Name}", false, ImGuiSelectableFlags.AllowDoubleClick );
                if( ImGui.IsItemHovered() ) {
                    Gui.SetTooltip( Gui.T( preset.Help ) );
                    if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) && file != null ) Use( preset, file, chosen );
                }
                if( file != null && ImGui.BeginDragDropSource() ) {
                    Dragging = preset;
                    ImGui.SetDragDropPayload( "EffectPreset", null, 0 );
                    Gui.TextUnformatted( Gui.T( preset.Name ) );
                    Gui.TextDisabled( "放到大纲或预览里的节点上¦Drop on a node in the outliner or the preview" );
                    ImGui.EndDragDropSource();
                }
            }
        }
    }

    /// <summary>Applies a preset (from a drop or a double click) and says what happened.</summary>
    public void Use( Preset preset, AvfxFile file, List<AvfxNode> nodes ) {
        if( nodes.Count == 0 ) { selection.Say( "先在大纲里选粒子或发射器¦Select particles or emitters in the outliner first" ); return; }
        string? problem;
        try { problem = preset.Apply( this, file, nodes ); }
        catch( Exception e ) { problem = e.Message; }
        selection.Touch();
        if( problem != null ) Toasts.Show( problem, true );
        else Toasts.Edited( $"已把“{Gui.T( preset.Name )}”用到 {nodes.Count} 个节点¦Applied {preset.Name} to {nodes.Count} node(s)", file.Command );
    }

    // ===== The presets =====

    private static List<AvfxParticle> Particles( List<AvfxNode> nodes ) => nodes.OfType<AvfxParticle>().ToList();

    /// <summary>Keys on curves, with optional repeating, as one undo step.</summary>
    private static string? Write( AvfxFile file, IEnumerable<(AvfxBase Group, AvfxCurveData Curve, List<(KeyType Type, int Time, float Value)> Keys, bool Loop)> curves ) {
        var commands = new List<ICommand>();
        foreach( var (group, curve, keys, loop) in curves ) {
            if( !group.IsAssigned() ) commands.Add( new AvfxAssignCommand( group, true ) );
            if( !curve.IsAssigned() ) commands.Add( new AvfxAssignCommand( curve, true, recurse: true ) );
            var made = keys.GroupBy( k => k.Time ).Select( g => g.Last() ).OrderBy( k => k.Time ).Select( k => new AvfxCurveKey( curve, k.Type, k.Time, 1, 1, k.Value ) ).ToList();
            commands.Add( new ListSetCommand<AvfxCurveKey>( curve.Keys, made, curve.Cleanup ) );
            if( !curve.PostBehavior.IsAssigned() ) commands.Add( new AvfxAssignCommand( curve.PostBehavior, true ) );
            commands.Add( new ParsedSimpleCommand<CurveBehavior>( curve.PostBehavior.Parsed, loop ? CurveBehavior.Repeat : CurveBehavior.Const ) );
        }
        if( commands.Count == 0 ) return "选中的里没有能用这个预设的¦Nothing selected takes this preset";
        file.Command.AddAndExecute( new CompoundCommand( commands ) );
        return null;
    }

    private string? Fade( AvfxFile file, List<AvfxNode> nodes, bool fadeIn, bool fadeOut ) =>
        Write( file, Particles( nodes ).Select( p => {
            var life = EffectBatch.LifeOf( p );
            var edge = Math.Max( 1, life / 5 );
            var full = CurveEval.Has( p.Color.A ) ? CurveEval.Eval( p.Color.A, life / 2f, 1 ) : 1;
            var keys = new List<(KeyType, int, float)> { (KeyType.Linear, 0, fadeIn ? 0 : full) };
            if( fadeIn ) keys.Add( (KeyType.Linear, edge, full) );
            if( fadeOut ) { keys.Add( (KeyType.Linear, Math.Max( edge + 1, life - edge ), full) ); keys.Add( (KeyType.Linear, life, 0) ); }
            else keys.Add( (KeyType.Linear, life, full) );
            return (( AvfxBase )p.Color, p.Color.A, keys, false);
        } ) );

    private string? Flicker( AvfxFile file, List<AvfxNode> nodes ) =>
        Write( file, Particles( nodes ).Select( p => (( AvfxBase )p.Color, p.Color.A, new List<(KeyType, int, float)> { (KeyType.Linear, 0, 1), (KeyType.Step, 3, 0.15f), (KeyType.Step, 5, 1), (KeyType.Step, 9, 0.4f), (KeyType.Step, 10, 1), (KeyType.Linear, 14, 1) }, true) ) );

    private static IEnumerable<AvfxCurveData> Axes( AvfxCurve3Axis curve ) => [curve.X, curve.Y, curve.Z];

    private string? Pop( AvfxFile file, List<AvfxNode> nodes ) =>
        Write( file, Particles( nodes ).SelectMany( p => Axes( p.Scale ).Select( axis => {
            var size = CurveEval.Has( axis ) ? CurveEval.Eval( axis, 12, 1 ) : 1;
            return (( AvfxBase )p.Scale, axis, new List<(KeyType, int, float)> { (KeyType.Linear, 0, 0), (KeyType.Spline, 7, size * 1.2f), (KeyType.Spline, 11, size) }, false);
        } ) ) );

    private string? Shrink( AvfxFile file, List<AvfxNode> nodes ) =>
        Write( file, Particles( nodes ).SelectMany( p => Axes( p.Scale ).Select( axis => {
            var life = EffectBatch.LifeOf( p );
            var size = CurveEval.Has( axis ) ? CurveEval.Eval( axis, 0, 1 ) : 1;
            return (( AvfxBase )p.Scale, axis, new List<(KeyType, int, float)> { (KeyType.Linear, 0, size), (KeyType.Linear, life * 7 / 10, size), (KeyType.Spline, life, 0) }, false);
        } ) ) );

    private static AvfxCurve3Axis? Position( AvfxNode node ) => node switch { AvfxParticle p => p.Position, AvfxEmitter e => e.Position, _ => null };
    private static AvfxCurve3Axis? Rotation( AvfxNode node ) => node switch { AvfxParticle p => p.Rotation, AvfxEmitter e => e.Rotation, _ => null };

    private string? Float( AvfxFile file, List<AvfxNode> nodes ) =>
        Write( file, nodes.Select( Position ).OfType<AvfxCurve3Axis>().Select( position => {
            var y = CurveEval.Has( position.Y ) ? CurveEval.Eval( position.Y, 0, 0 ) : 0;
            return (( AvfxBase )position, position.Y, new List<(KeyType, int, float)> { (KeyType.Spline, 0, y), (KeyType.Spline, 30, y + 0.15f), (KeyType.Spline, 60, y) }, true);
        } ) );

    private string? Spin( AvfxFile file, List<AvfxNode> nodes ) =>
        Write( file, nodes.Select( Rotation ).OfType<AvfxCurve3Axis>().Select( rotation => {
            var y = CurveEval.Has( rotation.Y ) ? CurveEval.Eval( rotation.Y, 0, 0 ) : 0;
            return (( AvfxBase )rotation, rotation.Y, new List<(KeyType, int, float)> { (KeyType.Linear, 0, y), (KeyType.Linear, 60, y + MathF.Tau) }, true);
        } ) );
}
