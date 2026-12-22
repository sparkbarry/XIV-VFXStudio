using System.Numerics;
using System.Text.Json;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

/// <summary>Going from one skeleton to another: races, a skeleton mod, a local file, and back, with the keys kept.</summary>
internal static class Skeletons {
    private const string Extra = "iv_hito_c_l", Common = "j_ude_a_l";

    /// <summary>A made-up skeleton mod for two races, and one of its skeletons as a file of its own.</summary>
    public static void Write( string folder ) {
        var files = new Dictionary<string, string>();
        Directory.CreateDirectory( folder );
        foreach( var race in new[] { "c0101", "c0801" } ) {
            File.WriteAllBytes( Path.Combine( folder, $"{race}.sklb" ), Pap.Sklb( StandInBody.Make( race, extra: true ) ) );
            files[$"chara/human/{race}/skeleton/base/b0001/skl_{race}b0001.sklb"] = $"{race}.sklb";
        }
        File.Copy( Path.Combine( folder, "c0801.sklb" ), Path.Combine( folder, "skl_c0801b0001 my own.sklb" ), true );
        File.WriteAllText( Path.Combine( folder, "meta.json" ), JsonSerializer.Serialize( new { FileVersion = 3, Name = "Skeleton test", Author = "", Description = "", Version = "1", Website = "", ModTags = Array.Empty<string>() } ) );
        File.WriteAllText( Path.Combine( folder, "default_mod.json" ), JsonSerializer.Serialize( new { Name = "", Description = "", Files = files, FileSwaps = new { }, Manipulations = Array.Empty<object>() } ) );
    }

    public static void Check( Action<bool, string> report ) {
        Console.WriteLine( "Switching skeletons" );
        var folder = Path.Combine( Path.GetTempPath(), "vfx-skeletons-" + Guid.NewGuid().ToString( "N" ) );
        var setup = CharacterSetup.Current;
        var was = (setup.Race, setup.Preset, setup.BaseMods, setup.BaseBody);
        bool Has( string bone ) => CharacterSetup.Skeleton?.IndexOf( bone ) >= 0;
        string Refused( Action choose ) { try { choose(); return null; } catch( InvalidDataException e ) { return e.Message; } }
        try {
            StandInBody.On = true;
            Write( folder );
            (setup.Preset, setup.BaseMods, setup.Race, setup.BaseBody) = ("", [], "c0101", false);
            setup.Apply();
            var game = CharacterSetup.LoadSkeleton( "c0101", vanilla: true );
            var made = StandInBody.Make( "c0101", extra: true );
            var read = HavokSkeleton.FromSklb( Pap.Sklb( made ) );
            report( read.Names.SequenceEqual( made.Names ) && read.Parents.SequenceEqual( made.Parents ) && read.ReferencePose[9].Translation == made.ReferencePose[9].Translation, "a written .sklb reads back as it was" );

            PoseLayer.Clear();
            setup.UseSkeletonMod( folder );
            setup.Apply();
            var more = CharacterSetup.SkeletonMods( "c0101" );
            report( Has( Extra ) && setup.UsedSkeletonMod == folder && more.Count == 1 && more[0].Bones == made.Count - game.Count, $"a skeleton mod gives its {more.FirstOrDefault().Bones} more bones" );
            PoseLayer.Set( Extra, 0, new( 0, 0, 30 ), default, true );
            PoseLayer.Set( Common, 5, new( 0, 0, 40 ), default, true );
            PoseLayer.Set( Common, 20, new( 0, 10, 0 ), default, true );
            var keys = JsonSerializer.Serialize( PoseLayer.Bones );

            setup.UseGameSkeleton();
            setup.Apply();
            report( !Has( Extra ) && Has( Common ) && setup.BaseMods.Contains( folder ), "the game's skeleton is one click away, the mod stays underneath" );
            setup.Race = "c1101";
            setup.Apply();
            var small = CharacterSetup.Skeleton;
            report( small.ReferencePose[1].Translation.Y < game.ReferencePose[1].Translation.Y * 0.7f, "another race has its own proportions" );
            setup.UseSkeletonMod( folder );
            setup.Apply();
            report( !Has( Extra ) && CharacterSetup.SkeletonMods( "c1101" )[0].Bones == null, "a race the mod has nothing for keeps the game's" );
            setup.Race = "c0101";
            setup.Apply();
            report( Has( Extra ) && JsonSerializer.Serialize( PoseLayer.Bones ) == keys, "back again: the mod's bones and every key are as they were" );

            // A file of one's own
            var file = Path.Combine( folder, "skl_c0801b0001 my own.sklb" );
            setup.UseSkeletonFile( file );
            setup.Apply();
            report( setup.Race == "c0801" && setup.UsesSkeletonFile && Has( Extra ) && CharacterSetup.SkeletonProblem == null, "a local .sklb is used, for the race in its name" );
            setup.Race = "c0201";
            setup.Apply();
            var left = setup.UsesSkeletonFile;
            setup.Race = "c0801";
            report( !left && setup.UsesSkeletonFile, "it belongs to that race: another has its own, and going back brings it back" );
            var part = Path.Combine( folder, "face.sklb" );
            File.WriteAllBytes( part, Pap.Sklb( new HavokSkeleton { Names = ["j_kao", "j_ago"], Parents = [-1, 0], ReferencePose = [BoneTransform.Identity, BoneTransform.Identity] } ) );
            report( Refused( () => setup.UseSkeletonFile( part ) ) != null && setup.SkeletonFile == file, "a face's skeleton is refused and nothing changes" );
            File.Delete( file );
            setup.Apply();
            report( CharacterSetup.Skeleton != null && CharacterSetup.SkeletonProblem != null, "a file that is gone: the game's skeleton, and why" );

            // Written into an animation: what it has no bone for is named, the rest goes in
            setup.Race = "c0101";
            setup.UseGameSkeleton();
            setup.Apply();
            int[] bones = [game.IndexOf( "n_hara" ), game.IndexOf( Common )];
            byte[] Bytes( int[] which, HavokSkeleton of ) => Pap.Write( [new( "cbbm_test", which, [.. Enumerable.Range( 0, 31 ).Select( _ => which.Select( b => of.ReferencePose[b] ).ToArray() )] )], _ => SkillEvents.Timeline( 31, [], [] ) );
            var (_, skipped) = PoseLayer.Bake( new PapEdit( Bytes( bones, game ) ), 0, "c0101", addTracks: true );
            report( skipped.SequenceEqual( [Extra] ), $"written into the animation without {string.Join( ", ", skipped )}, and it says so" );

            // An animation made for the mod's skeleton
            setup.UseSkeletonMod( folder );
            setup.Apply();
            var modded = Bytes( [made.IndexOf( "n_hara" ), made.IndexOf( Common ), made.Count - 1], made );
            var played = SkillTimeline.OfClip( modded, 0, "c0101", "test" );
            report( played.Motions[0].Tracks.Count == made.Count, "an animation that moves the mod's bones is counted by the mod's skeleton" );
        }
        finally {
            PoseLayer.Clear();
            (setup.Race, setup.Preset, setup.BaseMods, setup.BaseBody) = was;
            (setup.PlainSkeleton, setup.SkeletonMod, setup.SkeletonFile, setup.SkeletonFileRace) = (false, "", "", "");
            setup.SkeletonFiles.Clear();
            StandInBody.On = false;
            if( Directory.Exists( folder ) ) Directory.Delete( folder, true );
        }
    }
}
