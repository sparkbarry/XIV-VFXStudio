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
        File.WriteAllBytes( Path.Combine( folder, "wolf.pap" ), Nod( StandInBody.MakeCreature( "m9003" ) ) );
        File.Copy( Path.Combine( folder, "c0801.sklb" ), Path.Combine( folder, "skl_c0801b0001 my own.sklb" ), true );
        File.WriteAllText( Path.Combine( folder, "meta.json" ), JsonSerializer.Serialize( new { FileVersion = 3, Name = "Skeleton test", Author = "", Description = "", Version = "1", Website = "", ModTags = Array.Empty<string>() } ) );
        File.WriteAllText( Path.Combine( folder, "default_mod.json" ), JsonSerializer.Serialize( new { Name = "", Description = "", Files = files, FileSwaps = new { }, Manipulations = Array.Empty<object>() } ) );
    }

    /// <summary>A made-up mount's animation: it nods.</summary>
    private static byte[] Nod( HavokSkeleton wolf ) {
        int[] bones = [wolf.IndexOf( "n_hara" ), wolf.IndexOf( "j_kubi_a" )];
        BoneTransform At( int bone, int frame ) => bone == bones[0] ? wolf.ReferencePose[bone] : wolf.ReferencePose[bone] with { Rotation = Quaternion.CreateFromAxisAngle( Vector3.UnitX, 0.4f * MathF.Sin( frame / 30f * MathF.PI ) ) };
        return Pap.Write( [new( "cbnm_id0", bones, [.. Enumerable.Range( 0, 31 ).Select( f => bones.Select( b => At( b, f ) ).ToArray() )] )], _ => SkillEvents.Timeline( 31, [], [] ), 9003, 1 );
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

            // Minions, mounts, monsters, weapons
            var groups = Posables.All();
            report( groups.Length == 5 && groups.All( g => g.Count > 0 ) && groups[1][0].Code == "m9003" && groups[3].All( t => t.Type == 'w' ), $"to be posed besides people: {string.Join( ", ", groups.Select( g => g.Count ) )}" );
            report( Posables.Find( groups[2], "m9107" ) is [{ Name: "测试怪物 7" }] && Posables.Find( groups[2], "怪物 12" ).Length == 1 && Posables.Find( groups[2], " " ).Length == 40, "found by name and by number" );
            var gear = new ModelSwap.Thing[] { new( "monster", 1, "a", 'm', 1, 1, 1 ), new( "monster", 2, "a", 'm', 1, 1, 2 ), new( "monster", 3, "b", 'm', 1, 1, 1 ), new( "weapon", 4, "stiff", 'w', 5, 1, 1 ), new( "body", 5, "coat", 'e', 5, 1, 1 ) };
            var sorted = Posables.Sort( gear, code => code != "w0005" );
            report( sorted[2].Count == 2 && sorted[3].Count == 0 && sorted.Sum( g => g.Count ) == 2, "a colour of the same one is no entry of its own; gear and stiff weapons are left out" );
            PoseLayer.Clear();
            PoseLayer.Set( Common, 20, new( 0, 10, 0 ), default, true );
            var person = JsonSerializer.Serialize( PoseLayer.Bones );
            var still = Posables.Stand( groups[1][0] );
            var wolf = still.Actor.Skeleton;
            report( still.Actor.Code == "m9003" && still.Length > 0 && wolf.IndexOf( "j_mae_a_l" ) > 0 && JsonSerializer.Serialize( PoseLayer.Bones ) == person, "a mount without an idle stands still; the person's keys stay" );
            report( Enumerable.Range( 0, wolf.Count ).All( b => wolf.Parents[b] < b ) && !groups.SelectMany( g => g ).Any( t => Creature.LoadSkeleton( t.Code ) is not { Count: > 5 } ), "every one has a skeleton" );
            var nod = Nod( wolf );
            var own = SkillTimeline.OfClip( nod, 0, "c0101", "wolf" );
            report( own.Actor?.Code == "m9003" && own.Motions[0].Tracks.Names.SequenceEqual( wolf.Names ), "a mount's own animation plays on the mount" );
            PoseLayer.Set( "j_kao", 10, new( 0, 0, 40 ), default, true );
            var edited = new PapEdit( nod );
            var (_, left2) = PoseLayer.Bake( edited, 0, "m9003", addTracks: true );
            report( left2.SequenceEqual( [Common] ), $"a mount's pose goes into its animation; what only a person has is named ({string.Join( ", ", left2 )})" );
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
