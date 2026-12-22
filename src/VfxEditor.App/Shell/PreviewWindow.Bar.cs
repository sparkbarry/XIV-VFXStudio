using System.Numerics;
using global::Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// What is around the picture in the docked interface. Above it: how to look (six things, the same everywhere). Below it: what
/// moves the selection, the skill that plays, and the play bar where no timeline has one.
/// </summary>
internal sealed unsafe partial class PreviewWindow {
    /// <summary>The workspace the preview is in, which says what belongs under it.</summary>
    public Workspace Space = Workspace.All[0];
    /// <summary>The posing tools and the chosen bone's values, while posing.</summary>
    public Action? UnderPose;
    /// <summary>More for the Show menu, from what is being worked on.</summary>
    public Action? ShowMore;
    /// <summary>Opens or closes the lights.</summary>
    public Action? ToggleLights;
    public Func<bool> LightsOpen = () => false;
    /// <summary>The contents of the split view menu. The button is there once this is set.</summary>
    public Action? SplitMenu;

    /// <summary>Opens the character's settings, from a button elsewhere.</summary>
    public bool PickCharacter;

    private bool Full;
    private int FullFrames;

    private void DrawViewBar() {
        var s = ImGuiHelpers.GlobalScale;
        void Menu( FontAwesomeIcon icon, string text, string help, string popup, Action draw ) {
            if( ImGui.Button( $"{icon.ToIconString()} {Gui.T( text )} {FontAwesomeIcon.CaretDown.ToIconString()}##{popup}button" ) ) ImGui.OpenPopup( popup );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( help );
            if( ImGui.BeginPopup( popup ) ) { draw(); ImGui.EndPopup(); }
            ImGui.SameLine( 0, 4 * s );
        }
        Menu( FontAwesomeIcon.Video, "视角¦View", "透视/正交、前后左右顶底、镜头书签、重置（Home）¦Perspective or flat, the six sides, saved views, reset (Home)", "##views", () => {
            PickPicture();
            ImGui.BeginDisabled( Split.Frozen( Split.Active ) );
            if( Modern.Primary( FontAwesomeIcon.Home, "重置视角¦Reset view", Modern.Grey ) ) ResetView();
            DrawViews();
            ImGui.EndDisabled();
        } );
        if( SplitMenu != null ) Menu( FontAwesomeIcon.ThLarge, "分屏¦Split", "同时从几个方向看¦Look from several sides at once", "##split", SplitMenu );
        if( ImGui.Button( $"{FontAwesomeIcon.User.ToIconString()} {Gui.T( "角色¦Character" )} {FontAwesomeIcon.CaretDown.ToIconString()}##characterbutton" ) ) Gui.OpenPopup( "##character" );
        if( PickCharacter ) { PickCharacter = false; Gui.OpenPopup( "##character" ); }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "预览里的角色：种族、装备、外观¦The character in the preview: race, gear, looks" );
        Characters.DrawPopup();
        ImGui.SameLine( 0, 4 * s );
        if( ToggleLights != null ) {
            var on = LightsOpen();
            if( on ) ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
            if( ImGui.Button( $"{FontAwesomeIcon.Lightbulb.ToIconString()} {Gui.T( "灯光¦Lights" )}##lights" ) ) ToggleLights();
            if( on ) ImGui.PopStyleColor();
            ImGui.SameLine( 0, 4 * s );
        }
        Menu( FontAwesomeIcon.Eye, "显示¦Show", "预览里显示什么：角色、地面、网格、描边、整段技能¦What the preview shows: actors, ground, grid, outlines, a whole skill", "##show", DrawShow );
        if( ImGui.Button( $"{( Full ? FontAwesomeIcon.Compress : FontAwesomeIcon.Expand ).ToIconString()} {Gui.T( Full ? "退出全屏¦Leave full screen" : "全屏¦Full screen" )}##full" ) ) ToggleFull();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "F11，Esc 退出¦F11; Esc leaves" );
        if( ModelShown == null && WornGear == null ) return;
        ImGui.SameLine( 0, 4 * s );
        Material.DrawButtons();
    }

    private void DrawShow() {
        var s = ImGuiHelpers.GlobalScale;
        Gui.Checkbox( "角色¦Actors", ref Renderer.ShowCharacters );
        if( Renderer.ShowCharacters ) Gui.Checkbox( "目标假人¦Target dummy", ref Renderer.ShowTarget );
        if( Gear is { Creature: false } ) Gui.Checkbox( $"只看这件：{Gear.Name}¦Only this piece: {Gear.Name}", ref OnlyPiece );
        Gui.Checkbox( "地面¦Ground", ref Renderer.ShowGround );
        Gui.Checkbox( "网格¦Grid", ref Renderer.ShowGrid );
        Gui.Checkbox( "模型显示材质贴图¦Models with their textures", ref Renderer.ShowTextures );
        Gui.Checkbox( "绑定点¦Bind points", ref Renderer.ShowBindPoints );
        Gui.Checkbox( "镜头震动和模糊¦Camera shake and blur", ref Renderer.ShowCamera );
        Gui.Checkbox( "选中的描边¦Outline of the selection", ref ShowOutlines );
        if( ShowOutlines ) {
            ImGui.SameLine();
            ImGui.ColorEdit4( Gui.T( "描边颜色与透明度¦Outline colour" ) + "##OutlineColor", ref OutlineColor, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf );
        }
        if( Gui.BeginMenu( "地面、背景和场景模型¦Ground, background and scene models" ) ) { DrawEnvironment(); ImGui.EndMenu(); }
        ImGui.Separator();
        Gui.Checkbox( "同时播放所有打开的特效¦Play every open effect together", ref PlayAll );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "特效面板里打开的每个 .avfx 都一起播放，从同一帧开始¦Each .avfx open in the effect editor plays too, from the same frame" );
        if( Physics.Path.Length == 0 ) {
            // The picker is a popup of the preview itself: it opens when this menu has closed
            if( Gui.MenuItem( Skill == null ? "放进整段技能里看…¦See it in a whole skill…" : "切换技能…¦Change skill…" ) ) PickSkill = true;
            OwnerItems();
            if( Skill != null && Gui.MenuItem( "退出技能¦Close skill" ) ) CloseSkill();
            if( PhysicsView.Open() is { } file && Gui.MenuItem( "物理：在角色上看打开的 .phyb¦Physics: the open .phyb on a character" ) ) PlayPhysics( file.Path );
        }
        if( Physics.Path.Length == 0 && ( Skill?.Scene ?? Runtime?.Scene ) is { } scene ) {
            ImGui.SetNextItemWidth( 180 * s );
            var distance = scene.TargetDistance;
            if( Gui.SliderFloat( "##target", ref distance, 1, 30, "目标距离 %.1f 米¦target at %.1f m" ) ) scene.TargetDistance = distance;
        }
        if( UnderPose != null && ShowMore is { } more && Gui.BeginMenu( "骨骼、洋葱皮和轨迹¦Bones, onion skin and paths" ) ) { more(); ImGui.EndMenu(); }
        ImGui.Separator();
        if( Gui.BeginMenu( "校准¦Calibrate" ) ) { DrawCalibration(); ImGui.EndMenu(); }
    }

    private void DrawCalibration() {
        Gui.TextDisabled( "文件里没有写明的单位约定，对照游戏调整¦Conventions the files do not state; match them to the game" );
        ImGui.SetNextItemWidth( 220 * ImGuiHelpers.GlobalScale );
        Gui.SliderFloat( "光带宽度系数¦ribbon width", ref PreviewCalibration.RibbonWidth, 0.01f, 2f, "%.3f" );
        ImGui.SetNextItemWidth( 220 * ImGuiHelpers.GlobalScale );
        Gui.SliderFloat( "平面尺寸系数¦plane size", ref PreviewCalibration.PlaneSize, 0.1f, 2f, "%.2f" );
        if( Gui.Button( "恢复默认¦Reset" ) ) PreviewCalibration.Reset();
    }

    // ===== Whole skills =====

    private bool PickSkill;

    /// <summary>The skills the open effect belongs to.</summary>
    private void OwnerItems() {
        if( Skill != null || ActivePath() is not { } effect || VfxEditor.Standalone.Core.SkillIndex.ForEffect( effect ) is not { Count: > 0 } owners ) return;
        if( owners.DistinctBy( o => o.Timeline ).Count() == 1 ) {
            if( Gui.MenuItem( $"在技能里播放：{owners[0].Name}¦Play in its skill: {owners[0].Name}" ) ) PlaySkill( owners[0].Timeline );
        }
        else if( Gui.BeginMenu( $"在技能里播放（{owners.Count}）¦Play in a skill ({owners.Count})" ) ) {
            foreach( var skill in owners.Take( 60 ) ) if( Gui.MenuItem( $"{skill.Name}  {skill.Job}{( skill.Pvp ? " PvP" : "" )}##{skill.Id}" ) ) PlaySkill( skill.Timeline );
            ImGui.EndMenu();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "角色做这个技能的动作，这个特效（含正在改的）和技能的其他特效一起播放¦The character performs the skill; this effect, as edited, plays with the others" );
    }

    /// <summary>The skill or physics being played, under the picture.</summary>
    private void DrawSkillRow() {
        if( Physics.Path.Length > 0 && Skill != null ) {
            if( Gui.Button( "退出物理¦Close physics" ) ) { CloseSkill(); return; }
            ImGui.SameLine();
            if( Physics.Controls( Skill, UnderPose == null ) ) PlayPhysics( Physics.Path );
            return;
        }
        if( Space is not SkillWorkspace || Skill == null ) { // there, another is picked in the list on the left
            if( Gui.Button( Skill == null ? "技能…¦Skill…" : "切换技能…¦Change skill…" ) ) PickSkill = true;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "播放整段技能：角色动作加全部特效¦Play a whole skill: the animation and every effect" );
            if( Skill == null ) return;
            Modern.Flow();
        }
        if( Gui.Button( "退出技能¦Close skill" ) ) { CloseSkill(); return; }
        if( Skill.Skill.Motions.FirstOrDefault() is { } motion && Skill.Skill.PapOf( motion ) is { } pap ) {
            Modern.Flow();
            if( Gui.Button( "编辑动作¦Edit animation" ) ) EditMotion( pap, motion.Clip.Name );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"在动作编辑器里打开 {motion.Clip.Name}（{pap}）¦Open {motion.Clip.Name} ({pap}) in the animation editor" );
        }
        if( !Space.Sway ) return;
        Modern.Flow();
        Gui.Checkbox( "摇摆¦Physics", ref PhysicsSway.Enabled );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "头发和衣物按物理文件摆动（近似）。打开角色的 .phyb 编辑，这里立即生效¦Hair and clothes sway by the .phyb files; one open in the editor is used live" );
        if( !PhysicsSway.Enabled ) return;
        Modern.Flow( 140 * ImGuiHelpers.GlobalScale );
        ImGui.SetNextItemWidth( 140 * ImGuiHelpers.GlobalScale );
        var wind = MathF.Abs( PhysicsSway.Steady.Z );
        if( Gui.SliderFloat( "##wind", ref wind, 0, 20, "风 %.0f¦wind %.0f" ) ) PhysicsSway.Steady = new Vector3( 0, 0, -wind );
    }

    // ===== On the picture =====

    /// <summary>Drawn over the picture's top left corner; null when there is nothing to say there.</summary>
    public Action? Corner;

    private void DrawCorner( Vector2 corner ) {
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos( corner + new Vector2( 8, 8 ) * ImGuiHelpers.GlobalScale + new Vector2( 0, LabelHeight ) );
        // A window of its own over the picture, so that a click on it is not a click on what is behind
        if( ImGui.BeginChild( "##corner", Vector2.Zero, ImGuiChildFlags.AutoResizeX | ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground ) ) Corner?.Invoke();
        ImGui.EndChild();
        ImGui.SetCursorScreenPos( after );
        ImGui.Dummy( Vector2.Zero );
    }

    // ===== Under the picture =====

    private float Under; // how tall it was last time, for the picture's height

    private void DrawUnder() {
        var top = ImGui.GetCursorPosY();
        if( UnderPose is { } pose && ( Space is PoseWorkspace || !ShowTransform ) ) pose();
        else if( ShowTransform && !OnOption && !SkeletonInFront && !PhysicsInFront ) Transform.Draw();
        if( Skill != null || Space.Skills ) DrawSkillRow();
        if( PickSkill ) { PickSkill = false; SearchSkills(); Gui.OpenPopup( "##skills" ); }
        SkillPicker();
        // Time has one set of controls: the panel's below, or these where there is no such panel or it is covered
        if( ( Full || !Playback.TimelineBelow ) && ( Runtime != null || Skill != null ) ) Playback.DrawBar();
        DrawStatus();
        Under = ImGui.GetCursorPosY() - top;
    }

    /// <summary>What goes with the play button, wherever it is: speed, sound, and the effect's triggers.</summary>
    private void DrawPlayTools() {
        ImGui.SetNextItemWidth( 64 * ImGuiHelpers.GlobalScale );
        if( ImGui.BeginCombo( "##speed", $"{Speed:0.##}x" ) ) {
            foreach( var v in new[] { 0.1f, 0.25f, 0.5f, 1f, 2f } ) if( ImGui.Selectable( $"{v:0.##}x", v == Speed ) ) Speed = v;
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "播放速度¦Play speed" );
        ImGui.SameLine();
        DrawSoundTools();
        if( Skill == null && Runtime != null ) foreach( var trigger in Runtime.Triggers.Take( 4 ) ) {
            if( Gui.Button( $"触发 {trigger}¦Trigger {trigger}" ) ) { Runtime.Fire( trigger ); Playing = true; }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( trigger == 0 ? "游戏让特效结束时的触发：看它怎么收尾¦Pulled when the game stops the effect: shows how it ends" : "特效里定义的触发¦A trigger the effect defines" );
            ImGui.SameLine();
        }
    }

    /// <summary>Sound on or off, and the sounds heard, to listen to and replace.</summary>
    public void DrawSoundTools() {
        Gui.Toggle( FontAwesomeIcon.VolumeUp, "声音¦Sound", ref SoundOn );
        ImGui.SameLine();
        if( HeardSounds.Count > 0 ) {
            if( Gui.Tool( FontAwesomeIcon.Music, $"这次播放里的 {HeardSounds.Count} 个声音：试听、替换¦The {HeardSounds.Count} sounds of this playback: listen, replace" ) ) Gui.OpenPopup( "##sounds" );
            ImGui.SameLine();
        }
        SoundsPopup();
    }

    // ===== Full screen =====

    public void ToggleFull() => (Full, FullFrames) = (!Full, 0);

    /// <summary>Begins the window the preview is drawn in: its own, or one over everything while its own keeps its place.</summary>
    private bool BeginView( out bool ended ) {
        ended = false;
        const ImGuiWindowFlags still = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        var shown = Gui.Begin( Title, ref IsOpen, still );
        if( !Full || !Gui.Modern ) return shown;
        if( shown ) Gui.TextDisabled( "预览正在全屏显示¦The preview is full screen" );
        ImGui.End();
        if( !IsOpen ) { Full = false; ended = true; return false; }
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowViewport( view.ID );
        ImGui.SetNextWindowPos( view.WorkPos );
        ImGui.SetNextWindowSize( view.WorkSize );
        if( FullFrames++ < 2 ) ImGui.SetNextWindowFocus();
        return ImGui.Begin( "###FullPreview", still | ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings );
    }

    private void FullKeys() {
        if( !Gui.Modern || ImGui.GetIO().WantTextInput ) return;
        if( ImGui.IsKeyPressed( ImGuiKey.F11, false ) ) ToggleFull();
        else if( Full && !Tools.Busy && !ImGui.IsPopupOpen( "", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel ) && ImGui.IsKeyPressed( ImGuiKey.Escape, false ) ) ToggleFull();
    }

    // ===== Coming back to a workspace =====

    /// <summary>The cameras of the pictures, and what was playing at which frame.</summary>
    public sealed record Moment( OrbitCamera.Shot[] Cameras, object? Playing, int Frame, bool Running );

    private object? PlayingNow => Skill != null ? SkillPath : CurrentFile;
    public Moment Now => new( [.. Split.Cells.Select( c => c.Camera.Now )], PlayingNow, ( int )( Skill?.Time ?? Runtime?.Time ?? 0 ), Playing );

    private (Moment To, int Frames)? Returning;

    public void Return( Moment moment ) {
        foreach( var (cell, shot) in Split.Cells.Zip( moment.Cameras ) ) {
            cell.Camera.GoTo( new( "", shot.Target, shot.Yaw, shot.Pitch, shot.Distance, shot.Orthographic ) );
            cell.Camera.FlatByView = shot.FlatByView;
        }
        Returning = (moment, 120);
    }

    /// <summary>The frame waits until what was playing plays again: an editor coming to the front may take a moment to start it.</summary>
    private void ReturnToMoment() {
        if( Returning is not { } back ) return;
        Returning = back.Frames > 0 ? (back.To, back.Frames - 1) : null;
        if( back.To.Playing == null || !Equals( back.To.Playing, PlayingNow ) || Skill == null && Runtime == null ) return;
        (SeekTarget, Playing, Returning) = (back.To.Frame, back.To.Running, null);
    }

    // ===== Dropped on the picture =====

    /// <summary>Presets and templates dropped on the picture go to what is under the mouse, else to the selection.</summary>
    private void DropTarget( Vector2 corner, Vector2 size ) {
        if( !ImGui.BeginDragDropTarget() ) return;
        EffectDrops.Accept( Selection, () => {
            var under = Runtime == null ? [] : Renderer.Pick( Runtime, Camera, ( ImGui.GetIO().MousePos - corner ) / size );
            return under.Count > 0 && !Selection.Has( under[0] ) ? [under[0]] : [.. Selection.Nodes];
        } );
        ImGui.EndDragDropTarget();
    }
}
