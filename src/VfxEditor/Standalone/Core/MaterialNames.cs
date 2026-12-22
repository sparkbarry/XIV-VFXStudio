using System.Collections.Generic;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// What the constants of the game's materials are for. A package only numbers them, so only those whose use was seen here are listed,
    /// each with what showed it; the rest are shown by number as not confirmed. Do not fill this from other tools' lists: their licences do not allow it.
    /// </summary>
    public static class MaterialNames {
        public enum Kind { Numbers, Colour, Switch }
        public sealed record Name( string Title, string Help, Kind Kind = Kind.Numbers );

        private static readonly Dictionary<uint, Name> Constants = new() {
            // MdlMaterials.Opacity cuts the preview's gear by it, and the parts it hides are those the game hides
            [0x29AC0223] = new( "透明阈值¦Alpha threshold", "不透明度低于它的地方不画。0 全部画出来¦What is less solid than this is not drawn. 0 draws all of it" ),
        };

        public static Name Of( uint constant ) => Constants.GetValueOrDefault( constant );
    }
}
