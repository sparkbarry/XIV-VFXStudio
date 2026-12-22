using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Preview character setup: race and base body from the game, slots filled from a Penumbra mod (.pmp / folder) or
/// model files (.mdl, FBX, glTF), and the slot equipment effects bind to.
/// </summary>
internal sealed class CharacterPanel( nint owner ) {
    public static readonly (string Code, string Name)[] Races = [
        ("c0101", "中原人族男¦Hyur Midlander ♂"), ("c0201", "中原人族女¦Hyur Midlander ♀"), ("c0301", "高地人族男¦Highlander ♂"), ("c0401", "高地人族女¦Highlander ♀"),
        ("c0501", "精灵族男¦Elezen ♂"), ("c0601", "精灵族女¦Elezen ♀"), ("c0701", "猫魅族男¦Miqo'te ♂"), ("c0801", "猫魅族女¦Miqo'te ♀"),
        ("c0901", "鲁加族男¦Roegadyn ♂"), ("c1001", "鲁加族女¦Roegadyn ♀"), ("c1101", "拉拉菲尔族男¦Lalafell ♂"), ("c1201", "拉拉菲尔族女¦Lalafell ♀"),
        ("c1301", "敖龙族男¦Au Ra ♂"), ("c1401", "敖龙族女¦Au Ra ♀"), ("c1501", "硌狮族男¦Hrothgar ♂"), ("c1601", "硌狮族女¦Hrothgar ♀"),
        ("c1701", "维埃拉族男¦Viera ♂"), ("c1801", "维埃拉族女¦Viera ♀"),
    ];

    public static string RaceName( string code ) => Races.FirstOrDefault( r => r.Code == code ).Name ?? code;

    private static readonly Dictionary<EquipSlot, string> SlotNames = new() {
        [EquipSlot.Head] = "头¦Head", [EquipSlot.Body] = "身体¦Body", [EquipSlot.Hands] = "手¦Hands", [EquipSlot.Legs] = "腿¦Legs",
        [EquipSlot.Feet] = "脚¦Feet", [EquipSlot.Face] = "脸¦Face", [EquipSlot.Hair] = "头发¦Hair", [EquipSlot.Ears] = "耳饰¦Ears",
        [EquipSlot.Neck] = "项链¦Neck", [EquipSlot.Wrists] = "手镯¦Wrists", [EquipSlot.RingRight] = "右戒¦Ring R", [EquipSlot.RingLeft] = "左戒¦Ring L",
        [EquipSlot.MainHand] = "主手¦Main hand", [EquipSlot.OffHand] = "副手¦Off hand", [EquipSlot.Tail] = "尾巴/耳¦Tail/ears",
    };

    private string Status = "";
    private readonly Dictionary<string, string> PresetLabels = new( StringComparer.OrdinalIgnoreCase );

    private static string Join( string name, string after ) => string.Join( "¦", name.Split( '¦' ).Select( n => $"{n}  {after}" ) );

    private string PresetLabel( string preset ) {
        if( string.IsNullOrEmpty( preset ) ) return "无（f0001 / h0001）¦None (f0001 / h0001)";
        if( PresetLabels.TryGetValue( preset, out var label ) ) return label;
        var name = preset == CharacterSetup.DefaultPreset ? "默认¦Default" : Path.GetFileNameWithoutExtension( preset );
        try { label = Join( name, CharaDat.Read( CharacterSetup.ResolvePreset( preset ) ).Describe() ); }
        catch( Exception e ) { label = Join( name, $"({e.Message})" ); }
        return PresetLabels[preset] = label;
    }

    private void DrawPreset( CharacterSetup setup ) {
        ImGui.SetNextItemWidth( 420 * ImGuiHelpers.GlobalScale );
        if( Gui.BeginCombo( "外观预设¦Preset", PresetLabel( setup.Preset ) ) ) {
            if( Gui.Selectable( PresetLabel( "" ), string.IsNullOrEmpty( setup.Preset ) ) ) { setup.Preset = ""; Apply( setup ); }
            foreach( var preset in setup.PresetChoices() ) {
                if( Gui.Selectable( PresetLabel( preset ), string.Equals( preset, setup.Preset, StringComparison.OrdinalIgnoreCase ) ) ) {
                    try { setup.UsePreset( preset ); Apply( setup ); }
                    catch( Exception e ) { Status = e.Message; }
                }
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( CharacterSetup.ResolvePreset( preset ) );
            }
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "游戏保存的外观数据 FFXIV_CHARA_NN.dat：决定种族、脸、发型、尾巴；未被模组/文件占用的槽位使用它¦Saved appearance data: race, face, hair and tail for slots no mod or file fills" );
        ImGui.SameLine();
        if( Gui.Button( "文件…¦File…##preset" ) ) {
            var path = NativeDialogs.OpenFile( owner, "外观预设¦Appearance preset", "*.dat" );
            if( path != null ) {
                try { setup.UsePreset( path ); Apply( setup ); }
                catch( Exception e ) { Status = e.Message; }
            }
        }
    }

    public void DrawButton() {
        if( Gui.Tool( global::Dalamud.Interface.FontAwesomeIcon.User, "角色¦Character" ) ) Gui.OpenPopup( "##character" );
        DrawPopup();
    }

    /// <summary>What the button opens.</summary>
    public void DrawPopup() {
        ImGui.SetNextWindowSize( new Vector2( 620, 0 ) * ImGuiHelpers.GlobalScale );
        if( !ImGui.BeginPopup( "##character" ) ) return;
        Draw();
        ImGui.EndPopup();
    }

    private void Apply( CharacterSetup setup ) {
        CharacterSetup.Set( setup );
        Status = CharacterSetup.LastError ?? $"已更新，{PreviewScene.ActorModel?.TriangleCount ?? 0} 个三角面¦Updated: {PreviewScene.ActorModel?.TriangleCount ?? 0} triangles";
    }

    private Task<List<string>>? McdfLoading;
    private string McdfName = "";

    /// <summary>A Mare character file dresses the character: its race, look and every mod it wore, in the preview only.</summary>
    private void DrawMcdf( CharacterSetup setup ) {
        if( McdfLoading is { IsCompleted: true } done ) {
            McdfLoading = null;
            if( done.IsFaulted ) Status = done.Exception!.GetBaseException().Message;
            else {
                Apply( setup );
                var notes = done.Result;
                Status = Gui.T( $"{McdfName}：{GameOverlay.Count} 个模组文件只在预览里使用¦{McdfName}: {GameOverlay.Count} mod files, used in the preview only" ) + ( notes.Count > 0 ? "  " + string.Join( "; ", notes ) : "" ) + "  " + Gui.T( Status );
            }
        }
        Modern.Card( "##mcdf", () => {
            var loading = McdfLoading != null;
            if( Modern.Primary( global::Dalamud.Interface.FontAwesomeIcon.UserAstronaut, loading ? "正在解包…¦Unpacking…" : "导入 MCDF 角色…¦Import MCDF character…", Modern.Purple, !loading ) ) {
                var path = NativeDialogs.OpenFile( owner, "Mare 角色数据¦Mare character data", "*.mcdf" );
                if( path != null ) {
                    McdfName = Path.GetFileName( path );
                    McdfLoading = Task.Run( () => setup.UseMcdf( path ) );
                }
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "Mare 导出的 .mcdf：种族、脸、发型、装备和它穿戴的模组（模型、材质、贴图）一起放进预览。只解包到缓存，不写入游戏或 Penumbra¦A .mcdf exported by Mare: race, face, hair, gear and the mods it wore (models, materials, textures) all go into the preview. Unpacked to a cache only; nothing is written to the game or Penumbra" );
            ImGui.SameLine();
            if( !string.IsNullOrEmpty( setup.Mcdf ) ) {
                Modern.Chip( Path.GetFileNameWithoutExtension( setup.Mcdf ), Modern.Purple, global::Dalamud.Interface.FontAwesomeIcon.UserCheck );
                ImGui.SameLine();
                if( Modern.Secondary( global::Dalamud.Interface.FontAwesomeIcon.Times, "不用它¦Remove", !loading ) ) { setup.Mcdf = ""; setup.Parts.Clear(); setup.Preset = CharacterSetup.DefaultPreset; Apply( setup ); }
            }
            else Gui.TextDisabled( "用 Mare 的角色文件当预览人物¦Use a Mare character file as the preview character" );
        } );
    }

    private void Draw() {
        var setup = CharacterSetup.Current;
        Gui.TextDisabled( "预览用的参考角色，按装备槽组装¦Reference character, assembled per equipment slot" );
        DrawPreset( setup );

        ImGui.SetNextItemWidth( 240 * ImGuiHelpers.GlobalScale );
        var raceName = RaceName( setup.Race );
        if( Gui.BeginCombo( "种族¦Race", raceName ) ) {
            foreach( var (code, name) in Races ) {
                if( Gui.Selectable( $"{Gui.T( name )}  {code}", code == setup.Race ) ) { setup.Race = code; Apply( setup ); }
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        var baseBody = setup.BaseBody;
        if( Gui.Checkbox( "基础身体¦Base body", ref baseBody ) ) { setup.BaseBody = baseBody; Apply( setup ); }
        ImGui.SameLine();
        var flip = setup.FlipFacing;
        if( Gui.Checkbox( "反转朝向¦Flip", ref flip ) ) { setup.FlipFacing = flip; Apply( setup ); }
        ImGui.SameLine();
        var standing = setup.StandingPose;
        if( Gui.Checkbox( "站立姿势¦Idle pose", ref standing ) ) { setup.StandingPose = standing; Apply( setup ); }

        DrawMcdf( setup );

        if( Gui.Button( "加载模组…¦Mod (.pmp)…" ) ) {
            var path = NativeDialogs.OpenFile( owner, "Penumbra 模组¦Penumbra mod", "*.pmp;meta.json;default_mod.json" );
            if( path != null ) {
                // A meta.json / default_mod.json pick means an unpacked mod folder.
                var mod = path.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) ? Path.GetDirectoryName( path )! : path;
                try {
                    var placed = setup.ApplyMod( mod );
                    Apply( setup );
                    Status = Gui.T( $"{Path.GetFileName( mod )}: {placed} 个模型放入槽位¦{Path.GetFileName( mod )}: {placed} models placed" ) + "  " + Gui.T( Status );
                }
                catch( Exception e ) { Status = e.Message; }
            }
        }
        ImGui.SameLine();
        if( Gui.Button( "清空槽位¦Clear slots" ) ) { setup.Parts.Clear(); Apply( setup ); }
        ImGui.SameLine();
        if( Gui.Button( "火柴人¦Stick figure" ) ) { setup.Parts.Clear(); setup.BaseBody = false; Apply( setup ); }

        ImGui.Separator();
        Gui.TextUnformatted( "基础模组¦Base mods" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "垫在角色底层的模组：自定义骨架（IVCS）、身体替换¦Mods underneath the character: custom skeletons (IVCS), body replacements" );
        ImGui.SameLine();
        if( Gui.SmallButton( "添加…¦Add…##base" ) && NativeDialogs.OpenFile( owner, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is { } basePath && !setup.BaseMods.Contains( basePath ) ) {
            setup.BaseMods.Add( basePath );
            setup.PlainSkeleton = false;
            Apply( setup );
        }
        for( var i = 0; i < setup.BaseMods.Count; i++ ) {
            ImGui.PushID( 1000 + i );
            var remove = Gui.SmallButton( "移除¦Remove" );
            ImGui.SameLine();
            Gui.TextUnformatted( Path.GetFileName( setup.BaseMods[i] ) );
            ImGui.PopID();
            if( remove ) { setup.BaseMods.RemoveAt( i ); Apply( setup ); break; }
        }

        ImGui.Separator();
        if( ImGui.BeginTable( "##slots", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp ) ) {
            Gui.TableSetupColumn( "槽位¦Slot", ImGuiTableColumnFlags.WidthFixed, 110 * ImGuiHelpers.GlobalScale );
            Gui.TableSetupColumn( "来源¦Source", ImGuiTableColumnFlags.WidthStretch, 1f );
            Gui.TableSetupColumn( "##actions", ImGuiTableColumnFlags.WidthFixed, 150 * ImGuiHelpers.GlobalScale );
            foreach( var slot in Enum.GetValues<EquipSlot>() ) {
                ImGui.PushID( ( int )slot );
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                Gui.TextUnformatted( SlotNames[slot] );
                ImGui.TableNextColumn();
                var loaded = CharacterSetup.LoadedParts.TryGetValue( slot, out var model ) ? model : null;
                if( setup.Parts.TryGetValue( slot, out var part ) ) Gui.TextUnformatted( part.ToString() );
                else if( loaded != null ) Gui.TextDisabled( "基础身体¦base body" );
                else Gui.TextDisabled( "-" );
                if( loaded != null && ImGui.IsItemHovered() ) Gui.SetTooltip( $"{loaded.TriangleCount} triangles, {loaded.Eids.Count} bind points\n{loaded.SourcePath}" );
                ImGui.TableNextColumn();
                if( Gui.SmallButton( "文件…¦File…" ) ) {
                    var path = NativeDialogs.OpenFile( owner, "模型¦Models", "*.mdl;*.fbx;*.glb;*.gltf;*.obj" );
                    if( path != null ) {
                        setup.Parts[slot] = new CharacterSetup.PartSource { Kind = "file", Path = path };
                        Apply( setup );
                    }
                }
                if( setup.Parts.ContainsKey( slot ) ) {
                    ImGui.SameLine();
                    if( Gui.SmallButton( "清除¦Clear" ) ) { setup.Parts.Remove( slot ); Apply( setup ); }
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        ImGui.Separator();
        ImGui.SetNextItemWidth( 200 * ImGuiHelpers.GlobalScale );
        var attachName = setup.AttachSlot is { } a ? SlotNames[a] : "无（用角色绑定点）¦None";
        if( Gui.BeginCombo( "装备特效绑定槽¦Effect slot", attachName ) ) {
            if( Gui.Selectable( "无（用角色绑定点）¦None", setup.AttachSlot == null ) ) { setup.AttachSlot = null; Apply( setup ); }
            foreach( var slot in Enum.GetValues<EquipSlot>() ) {
                var eids = CharacterSetup.LoadedParts.TryGetValue( slot, out var m ) ? m.Eids.Count : 0;
                if( Gui.Selectable( $"{Gui.T( SlotNames[slot] )}（{eids} 个绑定点）¦{Gui.T( SlotNames[slot] )} ({eids} bind points)", setup.AttachSlot == slot ) ) { setup.AttachSlot = slot; Apply( setup ); }
            }
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "装备、武器特效使用该槽模型自带的绑定点（mdl EID）；没有时退回角色绑定点¦Equipment/weapon effects use that slot model's own bind points (mdl EIDs), falling back to the character's" );

        if( !string.IsNullOrEmpty( Status ) ) Gui.TextWrapped( Status );
    }
}
