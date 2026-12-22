using Dalamud.Interface;

namespace VfxEditor.App;

/// <summary>What a lesson looks at to see that a step was done. Counts go up; a step compares them with those it began with.</summary>
internal sealed class LessonFacts( HostUi ui ) {
    public int Workspace, Made, Edits, Saves, Options, Delivered, Swapped, Sent, Returned, Models, Dressed;
    public bool TemplatesOpen, EffectOpen, EffectPicked, BlenderLinked;
    public string Skill = "";
    private readonly Lazy<bool> ready = new( ui.HasPackable );
    /// <summary>Something changed in the editors has a place in the game, so it can go into a mod. Looked up only when asked: every open file is compared.</summary>
    public bool Packable => ready.Value;
}

/// <summary>One thing to do. All texts are "中文¦English"; words in “ ” are labels on the screen and are checked by tools/check-lessons.ps1.</summary>
/// <param name="Title">What to do, in a few words.</param>
/// <param name="Text">How, and what is seen then.</param>
internal sealed record LessonStep( string Title, string Text ) {
    /// <summary>The button (<see cref="Spots"/>) or panel (its window title) to outline; the first one in sight.</summary>
    public string[] At = [];
    /// <summary>Whether it was done since it began (second argument); null for steps that are only read.</summary>
    public Func<LessonFacts, LessonFacts, bool>? Done;
    /// <summary>A button that does it, or takes there.</summary>
    public (string Text, Action<HostUi> Do)? Help;
    /// <summary>When that button is of use; null for always.</summary>
    public Func<LessonFacts, bool>? Helps;
    /// <summary>Run when the step begins, to put away what is in the way.</summary>
    public Action<HostUi>? Begin;
}

/// <param name="Id">Kept in the settings folder as done; do not change it.</param>
internal sealed record Lesson( string Id, FontAwesomeIcon Icon, string Title, string Goal, int Minutes, LessonStep[] Steps ) {
    /// <summary>Not shown to users yet; --lesson with its id opens it.</summary>
    public bool Hidden;
    /// <summary>What it cannot be done without, beside the game's files.</summary>
    public string Needs = "";
    public string DemoHelp = "";
    /// <summary>Opens the finished thing. It is made on the spot from the templates, so no file of the game is shipped with it.</summary>
    /// <returns>Why it could not be, or null.</returns>
    public Func<HostUi, string?>? Demo;
}
