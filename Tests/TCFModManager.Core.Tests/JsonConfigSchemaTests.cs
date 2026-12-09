using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class JsonConfigSchemaTests
{
    private const string Schema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "$defs": {
            "mode": { "type": "string", "enum": ["Vanilla", "KeepEverything"], "default": "Vanilla" }
          },
          "properties": {
            "enabled": { "type": "boolean", "default": true, "description": "Master switch." },
            "multiplier": { "type": "number", "minimum": 0, "maximum": 5, "title": "Multiplier" },
            "count": { "type": ["integer", "null"] },
            "version": { "const": 4 },
            "mode": { "$ref": "#/$defs/mode", "description": "Mode used everywhere." },
            "profiles": {
              "type": "object",
              "additionalProperties": {
                "type": "object",
                "properties": {
                  "maps": { "type": "object", "additionalProperties": { "$ref": "#/$defs/mode" } }
                }
              }
            },
            "byPattern": { "patternProperties": { "^[0-9a-f]{24}$": { "type": "integer", "minimum": 1, "maximum": 9 } } }
          }
        }
        """;

    private static JsonConfigFile Read(string text) =>
        JsonConfigFile.Read(text, new JsonConfigContext { Schema = JsonConfigSchema.Parse(Schema) }, out _)!;

    [Fact]
    public void EnumsBecomeChoicesAndRefsAreFollowed()
    {
        var file = Read("""{ "mode": "Vanilla", "profiles": { "abc": { "maps": { "woods": "KeepEverything" } } } }""");

        var mode = file.Settings.Single(s => s.Key == "mode");
        Assert.Equal(BepInExValueKind.Choice, mode.Kind);
        Assert.Equal(["Vanilla", "KeepEverything"], mode.AcceptableValues);
        Assert.Equal("Mode used everywhere.", mode.Description);
        Assert.Equal("Vanilla", mode.DefaultValue);

        var woods = file.Settings.Single(s => s.Key == "woods");
        Assert.Equal(BepInExValueKind.Choice, woods.Kind);
        Assert.True(woods.DiffersFromDefault);
    }

    [Fact]
    public void RangesTypesDefaultsAndConsts()
    {
        var file = Read("""{ "enabled": false, "multiplier": 1.5, "count": 3, "version": 4 }""");

        var enabled = file.Settings.Single(s => s.Key == "enabled");
        Assert.Equal("true", enabled.DefaultValue);
        Assert.Equal("Master switch.", enabled.Description);

        var multiplier = file.Settings.Single(s => s.Key == "multiplier");
        Assert.True(multiplier.HasRange);
        Assert.Equal("0", multiplier.RangeMinimum);
        Assert.Equal("5", multiplier.RangeMaximum);

        Assert.Equal(BepInExValueKind.Integer, file.Settings.Single(s => s.Key == "count").Kind);
        Assert.Equal(BepInExValueKind.ReadOnly, file.Settings.Single(s => s.Key == "version").Kind);
    }

    [Fact]
    public void PatternPropertiesMatchKeys()
    {
        var file = Read("""{ "byPattern": { "6ac8acde28793133fceff574": 2, "nothex": 2 } }""");

        Assert.Equal(BepInExValueKind.Integer, file.Settings.Single(s => s.Key == "6ac8acde28793133fceff574").Kind);
        Assert.Equal(BepInExValueKind.Number, file.Settings.Single(s => s.Key == "nothex").Kind);
    }

    [Fact]
    public void ASchemaIsFoundFromTheConfigOrBesideIt()
    {
        var root = Directory.CreateTempSubdirectory("tcfmm-schema-").FullName;
        try
        {
            var mod = Directory.CreateDirectory(Path.Combine(root, "Mod")).FullName;
            Directory.CreateDirectory(Path.Combine(mod, "schemas"));
            File.WriteAllText(Path.Combine(mod, "schemas", "config.schema.json"), Schema);
            File.WriteAllText(Path.Combine(root, "outside.schema.json"), Schema);

            var declared = Path.Combine(mod, "config.jsonc");
            Assert.Equal(
                Path.Combine(mod, "schemas", "config.schema.json"),
                JsonConfigSchema.Locate(declared, """{ "$schema": "./schemas/config.schema.json" }""", mod));

            Assert.Null(JsonConfigSchema.Locate(declared, """{ "$schema": "../outside.schema.json" }""", mod));
            Assert.Null(JsonConfigSchema.Locate(declared, """{ "$schema": "https://example.com/s.json" }""", mod));

            File.WriteAllText(Path.Combine(mod, "settings.schema.json"), Schema);
            Assert.Equal(
                Path.Combine(mod, "settings.schema.json"),
                JsonConfigSchema.Locate(Path.Combine(mod, "settings.json"), "{}", mod));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ABrokenSchemaIsIgnored()
    {
        Assert.Null(JsonConfigSchema.Parse("{ not json"));
        Assert.Null(JsonConfigSchema.Parse("[1]"));
    }
}
