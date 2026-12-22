using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>The preview's reference character, for AI clients: list appearance presets, switch preset / race / mod / slots.</summary>
    public sealed partial class EditorSession {
        public JsonObject Mod( string path, string extension, string query ) => Run( () => {
            if( path != null ) EffectMod.Use( path is "" or "none" ? null : path );
            var files = EffectMod.Files( string.IsNullOrEmpty( extension ) ? null : extension.TrimStart( '.' ), query ).ToList();
            var slot = EffectMod.Current?.Slot;
            JsonObject File( ModPackage.Entry e ) {
                var file = new JsonObject { ["path"] = e.GamePath, ["option"] = e.Option, ["installedByDefault"] = e.Default };
                if( slot != null ) file["editable"] = slot.Editable( e.FilePath );
                if( slot?.Editable( e.FilePath ) == false ) file["why"] = slot.Why( e.FilePath );
                return file;
            }
            return Wire.Success( new JsonObject {
                ["mod"] = EffectMod.Current?.Name,
                ["slotfx"] = slot?.Describe(),
                ["total"] = files.Count,
                ["files"] = new JsonArray( files.Take( 300 ).Select( e => ( JsonNode )File( e ) ).ToArray() ),
            } );
        } );

        public JsonObject CharacterPresets() => Run( () => {
            var setup = CharacterSetup.Current;
            var list = new JsonArray();
            foreach( var preset in setup.PresetChoices() ) {
                var item = new JsonObject { ["preset"] = preset, ["file"] = CharacterSetup.ResolvePreset( preset ), ["current"] = preset == setup.Preset };
                try { item["description"] = CharaDat.Read( CharacterSetup.ResolvePreset( preset ) ).Describe(); }
                catch( Exception e ) { item["error"] = e.Message; }
                list.Add( item );
            }
            return Wire.Success( new JsonObject { ["presets"] = list } );
        } );

        public JsonObject Character( string preset, string race, string mod, string attachSlot, string[] parts, bool clearSlots, bool? baseBody, string[] baseMods, string skeleton = null ) => Run( () => {
            var setup = CharacterSetup.Current;
            if( clearSlots ) setup.Parts.Clear();
            if( baseMods != null ) (setup.BaseMods, setup.PlainSkeleton) = ([.. baseMods], false);
            if( preset != null ) {
                if( preset is "" or "none" ) setup.Preset = "";
                else setup.UsePreset( preset );
            }
            if( !string.IsNullOrEmpty( race ) ) setup.Race = race.ToLowerInvariant();
            if( skeleton is "" or "game" ) setup.UseGameSkeleton();
            else if( skeleton?.EndsWith( ".sklb", StringComparison.OrdinalIgnoreCase ) == true ) setup.UseSkeletonFile( skeleton );
            else if( skeleton != null ) setup.UseSkeletonMod( skeleton );
            if( baseBody != null ) setup.BaseBody = baseBody.Value;
            var placed = string.IsNullOrEmpty( mod ) ? 0 : setup.ApplyMod( mod );
            foreach( var part in parts ?? [] ) {
                var eq = part.IndexOf( '=' );
                if( eq < 0 ) throw new ArgumentException( $"part '{part}' must be slot=path" );
                var slot = Enum.Parse<EquipSlot>( part[..eq], true );
                var path = part[( eq + 1 )..];
                if( path.Length == 0 ) setup.Parts.Remove( slot );
                else setup.Parts[slot] = new CharacterSetup.PartSource { Kind = File.Exists( path ) ? "file" : "game", Path = path };
            }
            if( attachSlot != null ) setup.AttachSlot = attachSlot is "" or "none" ? null : Enum.Parse<EquipSlot>( attachSlot, true );
            CharacterSetup.Set( setup );
            return Wire.Success( CharacterState( placed ) );
        } );

        private static JsonObject CharacterState( int modModelsPlaced = 0 ) {
            var setup = CharacterSetup.Current;
            var slots = new JsonObject();
            foreach( var (slot, model) in CharacterSetup.LoadedParts.OrderBy( x => x.Key ) )
                slots[slot.ToString()] = new JsonObject { ["source"] = model.SourcePath, ["triangles"] = model.TriangleCount, ["bindPoints"] = model.Eids.Count };
            return new JsonObject {
                ["race"] = setup.Race,
                ["preset"] = setup.Preset,
                ["presetDescription"] = CharacterSetup.LoadedPreset?.Describe(),
                ["baseBody"] = setup.BaseBody,
                ["skeleton"] = setup.UsesSkeletonFile ? setup.SkeletonFile : setup.UsedSkeletonMod ?? "game",
                ["baseMods"] = new JsonArray( setup.BaseMods.Select( m => ( JsonNode )m ).ToArray() ),
                ["attachSlot"] = setup.AttachSlot?.ToString(),
                ["modModelsPlaced"] = modModelsPlaced,
                ["slots"] = slots,
                ["triangles"] = PreviewScene.ActorModel?.TriangleCount ?? 0,
                ["height"] = PreviewScene.ActorModel == null ? null : Math.Round( PreviewScene.ActorModel.Height, 2 ),
                ["errors"] = CharacterSetup.LastError,
            };
        }
    }
}
