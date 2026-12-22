using Dalamud.Interface;
using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>Where a panel lives. Every workspace has the same places: pick on the left, look in the middle, change on the right, time below.</summary>
internal enum Place { Left, LeftLow, Center, Right, Bottom }

/// <summary>How much of the window each place takes (0: the workspace has no such place). LeftLow is a part of the left column.</summary>
internal readonly record struct Shares( float Left, float LeftLow, float Right, float Bottom, bool WideBottom = false );

/// <summary>
/// One of the tasks in the top bar: which panels it has, where they are, and what Alt+Left goes back to in it. The rest (top bar,
/// preview tools, the line over the settings, remembering camera and time) is the same everywhere and is not written here.
/// To change a workspace, change its own file in this folder.
/// </summary>
internal abstract class Workspace {
    /// <summary>In the order they are worked in. The place in this list is what is saved, so new ones go last.</summary>
    public static readonly Workspace[] All = [new EffectWorkspace(), new PoseWorkspace(), new MaterialWorkspace(), new SkillWorkspace(), new PackWorkspace()];
    public static Workspace At( int index ) => All[Math.Clamp( index, 0, All.Length - 1 )];

    public abstract FontAwesomeIcon Icon { get; }
    /// <summary>"中文¦English".</summary>
    public abstract string Name { get; }
    /// <summary>For a top bar without room for the name.</summary>
    public abstract string Short { get; }
    public abstract string Tip { get; }

    public abstract Shares Layout { get; }
    /// <summary>The layout this workspace had before 0.5, for those who keep it.</summary>
    public virtual Shares OldLayout => Layout;
    /// <summary>The panel that is in front of its place when the workspace opens; empty for none.</summary>
    public virtual string Front => "";
    /// <summary>The same for the layout from before 0.5.</summary>
    public virtual string OldFront => Front;

    /// <summary>The panel that is in front on the right before any editor was used there; empty for the first of the editors.</summary>
    public virtual string RightFront => "";

    /// <summary>Opens the workspace's panels; all others have just been put away. Files stay open.</summary>
    public abstract void Open( HostUi ui );

    /// <summary>A panel that is somewhere else here than in the other workspaces; null leaves it at its usual place.</summary>
    public virtual Place? PlaceOf( string title ) => null;

    /// <summary>The kinds of files edited here. The workspace opens with the editor last used in it, else with the first of these.</summary>
    public virtual IEnumerable<FileManagerGroupBase?> Editors => [];

    /// <summary>What can be selected here besides files, for going back with Alt+Left. See <see cref="Trail"/>.</summary>
    public virtual IEnumerable<Trail.Source> Selections( HostUi ui ) => [];

    /// <summary>Playing a whole skill is part of this work: its row is always under the preview, not only while one plays.</summary>
    public virtual bool Skills => false;
    /// <summary>Hair and clothes sway, and wind, can be set under the preview.</summary>
    public virtual bool Sway => false;
}
