using Dalamud.Interface;
using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>Materials, shaders, models and textures, with a tall preview and no timeline.</summary>
internal sealed class MaterialWorkspace : Workspace {
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Palette;
    public override string Name => "材质与着色器¦Material & Shader";
    public override string Short => "材质¦Material";
    public override string Tip => "大尺寸装备/材质实时预览，右侧材质、着色器、模型、贴图¦A tall live preview of gear and materials, with materials, shaders, models and textures on the right";
    public override Shares Layout => new( 0, 0, 0.43f, 0 );
    public override IEnumerable<FileManagerGroupBase?> Editors => [Plugin.MtrlManager, Plugin.ShpkManager, Plugin.MdlManager];

    public override void Open( HostUi ui ) => Plugin.TextureManager?.Show();
}
