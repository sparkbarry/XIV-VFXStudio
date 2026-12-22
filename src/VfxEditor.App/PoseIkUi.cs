using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// IK chains, arbitrary multi-bone Joint-Point IK (FABRIK), and Joint Pins:
/// - Orange diamonds / purple dots for 4 built-in 2-bone limbs ("@ik:").
/// - Cyan diamonds + chain links for multi-bone Joint-Point IK ("@jik:") on any bone.
/// - Red/amber rings for pinned fulcrum joints ("@pin:").
/// </summary>
internal sealed partial class PoseWindow {
    private sealed record IkHold( string Track, bool Pole, Vector2 Mouse, Vector3 From );
    private IkHold? IkDrag;
    private string? IkHovered;
    private bool IkHoveredPole;
    private int NewJointIkLen = 3;

    private static readonly Vector4 IkColour = new( 0.95f, 0.55f, 0.20f, 1 );
    private static readonly Vector4 JointIkColour = new( 0.16f, 0.72f, 0.85f, 1 );
    private static readonly Vector4 PinColour = new( 0.90f, 0.34f, 0.34f, 1 );

    /// <summary>Where a bone is drawn now, in model space.</summary>
    private Vector3? BoneNow( string bone ) =>
        preview.Caster is { Skeleton: { } sk, Pose: { } pose } && sk.IndexOf( bone ) is >= 0 and var i && i < pose.Length ? pose[i].Translation : null;

    private Vector3? EndNow( PoseIk.Chain chain ) => BoneNow( chain.End );

    private void SetChain( string track, PoseLayer.Change change, int channel ) {
        PoseLayer.Set( track, Frame, change, true, channel );
        var other = PoseTools.MirrorBone( track );
        if( Follow != PoseTools.Side.None && other != track && PoseLayer.Bones.ContainsKey( other ) ) PoseLayer.Set( other, Frame, PoseTools.MirrorChange( track, change ), true, channel );
        Changed();
    }

    private void AddJointIk( string bone, int len ) {
        if( BoneNow( bone ) is not { } at ) return;
        var track = PoseIk.JointTrack( bone );
        PoseLayer.Remember();
        PoseLayer.Set( track, Frame, new Vector3( 1, Math.Clamp( len, 1, 12 ), 1 ), at, true, null, PoseLayer.MoveKey | PoseLayer.TurnKey );
        Changed();
        Say( $"已为 {bone} 添加 {len} 节关节点 IK¦Added {len}-bone Joint IK on {bone}" );
    }

    private void AddJointPin( string bone ) {
        if( BoneNow( bone ) is not { } at ) return;
        var track = PoseIk.PinTrack( bone );
        PoseLayer.Remember();
        PoseLayer.Set( track, Frame, new Vector3( 1, 0, 0 ), at, true, null, PoseLayer.MoveKey | PoseLayer.TurnKey );
        PoseLayer.SetEase( [(track, Frame)], PoseLayer.Hold );
        Changed();
        Say( $"已钉住关节点 {bone}¦Pinned joint {bone}" );
    }

    private void IkChains( Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.Spacing();
        if( Person ) {
            Modern.Title( "常驻四肢 IK¦Limb IK (2-bone)", 1.05f );
            Modern.Hint( "手或脚始终去够一个目标：可以钉住脚、让手扶在某处，身体怎么动它都不离开¦A hand or foot always reaches a target: pin a foot or rest a hand, and it stays however the body moves" );
            foreach( var chain in PoseIk.Chains ) {
                var track = PoseIk.Track( chain );
                var on = PoseLayer.Bones.ContainsKey( track );
                if( Modern.Primary( chain.Leg ? FontAwesomeIcon.ShoePrints : FontAwesomeIcon.HandPaper, chain.Name, on ? Modern.Green : Modern.Grey ) ) {
                    PoseLayer.Remember();
                    if( on ) PoseLayer.Clear( track );
                    else if( EndNow( chain ) is { } at ) PoseLayer.Set( track, Frame, default, at, true, null, PoseLayer.MoveKey );
                    Changed();
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( on ? "点击去掉这条 IK 链¦Click to take this IK chain off" : "点击加上 IK：目标先放在现在的位置¦Click to add IK, its target where the limb is now" );
                if( chain != PoseIk.Chains[^1] ) Modern.Flow();
            }
        }
        foreach( var track in PoseIk.Tracks.ToList() ) {
            if( PoseIk.Of( track ) is not { } chain ) continue;
            var (target, pole, weight) = PoseIk.At( track, Frame );
            ImGui.PushID( track );
            Modern.Card( "ik", () => {
                Modern.Chip( PoseIk.Label( track ), IkColour, chain.Leg ? FontAwesomeIcon.ShoePrints : FontAwesomeIcon.HandPaper );
                ImGui.SameLine();
                Modern.Chip( pole == null ? "膝肘朝向：自动¦Bend: automatic" : "膝肘朝向：手动¦Bend: set", pole == null ? Modern.Grey : Modern.Purple, FontAwesomeIcon.Compass );
                if( pole != null ) {
                    ImGui.SameLine();
                    if( ImGui.SmallButton( Gui.T( "改回自动¦Automatic" ) ) ) { PoseLayer.Remember(); PoseLayer.RemoveChannels( PoseLayer.Bones[track].Select( k => (track, k.Frame, PoseLayer.SizeKey) ) ); Changed(); }
                }
                ImGui.SetNextItemWidth( Math.Min( 200 * s, ImGui.GetContentRegionAvail().X - 70 * s ) );
                var percent = weight * 100;
                if( Gui.SliderFloat( "IK ⇄ FK", ref percent, 0, 100, "IK %.0f%%" ) ) {
                    if( !IkWeighting ) PoseLayer.Remember();
                    IkWeighting = true;
                    SetChain( track, new( new Vector3( percent / 100, 0, 0 ), target ?? default, pole ?? default ), PoseLayer.TurnKey );
                }
                if( !ImGui.IsItemActive() ) IkWeighting = false;
                if( Modern.Primary( FontAwesomeIcon.Thumbtack, "钉在这里¦Pin here", IkColour ) && EndNow( chain ) is { } here ) {
                    PoseLayer.Remember();
                    SetChain( track, new( new Vector3( 1, 0, 0 ), here, pole ?? default ), PoseLayer.MoveKey | PoseLayer.TurnKey );
                    PoseLayer.SetEase( [(track, Frame)], PoseLayer.Hold );
                    Changed();
                    Say( $"第 {Frame} 帧起钉住 {chain.Name.Split( '¦' )[0]}¦{chain.Name.Split( '¦' )[^1]} pinned from frame {Frame}" );
                }
                Modern.Flow( "从这一帧起跟随动画¦Follow the animation from here", true );
                if( Modern.Secondary( FontAwesomeIcon.Running, "从这一帧起跟随动画¦Follow the animation from here" ) ) {
                    PoseLayer.Remember();
                    SetChain( track, new( Vector3.Zero, target ?? default, pole ?? default ), PoseLayer.TurnKey );
                }
                Modern.Flow( 32 * s );
                if( Modern.Icon( FontAwesomeIcon.Trash, "去掉这条 IK 链¦Take this chain off", "remove", Modern.Red ) ) { PoseLayer.Remember(); PoseLayer.Clear( track ); Changed(); }
            }, edge: IkColour );
            ImGui.PopID();
        }

        // ===== Arbitrary Multi-Bone Joint-Point IK (FABRIK) & Joint Pins =====
        ImGui.Spacing();
        ImGui.Separator();
        Modern.Title( "关节点 IK（任意骨骼多段链）与钉住¦Joint-Point IK (FABRIK) & Pins", 1.05f );
        Modern.Hint( "对任意骨骼建立多节 FABRIK 关节点 IK（如脊柱→头、锁骨→手、尾巴、手指），并可钉住中间关节点作支点。预览里拖青色菱形移动目标，拖红色圆环移动支点¦Multi-bone FABRIK IK on any joint (spine→head, shoulder→hand, tail, fingers) with pinned fulcrum joints. Drag cyan diamonds for targets, red rings for pins" );

        ImGui.SetNextItemWidth( Math.Min( 150 * s, ImGui.GetContentRegionAvail().X - 90 * s ) );
        Gui.SliderInt( "默认链长¦Chain len", ref NewJointIkLen, 1, 10 );
        var canBone = Bone != null && skeleton.IndexOf( Bone ) >= 0;
        if( Modern.Primary( FontAwesomeIcon.Bullseye, canBone ? $"添加关节点 IK ({Bone})¦Add Joint IK ({Bone})" : "先选中一根骨骼¦Select a bone first", JointIkColour, canBone ) && Bone != null ) {
            AddJointIk( Bone, NewJointIkLen );
        }
        Modern.Flow( "钉住关节点¦Pin joint", true );
        if( Modern.Primary( FontAwesomeIcon.Thumbtack, canBone ? $"钉住关节点 ({Bone})¦Pin joint ({Bone})" : "钉住关节点¦Pin joint", PinColour, canBone ) && Bone != null ) {
            AddJointPin( Bone );
        }

        // Quick joint-IK presets
        var presets = new (string Label, string Bone, int Len)[] {
            ("脊柱→头¦Spine→Head", "j_kao", 4),
            ("肩→左手¦Shldr→L Hand", "j_te_l", 3),
            ("肩→右手¦Shldr→R Hand", "j_te_r", 3),
            ("骨盆→左脚¦Hip→L Foot", "j_asi_d_l", 3),
            ("骨盆→右脚¦Hip→R Foot", "j_asi_d_r", 3),
        };
        var tailTip = skeleton.Names.LastOrDefault( n => n.Contains( "sippo", StringComparison.OrdinalIgnoreCase ) );
        var presetList = tailTip != null ? presets.Append( ("尾巴末端¦Tail tip", tailTip, 4) ).ToArray() : presets;
        foreach( var (label, bone, len) in presetList ) {
            if( skeleton.IndexOf( bone ) < 0 ) continue;
            var track = PoseIk.JointTrack( bone );
            var on = PoseLayer.Bones.ContainsKey( track );
            if( ImGui.SmallButton( Gui.T( label ) + ( on ? " ✓" : "" ) + $"##jikp_{bone}" ) ) {
                if( on ) { PoseLayer.Remember(); PoseLayer.Clear( track ); Changed(); }
                else AddJointIk( bone, len );
            }
            if( label != presetList[^1].Item1 ) Modern.Flow( 70 * s );
        }

        foreach( var track in PoseIk.JointTracks.ToList() ) {
            var bone = PoseIk.BoneOf( track );
            var (target, len, keepEnd, weight) = PoseIk.JointAt( track, Frame );
            ImGui.PushID( track );
            Modern.Card( "jik", () => {
                var cn = BoneNames.Of( bone );
                Modern.Chip( cn != null ? $"{bone} {cn}" : bone, JointIkColour, FontAwesomeIcon.Bullseye );
                ImGui.SameLine();
                Modern.Chip( $"{len} 节¦{len} bones", Modern.Grey, FontAwesomeIcon.Link );
                ImGui.SetNextItemWidth( Math.Min( 180 * s, ImGui.GetContentRegionAvail().X - 70 * s ) );
                var pct = weight * 100f;
                if( Gui.SliderFloat( "IK ⇄ FK##jw", ref pct, 0, 100, "IK %.0f%%" ) ) {
                    if( !IkWeighting ) PoseLayer.Remember();
                    IkWeighting = true;
                    SetChain( track, new( new Vector3( pct / 100f, len, keepEnd ? 1 : 0 ), target ?? default, default ), PoseLayer.TurnKey );
                }
                if( !ImGui.IsItemActive() ) IkWeighting = false;

                ImGui.SetNextItemWidth( Math.Min( 150 * s, ImGui.GetContentRegionAvail().X - 90 * s ) );
                var curLen = len;
                if( Gui.SliderInt( "链长¦Chain", ref curLen, 1, 12 ) ) {
                    PoseLayer.Remember();
                    SetChain( track, new( new Vector3( weight, curLen, keepEnd ? 1 : 0 ), target ?? default, default ), PoseLayer.TurnKey );
                }
                ImGui.SameLine();
                var keep = keepEnd;
                if( Gui.Checkbox( "保末端朝向¦Keep rot", ref keep ) ) {
                    PoseLayer.Remember();
                    SetChain( track, new( new Vector3( weight, len, keep ? 1 : 0 ), target ?? default, default ), PoseLayer.TurnKey );
                }
                if( Modern.Primary( FontAwesomeIcon.Thumbtack, "钉在这里¦Pin here", JointIkColour ) && BoneNow( bone ) is { } here ) {
                    PoseLayer.Remember();
                    SetChain( track, new( new Vector3( 1, len, keepEnd ? 1 : 0 ), here, default ), PoseLayer.MoveKey | PoseLayer.TurnKey );
                    PoseLayer.SetEase( [(track, Frame)], PoseLayer.Hold );
                    Changed();
                }
                Modern.Flow( 32 * s );
                if( Modern.Icon( FontAwesomeIcon.Trash, "移除关节点 IK¦Remove Joint IK", "rmjik", Modern.Red ) ) { PoseLayer.Remember(); PoseLayer.Clear( track ); Changed(); }
            }, edge: JointIkColour );
            ImGui.PopID();
        }

        foreach( var track in PoseIk.PinTracks.ToList() ) {
            var bone = PoseIk.BoneOf( track );
            var (pos, weight) = PoseIk.PinAt( track, Frame );
            ImGui.PushID( track );
            Modern.Card( "pin", () => {
                var cn = BoneNames.Of( bone );
                Modern.Chip( $"钉住 {( cn != null ? $"{bone} {cn}" : bone )}¦Pin {bone}", PinColour, FontAwesomeIcon.Thumbtack );
                ImGui.SetNextItemWidth( Math.Min( 180 * s, ImGui.GetContentRegionAvail().X - 70 * s ) );
                var pct = weight * 100f;
                if( Gui.SliderFloat( "权重¦Weight", ref pct, 0, 100, "%.0f%%" ) ) {
                    if( !IkWeighting ) PoseLayer.Remember();
                    IkWeighting = true;
                    SetChain( track, new( new Vector3( pct / 100f, 0, 0 ), pos ?? default, default ), PoseLayer.TurnKey );
                }
                if( !ImGui.IsItemActive() ) IkWeighting = false;
                if( Modern.Secondary( FontAwesomeIcon.Crosshairs, "更新位置¦Snap to now" ) && BoneNow( bone ) is { } here ) {
                    PoseLayer.Remember();
                    SetChain( track, new( new Vector3( weight, 0, 0 ), here, default ), PoseLayer.MoveKey | PoseLayer.TurnKey );
                }
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.Trash, "解除钉住¦Unpin joint", "rmpin", Modern.Red ) ) { PoseLayer.Remember(); PoseLayer.Clear( track ); Changed(); }
            }, edge: PinColour );
            ImGui.PopID();
        }

        if( PoseIk.Tracks.Any() || PoseIk.JointTracks.Any() || PoseIk.PinTracks.Any() ) {
            Modern.Hint( "预览里：橙色菱形=四肢IK目标 · 紫色圆点=膝肘极向量 · 青色菱形=关节点IK目标 · 红色双环=钉住支点¦Preview: orange=limb IK · purple=pole · cyan=Joint IK · red ring=pinned fulcrum" );
        }
    }

    private bool IkWeighting;

    /// <summary>Draws and drags targets, poles, Joint-Point IK handles, and Joint Pins over the 3D preview.</summary>
    private bool IkHandles( ImDrawListPtr draw, ActorRig caster, Standalone.Core.HavokSkeleton skeleton, bool hovered ) {
        var s = ImGuiHelpers.GlobalScale;
        var mouse = ImGui.GetMousePos();
        var actor = Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position );
        Vector2? Screen( Vector3 model ) => preview.ScreenOf( Vector3.Transform( model, actor ) );
        IkHovered = null;
        if( caster.Pose is not { } pose ) return false;

        // 1. Classic 2-bone limb IK handles
        foreach( var track in PoseIk.Tracks.ToList() ) {
            if( PoseIk.Of( track ) is not { } chain ) continue;
            int a = skeleton.IndexOf( chain.Upper ), b = skeleton.IndexOf( chain.Middle ), c = skeleton.IndexOf( chain.End );
            if( a < 0 || b < 0 || c < 0 || a >= pose.Length || b >= pose.Length || c >= pose.Length ) continue;
            var (target, pole, weight) = PoseIk.At( track, Frame );
            var bend = pole ?? PoseIk.NaturalPole( pose[a].Translation, pose[b].Translation, pose[c].Translation, chain.Leg );
            var faded = weight <= 0 ? 0x60u : 0xFFu;
            if( Screen( bend ) is { } p && Screen( pose[b].Translation ) is { } joint ) {
                for( var t = 0f; t < 1; t += 0.1f ) draw.AddLine( Vector2.Lerp( joint, p, t ), Vector2.Lerp( joint, p, t + 0.05f ), 0x00F070C0 | faded << 24, 1.2f );
                var over = Vector2.Distance( p, mouse ) < 8 * s;
                if( pole != null ) draw.AddCircleFilled( p, ( over ? 7 : 5.5f ) * s, 0x00F070C0 | faded << 24 );
                draw.AddCircle( p, ( over ? 7 : 5.5f ) * s, 0x00F070C0 | faded << 24, 0, 2 );
                if( over ) (IkHovered, IkHoveredPole) = (track, true);
            }
            if( target is { } goal && Screen( goal ) is { } g ) {
                if( Screen( pose[c].Translation ) is { } end && Vector2.Distance( end, g ) > 3 ) draw.AddLine( end, g, 0x9040A0F0, 1 );
                var over = Vector2.Distance( g, mouse ) < 9 * s;
                var r = ( over ? 9 : 7 ) * s;
                var colour = 0x0030A0F0 | faded << 24;
                draw.AddQuadFilled( g + new Vector2( 0, -r ), g + new Vector2( r, 0 ), g + new Vector2( 0, r ), g + new Vector2( -r, 0 ), colour );
                draw.AddQuad( g + new Vector2( 0, -r ), g + new Vector2( r, 0 ), g + new Vector2( 0, r ), g + new Vector2( -r, 0 ), 0xFF101010, 1.5f );
                if( over ) (IkHovered, IkHoveredPole) = (track, false);
            }
        }

        // 2. Multi-bone Joint-Point IK handles (cyan diamond + highlighted chain)
        foreach( var track in PoseIk.JointTracks.ToList() ) {
            var endIdx = skeleton.IndexOf( PoseIk.BoneOf( track ) );
            if( endIdx < 0 || endIdx >= pose.Length ) continue;
            var (target, len, _, weight) = PoseIk.JointAt( track, Frame );
            var faded = weight <= 0 ? 0x60u : 0xFFu;
            var chainCol = 0x00E0C030 | ( faded << 24 ); // ABGR cyan-teal
            var cur = endIdx;
            for( var k = 0; k < len; k++ ) {
                var pIdx = skeleton.Parents[cur];
                if( pIdx < 0 || pIdx >= pose.Length ) break;
                if( Screen( pose[pIdx].Translation ) is { } sp && Screen( pose[cur].Translation ) is { } sc ) {
                    draw.AddLine( sp, sc, 0x00E0C030 | ( ( faded / 2 ) << 24 ), 2.2f * s );
                    draw.AddCircleFilled( sp, 3.2f * s, chainCol );
                }
                cur = pIdx;
            }
            if( target is { } goal && Screen( goal ) is { } g ) {
                if( Screen( pose[endIdx].Translation ) is { } end && Vector2.Distance( end, g ) > 3 ) draw.AddLine( end, g, chainCol, 1.4f );
                var over = Vector2.Distance( g, mouse ) < 10 * s;
                var r = ( over ? 9.5f : 7.5f ) * s;
                draw.AddQuadFilled( g + new Vector2( 0, -r ), g + new Vector2( r, 0 ), g + new Vector2( 0, r ), g + new Vector2( -r, 0 ), chainCol );
                draw.AddQuad( g + new Vector2( 0, -r ), g + new Vector2( r, 0 ), g + new Vector2( 0, r ), g + new Vector2( -r, 0 ), 0xFF101010, 1.5f );
                if( over ) (IkHovered, IkHoveredPole) = (track, false);
            }
        }

        // 3. Pinned Fulcrum Joint handles (red double-ring)
        foreach( var track in PoseIk.PinTracks.ToList() ) {
            var (pos, weight) = PoseIk.PinAt( track, Frame );
            if( pos is not { } p || Screen( p ) is not { } gp ) continue;
            var faded = weight <= 0 ? 0x60u : 0xFFu;
            var col = 0x004848F0 | ( faded << 24 ); // ABGR coral-red
            var over = Vector2.Distance( gp, mouse ) < 9 * s;
            var r = ( over ? 8.5f : 6.5f ) * s;
            draw.AddCircle( gp, r, col, 0, 2.2f );
            draw.AddCircleFilled( gp, r * 0.42f, col );
            if( over ) (IkHovered, IkHoveredPole) = (track, false);
        }

        if( preview.Passive ) return false;
        // Dragging in the view's plane
        if( IkDrag == null && hovered && IkHovered != null && !Gizmo.Over && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) {
            Vector3 from;
            if( PoseIk.IsLimbChain( IkHovered ) ) {
                var (target, pole, _) = PoseIk.At( IkHovered, Frame );
                if( IkHoveredPole ) {
                    var chain = PoseIk.Of( IkHovered )!;
                    int a = skeleton.IndexOf( chain.Upper ), b = skeleton.IndexOf( chain.Middle ), c = skeleton.IndexOf( chain.End );
                    from = pole ?? ( a >= 0 && b >= 0 && c >= 0 && a < pose.Length && b < pose.Length && c < pose.Length
                        ? PoseIk.NaturalPole( pose[a].Translation, pose[b].Translation, pose[c].Translation, chain.Leg )
                        : Vector3.Zero );
                }
                else from = target ?? Vector3.Zero;
            }
            else if( PoseIk.IsJointChain( IkHovered ) ) {
                from = PoseIk.JointAt( IkHovered, Frame ).Target ?? Vector3.Zero;
            }
            else {
                from = PoseIk.PinAt( IkHovered, Frame ).Position ?? Vector3.Zero;
            }
            PoseLayer.Remember();
            IkDrag = new( IkHovered, IkHoveredPole, mouse, from );
        }
        if( IkDrag is { } drag ) {
            if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) IkDrag = null;
            else {
                Matrix4x4.Invert( preview.CameraView, out var view );
                Vector3 right = Vector3.Normalize( new Vector3( view.M11, view.M12, view.M13 ) ), up = Vector3.Normalize( new Vector3( view.M21, view.M22, view.M23 ) );
                var centre = Vector3.Transform( drag.From, actor );
                var perMetre = preview.ScreenOf( centre ) is { } m && preview.ScreenOf( centre + right * 0.1f ) is { } side ? Vector2.Distance( m, side ) / 0.1f : 500;
                var moved = mouse - drag.Mouse;
                var world = ( right * moved.X - up * moved.Y ) / Math.Max( perMetre, 1 );
                var model = drag.From + Vector3.Transform( world, Quaternion.Inverse( caster.Rotation ) );
                if( PoseIk.IsLimbChain( drag.Track ) ) {
                    var (target, pole, weight) = PoseIk.At( drag.Track, Frame );
                    if( drag.Pole ) SetChain( drag.Track, new( new Vector3( weight, 0, 0 ), target ?? default, model ), PoseLayer.SizeKey );
                    else SetChain( drag.Track, new( new Vector3( weight, 0, 0 ), model, pole ?? default ), PoseLayer.MoveKey );
                    Gui.SetTooltip( drag.Pole ? Gui.T( "膝肘朝向¦Bend towards" ) : $"{Gui.T( "目标¦Target" )}  {model.X:0.00}, {model.Y:0.00}, {model.Z:0.00}" );
                }
                else if( PoseIk.IsJointChain( drag.Track ) ) {
                    var (_, len, keepEnd, weight) = PoseIk.JointAt( drag.Track, Frame );
                    SetChain( drag.Track, new( new Vector3( weight, len, keepEnd ? 1 : 0 ), model, default ), PoseLayer.MoveKey );
                    Gui.SetTooltip( $"{Gui.T( "关节点 IK 目标¦Joint IK target" )} ({PoseIk.BoneOf( drag.Track )})  {model.X:0.00}, {model.Y:0.00}, {model.Z:0.00}" );
                }
                else {
                    var (_, weight) = PoseIk.PinAt( drag.Track, Frame );
                    SetChain( drag.Track, new( new Vector3( weight, 0, 0 ), model, default ), PoseLayer.MoveKey );
                    Gui.SetTooltip( $"{Gui.T( "钉住支点¦Pinned fulcrum" )} ({PoseIk.BoneOf( drag.Track )})  {model.X:0.00}, {model.Y:0.00}, {model.Z:0.00}" );
                }
            }
        }
        return IkDrag != null || IkHovered != null;
    }
}
