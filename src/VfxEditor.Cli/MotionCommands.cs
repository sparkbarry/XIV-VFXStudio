using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli;

/// <summary>vfx motion-mod: from a motion file to a mod, as the program's import wizard makes it.</summary>
internal static class MotionCommands {
    private const string Usage = """
        vfx motion-mod <file.bvh|.vmd|.fbx> --emote <name|/command|id> [--way 0] --out x.pmp
        vfx motion-mod <file> --skill <name|id|chara/action/….tmb> --out x.pmp
        vfx motion-mod <file> --pap chara/human/c0101/animation/a0001/….pap --out x.pmp
          --race c0201    only this race (else every race with a file of its own)
          --no-pin        leave sliding feet as they are
          --still         the body stays on the spot
          --keep-intro    an emote's own start is played before
          --name, --author, --overwrite
        """;

    public static int Run( List<string> rest, Func<string, string> option, Func<string, bool> flag ) {
        var (emote, way, skill, pap, output) = (option( "--emote" ), option( "--way" ), option( "--skill" ), option( "--pap" ), option( "--out" ));
        if( rest.Count == 0 || output == null || new[] { emote, skill, pap }.Count( x => x != null ) != 1 ) { Console.Error.WriteLine( Usage ); return 1; }
        var file = rest[0];
        MotionTargets.Target target;
        if( emote != null ) {
            var found = MotionTargets.FindEmote( emote );
            var place = way == null ? found.Ways[0].Place : int.Parse( way );
            target = MotionTargets.Of( found, found.Ways.FirstOrDefault( w => w.Place == place ) ?? throw new ArgumentException( $"{found.Name}: {string.Join( ", ", found.Ways.Select( w => $"{w.Place} {w.Label} ({w.Key})" ) )}" ) );
        }
        else target = skill != null ? MotionTargets.Of( SkillCatalog.Resolve( skill ) ) : MotionTargets.OfFile( pap );
        var options = new MotionMod.Options( !flag( "--still" ), !flag( "--no-pin" ), !flag( "--keep-intro" ), option( "--race" ) ?? "" );
        var made = MotionMod.Make( MotionRetarget.Read( file ), target, options );
        Console.WriteLine( $"{target.Name}: {made.Frames} frames ({made.Seconds:0.0} s, was {made.OldFrames}), {made.Bones} bones" );
        foreach( var race in made.Races ) Console.WriteLine( $"  {race.Race}  {race.Clip}  slides {race.Slides} -> {race.Left}, under the ground {race.Under}, hips down {race.Drop * 100:0.0} cm" );
        foreach( var note in made.Notes ) Console.WriteLine( $"  note: {note}" );
        var name = option( "--name" ) ?? $"{Path.GetFileNameWithoutExtension( file )} → {target.Name}";
        var written = MotionMod.Export( made, output, new ModExport.Info( name, option( "--author" ) ?? "" ), flag( "--overwrite" ) );
        foreach( var issue in written.Issues ) Console.WriteLine( $"  {( issue.Error ? "ERROR" : "warn " )} {issue.Path}: {issue.Message}" );
        if( !written.Ok ) return 2;
        Console.WriteLine( $"written {written.Output} ({written.Files.Count} files)" );
        return 0;
    }
}
