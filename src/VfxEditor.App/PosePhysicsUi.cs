using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Rigid-body bone physics and controllable 3D wind field inside the Pose Studio:
/// lets animators attach dynamic rigid chains (mass, stiffness, damping, cone limit, ground/body collisions),
/// control directional wind/gusts/turbulence (driving both .phyb sway and rigid bodies), visualize them in 3D,
/// and bake the simulation into a PoseLayer.
/// </summary>
internal sealed partial class PoseWindow {
    private static readonly Vector4 WindColour = new( 0.22f, 0.72f, 0.88f, 1 );
    private static readonly Vector4 RigidColour = new( 0.34f, 0.78f, 0.48f, 1 );

    private void PhysicsCard( ActorRig caster, HavokSkeleton skeleton ) {
        if( ShowCard == "physics" ) ImGui.SetNextItemOpen( true );
        var open = ImGui.CollapsingHeader( $"{FontAwesomeIcon.Wind.ToIconString()}  {Gui.T( "刚体物理与风力¦Rigid body physics & wind" )}###posephysics" );
        if( ShowCard == "physics" ) { ImGui.SetScrollHereY( 0 ); ShowCard = null; }
        if( !open ) return;

        var s = ImGuiHelpers.GlobalScale;
        var avail = ImGui.GetContentRegionAvail().X;
        var sliderW = Math.Min( 185 * s, Math.Max( 100 * s, avail - 110 * s ) );

        // ===== 1. Wind Force Field =====
        Modern.Card( "wind", () => {
            Modern.Title( "风力场¦Wind force", 1.05f );
            var windOn = PoseWind.Enabled;
            if( Gui.Checkbox( "启用风力（同时驱动头发/裙摆与刚体）¦Enable wind (drives .phyb sway & rigid bodies)", ref windOn ) ) {
                PoseWind.Enabled = windOn;
                if( !windOn ) PhysicsSway.Steady = Vector3.Zero;
            }
            var arrows = PoseWind.ShowArrows;
            if( Gui.Checkbox( "在预览里显示风向箭头¦Show wind arrows in preview", ref arrows ) ) PoseWind.ShowArrows = arrows;

            // Wind presets
            foreach( var (key, label) in new[] { ("off", "无风¦Off"), ("breeze", "微风¦Breeze"), ("strong", "强风¦Strong"), ("storm", "狂风¦Storm"), ("updraft", "上升气流¦Updraft") } ) {
                if( ImGui.SmallButton( Gui.T( label ) + $"##wp_{key}" ) ) {
                    PoseWind.ApplyPreset( key );
                    if( key == "off" ) PhysicsSway.Steady = Vector3.Zero;
                }
                if( key != "updraft" ) Modern.Flow( 58 * s );
            }

            if( PoseWind.Enabled ) {
                ImGui.SetNextItemWidth( sliderW );
                var yaw = PoseWind.YawDeg;
                if( Gui.SliderFloat( "水平风向°¦Yaw°", ref yaw, 0f, 360f, "%.0f°" ) ) PoseWind.YawDeg = yaw;

                ImGui.SetNextItemWidth( sliderW );
                var pitch = PoseWind.PitchDeg;
                if( Gui.SliderFloat( "上下仰角°¦Pitch°", ref pitch, -60f, 60f, "%.0f°" ) ) PoseWind.PitchDeg = pitch;

                ImGui.SetNextItemWidth( sliderW );
                var str = PoseWind.Strength;
                if( Gui.SliderFloat( "风速 m/s¦Speed m/s", ref str, 0f, 25f, "%.1f m/s" ) ) PoseWind.Strength = str;

                ImGui.SetNextItemWidth( sliderW );
                var gust = PoseWind.GustStrength;
                if( Gui.SliderFloat( "阵风幅度¦Gust amp", ref gust, 0f, 15f, "%.1f m/s" ) ) PoseWind.GustStrength = gust;

                ImGui.SetNextItemWidth( sliderW );
                var freq = PoseWind.GustFrequency;
                if( Gui.SliderFloat( "阵风频率¦Gust Hz", ref freq, 0.1f, 4.0f, "%.2f Hz" ) ) PoseWind.GustFrequency = freq;

                ImGui.SetNextItemWidth( sliderW );
                var turb = PoseWind.Turbulence;
                if( Gui.SliderFloat( "湍流扰动¦Turbulence", ref turb, 0f, 1f, "%.2f" ) ) PoseWind.Turbulence = turb;

                var sample = PoseWind.Sample( Frame / 30f );
                Gui.TextDisabled( $"当前风矢量：{sample.X:0.0}, {sample.Y:0.0}, {sample.Z:0.0} m/s¦Wind vector: {sample.X:0.0}, {sample.Y:0.0}, {sample.Z:0.0} m/s" );
            }
        }, edge: WindColour );

        ImGui.Spacing();

        // ===== 2. Rigid Body Physics =====
        Modern.Card( "rigid", () => {
            Modern.Title( "刚体物理¦Rigid body physics", 1.05f );
            Modern.Hint( "给任意骨骼或骨骼链挂上带质量、碰撞和阻尼的刚体物理，响应重力、身体/地面碰撞与风力，并可一键烘焙到动作层¦Attach mass, collisions and spring-damped rigid body physics to any bone chain; responds to gravity, ground/body collisions and wind, and bakes into a PoseLayer" );

            var rbOn = PoseRigidBody.Enabled;
            if( Gui.Checkbox( "启用刚体物理¦Enable rigid bodies", ref rbOn ) ) PoseRigidBody.Enabled = rbOn;
            ImGui.SameLine();
            var showDbg = PoseRigidBody.ShowDebug;
            if( Gui.Checkbox( "显示刚体/碰撞体¦Show debug shapes", ref showDbg ) ) PoseRigidBody.ShowDebug = showDbg;

            ImGui.SetNextItemWidth( sliderW );
            var grav = PoseRigidBody.Gravity;
            if( Gui.SliderFloat( "重力 m/s²¦Gravity", ref grav, -20f, 5f, "%.2f m/s²" ) ) PoseRigidBody.Gravity = grav;

            var canBone = Bone != null && skeleton.IndexOf( Bone ) >= 0;
            if( Modern.Primary( FontAwesomeIcon.Cube, canBone ? $"给 {Bone} 加刚体链¦Add rigid chain ({Bone})" : "先选中根骨骼¦Select root bone", RigidColour, canBone ) && Bone != null ) {
                PoseRigidBody.AddFromBone( skeleton, Bone );
                PoseRigidBody.Enabled = true;
                Say( $"已添加刚体物理链：{Bone}¦Added rigid body chain on {Bone}" );
            }
            Modern.Flow( "自动识别头发/尾巴/裙摆¦Auto-detect hair/tail/skirt", true );
            if( Modern.Secondary( FontAwesomeIcon.Magic, "自动识别头发/尾巴/裙摆¦Auto-detect hair/tail/skirt" ) ) {
                var added = PoseRigidBody.AutoDetect( skeleton );
                if( added > 0 ) PoseRigidBody.Enabled = true;
                Say( added > 0 ? $"自动添加了 {added} 条刚体物理链¦Auto-added {added} rigid chains" : "没有发现新的头发/尾巴/裙摆骨骼（可手动选中任意骨骼添加）¦No new hair/tail/skirt roots found (select any bone to add manually)" );
            }
            Modern.Flow( "重置模拟¦Reset", true );
            if( Modern.Secondary( FontAwesomeIcon.Undo, "重置模拟¦Reset sim" ) ) PoseRigidBody.Reset();

            var canBake = PoseRigidBody.Bodies.Any( b => b.Enabled ) && Playback.Host is { Length: > 0 };
            Modern.Flow( "烘焙刚体到动作层¦Bake rigid bodies", true );
            if( Modern.Primary( FontAwesomeIcon.Download, "烘焙刚体到动作层¦Bake to layer", Modern.Blue, canBake ) && Playback.Host is { } host ) {
                var (from, to) = Playback.Range is { } range && range.End > range.Start ? (range.Start, range.End) : (0, Math.Max( 30, host.Length ));
                PoseLayer.Remember();
                if( preview.BakeRigidBodies( from, to, Gui.T( "刚体物理¦Rigid body" ) ) is { } baked ) {
                    Changed();
                    Say( $"已烘焙刚体物理：{baked.Frames} 帧 · {baked.Bones} 根骨骼 · {baked.Keys} 个关键帧¦Baked rigid bodies: {baked.Frames} frames · {baked.Bones} bones · {baked.Keys} keys" );
                }
            }

            if( PoseRigidBody.Bodies.Count == 0 ) {
                Gui.TextDisabled( "还没有刚体链：选中骨骼点上方按钮，或点“自动识别”¦No rigid chains yet: select a bone or click Auto-detect" );
            }
            for( var i = 0; i < PoseRigidBody.Bodies.Count; i++ ) {
                var body = PoseRigidBody.Bodies[i];
                ImGui.PushID( $"rb_{i}" );
                ImGui.Separator();
                var en = body.Enabled;
                if( Gui.Checkbox( "##en", ref en ) ) body.Enabled = en;
                ImGui.SameLine();
                var cn = BoneNames.Of( body.RootBone );
                var head = $"{body.RootBone}{( cn != null ? " " + cn : "" )} ({body.ChainLength} 节)";
                var bodyOpen = ImGui.TreeNode( $"{head}###rbnode" );
                ImGui.SameLine( Math.Max( ImGui.GetCursorPosX() + 8, ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 28 * s ) );
                if( Modern.Icon( FontAwesomeIcon.Trash, "删除刚体链¦Remove rigid chain", "delrb", Modern.Red ) ) {
                    PoseRigidBody.Bodies.RemoveAt( i );
                    PoseRigidBody.Reset();
                    if( bodyOpen ) ImGui.TreePop();
                    ImGui.PopID();
                    break;
                }
                if( bodyOpen ) {
                    var sw = Math.Min( 165 * s, Math.Max( 90 * s, ImGui.GetContentRegionAvail().X - 95 * s ) );
                    ImGui.SetNextItemWidth( sw );
                    var len = body.ChainLength;
                    if( Gui.SliderInt( "链长¦Chain len", ref len, 1, 12 ) ) { body.ChainLength = len; PoseRigidBody.Reset(); }

                    ImGui.SetNextItemWidth( sw );
                    var mass = body.Mass;
                    if( Gui.SliderFloat( "质量 kg¦Mass", ref mass, 0.1f, 15f, "%.2f kg" ) ) body.Mass = mass;

                    ImGui.SetNextItemWidth( sw );
                    var rad = body.Radius;
                    if( Gui.SliderFloat( "碰撞半径 m¦Radius", ref rad, 0.01f, 0.30f, "%.3f m" ) ) body.Radius = rad;

                    ImGui.SetNextItemWidth( sw );
                    var stiff = body.Stiffness;
                    if( Gui.SliderFloat( "弹性回正¦Stiffness", ref stiff, 0f, 60f, "%.1f" ) ) body.Stiffness = stiff;

                    ImGui.SetNextItemWidth( sw );
                    var damp = body.Damping;
                    if( Gui.SliderFloat( "阻尼¦Damping", ref damp, 0f, 0.95f, "%.2f" ) ) body.Damping = damp;

                    ImGui.SetNextItemWidth( sw );
                    var gScale = body.GravityScale;
                    if( Gui.SliderFloat( "重力倍率¦Gravity×", ref gScale, 0f, 3f, "%.2f" ) ) body.GravityScale = gScale;

                    ImGui.SetNextItemWidth( sw );
                    var wScale = body.WindScale;
                    if( Gui.SliderFloat( "受风倍率¦Wind×", ref wScale, 0f, 3f, "%.2f" ) ) body.WindScale = wScale;

                    ImGui.SetNextItemWidth( sw );
                    var maxAng = body.MaxAngleDeg;
                    if( Gui.SliderFloat( "最大摆角°¦Cone°", ref maxAng, 5f, 180f, "%.0f°" ) ) body.MaxAngleDeg = maxAng;

                    ImGui.SetNextItemWidth( sw );
                    var bounce = body.Bounciness;
                    if( Gui.SliderFloat( "弹性反弹¦Bounce", ref bounce, 0f, 0.9f, "%.2f" ) ) body.Bounciness = bounce;

                    ImGui.SetNextItemWidth( sw );
                    var fric = body.Friction;
                    if( Gui.SliderFloat( "地面摩擦¦Friction", ref fric, 0f, 1f, "%.2f" ) ) body.Friction = fric;

                    var cg = body.CollideGround;
                    if( Gui.Checkbox( "地面碰撞¦Ground", ref cg ) ) body.CollideGround = cg;
                    ImGui.SameLine();
                    var cb = body.CollideBody;
                    if( Gui.Checkbox( "身体碰撞¦Body colliders", ref cb ) ) body.CollideBody = cb;

                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
        }, edge: RigidColour );
        _ = caster;
    }

    /// <summary>Draws animated 3D wind arrows and rigid-body/collider debug shapes over the preview.</summary>
    private void DrawPhysicsDebug( ImDrawListPtr draw, ActorRig caster ) {
        var s = ImGuiHelpers.GlobalScale;
        var actor = Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position );
        Vector2? Screen( Vector3 model ) => preview.ScreenOf( Vector3.Transform( model, actor ) );

        // 1. Animated 3D Wind Arrows
        if( PoseWind.Enabled && PoseWind.ShowArrows ) {
            var now = ( float )ImGui.GetTime();
            var wind = PoseWind.Sample( Frame / 30f );
            var speed = wind.Length();
            if( speed > 0.05f ) {
                var dir = wind / speed;
                var len = Math.Clamp( 0.25f + speed * 0.04f, 0.25f, 0.95f );
                var side = Vector3.Cross( dir, MathF.Abs( dir.Y ) < 0.9f ? Vector3.UnitY : Vector3.UnitX );
                if( side.LengthSquared() > 1e-6f ) side = Vector3.Normalize( side );
                var phase = ( now * ( 0.6f + speed * 0.12f ) ) % 1f;
                for( var row = 0; row < 3; row++ ) {
                    var y = 0.55f + row * 0.48f;
                    var offset = side * ( ( row - 1 ) * 0.22f ) + dir * ( ( phase - 0.5f ) * 0.6f );
                    var p0 = new Vector3( -0.65f, y, 0 ) + offset - dir * ( len * 0.5f );
                    var p1 = p0 + dir * len;
                    if( Screen( p0 ) is { } s0 && Screen( p1 ) is { } s1 ) {
                        draw.AddLine( s0, s1, 0xD0F0D840, 2.2f * s );
                        var v = s1 - s0;
                        var vl = v.Length();
                        if( vl > 8f ) {
                            var u = v / vl;
                            var n = new Vector2( -u.Y, u.X );
                            draw.AddTriangleFilled( s1, s1 - u * ( 9 * s ) + n * ( 4.5f * s ), s1 - u * ( 9 * s ) - n * ( 4.5f * s ), 0xE8F0D840 );
                        }
                    }
                }
            }
        }

        // 2. Rigid body chains & body colliders
        if( PoseRigidBody.ShowDebug && PoseRigidBody.Enabled && PoseRigidBody.Bodies.Count > 0 ) {
            foreach( var col in PoseRigidBody.LiveColliders ) {
                if( Screen( col.A ) is { } sa && Screen( col.B ) is { } sb ) {
                    var edge = Screen( col.A + Vector3.UnitX * col.Radius );
                    var pxR = edge is { } se ? Math.Clamp( Vector2.Distance( sa, se ), 4f * s, 90f * s ) : 12f * s;
                    draw.AddCircle( sa, pxR, 0x45B0B0B0, 16, 1.2f );
                    if( Vector2.Distance( sa, sb ) > 2f ) {
                        draw.AddCircle( sb, pxR, 0x45B0B0B0, 16, 1.2f );
                        draw.AddLine( sa, sb, 0x38B0B0B0, 1.2f );
                    }
                }
            }
            foreach( var live in PoseRigidBody.LiveBodies ) {
                for( var i = 0; i < live.Points.Length; i++ ) {
                    if( Screen( live.Points[i] ) is not { } sp ) continue;
                    if( i > 0 && Screen( live.Points[i - 1] ) is { } prev ) draw.AddLine( prev, sp, 0xD058E080, 2.2f * s );
                    var edge = Screen( live.Points[i] + Vector3.UnitX * live.Config.Radius );
                    var pxR = edge is { } se ? Math.Clamp( Vector2.Distance( sp, se ), 3.5f * s, 45f * s ) : 6f * s;
                    draw.AddCircleFilled( sp, pxR, 0x3558E080 );
                    draw.AddCircle( sp, pxR, 0xD058E080, 14, 1.5f );
                }
            }
        }
    }
}
