using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VfxEditor.Cli.GameTest;

/// <summary>One thing to look at in the game: what to do, what should be seen, and what to write down when it is not.</summary>
/// <param name="Missing">Why it could not be made; then it is listed, but there is nothing to do.</param>
/// <param name="Picture">A file in the test folder that shows how it should look, or "".</param>
public sealed record TestStep( string Id, string Title, string[] Do, string Expect, string Wrong, string Missing = "", string Picture = "" );

/// <summary>The page the tester ticks off: one file that opens without the network and keeps its answers in the browser.</summary>
public static class GameTestSheet {
    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="id">Tells this run from others, so that their answers do not mix.</param>
    /// <param name="after">How to be rid of everything the test put on the computer.</param>
    /// <param name="facts">What the run was made with: versions, the character's gear.</param>
    public static string Html( string id, string title, IEnumerable<string> before, IEnumerable<string> after, IEnumerable<(string Name, string Value)> facts, IEnumerable<TestStep> steps ) {
        var data = new JsonObject {
            ["id"] = id, ["title"] = title,
            ["before"] = new JsonArray( [.. before.Select( b => ( JsonNode )b )] ),
            ["after"] = new JsonArray( [.. after.Select( a => ( JsonNode )a )] ),
            ["facts"] = new JsonArray( [.. facts.Select( f => ( JsonNode )new JsonObject { ["name"] = f.Name, ["value"] = f.Value } )] ),
            ["steps"] = new JsonArray( [.. steps.Select( s => ( JsonNode )new JsonObject {
                ["id"] = s.Id, ["title"] = s.Title, ["do"] = new JsonArray( [.. s.Do.Select( d => ( JsonNode )d )] ), ["expect"] = s.Expect, ["wrong"] = s.Wrong, ["missing"] = s.Missing, ["picture"] = s.Picture,
            } )] ),
        };
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream( "GameTest.sheet.html" ) ?? throw new InvalidOperationException( "GameTest.sheet.html" );
        using var reader = new StreamReader( stream );
        // "</" would end the script the data stands in
        return reader.ReadToEnd().Replace( "\"%DATA%\"", data.ToJsonString( Plain ).Replace( "</", "<\\/" ) );
    }
}
