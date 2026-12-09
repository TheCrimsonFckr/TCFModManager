using System.Text;
using System.Text.Json;
using TCFModManager.Core.Services;
using Xunit;

namespace TCFModManager.Core.Tests;

public class JsonConfigFileTests
{
    private static JsonConfigFile Read(string text, JsonConfigContext? context = null) =>
        JsonConfigFile.Read(text, context, out _) ?? throw new InvalidOperationException("not read");

    private static BepInExConfigSetting Setting(JsonConfigFile file, string key) =>
        file.Settings.Single(s => s.Key == key);

    [Fact]
    public void ValuesBecomeTypedSettings()
    {
        var file = Read("""{ "on": true, "count": 3, "ratio": 0.5, "name": "abc", "none": null, "list": [1, 2] }""");

        Assert.Equal(BepInExValueKind.Boolean, Setting(file, "on").Kind);
        Assert.Equal(BepInExValueKind.Number, Setting(file, "count").Kind);
        Assert.Equal(BepInExValueKind.Number, Setting(file, "ratio").Kind);
        Assert.Equal(BepInExValueKind.Text, Setting(file, "name").Kind);
        Assert.Equal(BepInExValueKind.ReadOnly, Setting(file, "none").Kind);
        Assert.Equal(BepInExValueKind.ReadOnly, Setting(file, "list").Kind);
        Assert.Equal("[1,2]", Setting(file, "list").Value);
    }

    [Fact]
    public void NestedObjectsBecomeSectionsInFileOrder()
    {
        var file = Read("""{ "a": 1, "bots": { "scav": { "count": 2 }, "max": 4 }, "b": 2 }""");

        Assert.Equal(["", "bots › scav", "bots"], file.Sections.Select(s => s.Name));
        Assert.Equal(["a", "b"], file.Sections[0].Settings.Select(s => s.Key));
        Assert.Equal("General", file.Sections[0].DisplayName);
    }

    [Fact]
    public void AKeyContainingADotStaysOneKey()
    {
        var file = Read("""{ "keys.markedKeys": true, "keys": { "markedKeys": false }, "calibers": { "5.45x39": 1 } }""");

        Assert.Equal(3, file.Settings.Count);
        Assert.Equal(["keys", "markedKeys"], file.PathOf(file.Settings[1]));
        Assert.Equal(["calibers", "5.45x39"], file.PathOf(file.Settings[2]));
        Assert.Equal("calibers", file.Settings[2].Section);
    }

    [Fact]
    public void EditingWritesOnlyTheValueAndKeepsComments()
    {
        const string text = "{\r\n  // How many\r\n  \"count\": 3, // trailing\r\n  /* block */\r\n  \"name\": \"a\\u00e9\"\r\n}";
        var file = Read(text);

        Setting(file, "count").Value = "12";
        Setting(file, "name").Value = "é \"quoted\"";

        Assert.Equal(
            "{\r\n  // How many\r\n  \"count\": 12, // trailing\r\n  /* block */\r\n  \"name\": \"é \\\"quoted\\\"\"\r\n}",
            file.ToText());
        Assert.False(file.WriteRefused);
    }

    [Fact]
    public void UntouchedValuesKeepTheirOwnSpelling()
    {
        const string text = """{ "a": 1.50, "b": "A", "c": 2 }""";
        var file = Read(text);

        Setting(file, "c").Value = "3";

        Assert.Equal("""{ "a": 1.50, "b": "A", "c": 3 }""", file.ToText());
    }

    [Fact]
    public void ANumberThatIsNotANumberIsRefused()
    {
        var file = Read("""{ "a": 1, "b": 2 }""");

        Setting(file, "a").Value = "lots";
        Setting(file, "b").Value = "5";

        Assert.Equal("""{ "a": 1, "b": 5 }""", file.ToText());
        Assert.True(file.WriteRefused);
    }

    [Fact]
    public void TheByteOrderMarkSurvives()
    {
        var file = Read("﻿{ \"a\": false }");

        Setting(file, "a").Value = "true";

        Assert.Equal("﻿{ \"a\": true }", file.ToText());
    }

    [Fact]
    public void CommentsAboveAndBesideAKeyBecomeItsDescription()
    {
        const string text = """
            {
              // ==========================
              // ### 3.2. SECTION HEADING
              // How often it runs.
              // In seconds.
              "interval": 30, // at least 5

              "plain": 1,
              /*
               * Block description.
               */
              "block": true
            }
            """;

        var file = Read(text);

        Assert.Equal("How often it runs.\nIn seconds.\nat least 5", Setting(file, "interval").Description);
        Assert.Equal(string.Empty, Setting(file, "plain").Description);
        Assert.Equal("Block description.", Setting(file, "block").Description);
    }

    [Fact]
    public void ABlankLineEndsTheDescription()
    {
        const string text = "{\n  // about the section\n\n  \"a\": 1\n}";

        Assert.Equal(string.Empty, Setting(Read(text), "a").Description);
    }

    [Fact]
    public void TheShippedCopyGivesTheDefault()
    {
        var shipped = Encoding.UTF8.GetBytes("""{ "a": 1, "b": "x", "c": true, "d": 1 }""");
        var file = Read("""{ "a": 5, "b": "x", "c": false, "d": "now text" }""", new JsonConfigContext { Shipped = shipped });

        Assert.Equal("1", Setting(file, "a").DefaultValue);
        Assert.True(Setting(file, "a").DiffersFromDefault);
        Assert.False(Setting(file, "b").DiffersFromDefault);
        Assert.Equal("true", Setting(file, "c").DefaultValue);
        Assert.Null(Setting(file, "d").DefaultValue);
        Assert.Equal(2, file.ChangedFromDefaultCount);

        file.ResetAllToDefault();

        Assert.Equal("""{ "a": 1, "b": "x", "c": true, "d": "now text" }""", file.ToText());
    }

    [Fact]
    public void TheSchemaKeyIsNotASetting()
    {
        var file = Read("""{ "$schema": "./config.schema.json", "a": 1 }""");

        Assert.Equal(["a"], file.Settings.Select(s => s.Key));
    }

    [Fact]
    public void ProfileIdsAreShownByName()
    {
        var labels = new Dictionary<string, string> { ["6ac8acde28793133fceff574"] = "TheCrimsonFuckr" };
        var file = Read(
            """{ "ProfileOverrides": { "6ac8acde28793133fceff574": { "Maps": { "woods": "Vanilla" } } } }""",
            new JsonConfigContext { KeyLabels = labels });

        Assert.Equal("ProfileOverrides › TheCrimsonFuckr › Maps", file.Sections.Single().Name);
    }

    [Fact]
    public void Json5AndOversizedFilesAreNotRead()
    {
        Assert.Null(JsonConfigFile.Read("{ unquoted: 1 }", null, out var notJson));
        Assert.Equal(JsonConfigUnreadable.NotPlainJson, notJson);

        var big = "{ \"a\": \"" + new string('x', JsonConfigMerge.MaxBytes) + "\" }";
        Assert.Null(JsonConfigFile.Read(big, null, out var tooLarge));
        Assert.Equal(JsonConfigUnreadable.TooLarge, tooLarge);
    }

    [Fact]
    public void ADuplicateKeyIsEditedWhereTheLastOneIs()
    {
        var file = Read("""{ "a": 1, "a": 2 }""");

        Setting(file, "a").Value = "3";

        Assert.Equal("""{ "a": 1, "a": 3 }""", file.ToText());
    }

    //
    // S3 from OPEN-90, kept: change every value in a set of files shaped like the ones on a real
    // install and check only those bytes moved.
    //
    [Theory]
    [InlineData("{\n  // c\n  \"a\": true,\n  \"b\": { \"c\": 1.25, \"d\": \"text\" },\n  \"e\": [1, 2],\n  \"f\": null\n}")]
    [InlineData("﻿{\r\n  \"Woods\": 1,\r\n  \"x.y\": \"z\", /* tail */\r\n  \"n\": { \"m\": { \"o\": false } }\r\n}")]
    [InlineData("{ \"unicode\": \"Ünïcødé \\ud83d\\ude00\", \"esc\": \"a\\\\b\\n\", \"big\": 12345678901 }")]
    public void EveryValueRoundTrips(string text)
    {
        var file = Read(text);
        var changed = new Dictionary<string, string>();

        foreach (var setting in file.Settings.Where(s => !s.IsReadOnly))
        {
            setting.Value = setting.Kind switch
            {
                BepInExValueKind.Boolean => setting.Value == "true" ? "false" : "true",
                BepInExValueKind.Number => setting.Value + "1",
                _ => setting.Value + " ✓",
            };
            changed[string.Join('/', file.PathOf(setting))] = setting.Value;
        }

        var written = file.ToText();
        Assert.False(file.WriteRefused);

        var again = Read(written);
        foreach (var setting in again.Settings)
        {
            var path = string.Join('/', again.PathOf(setting));
            if (changed.TryGetValue(path, out var expected)) Assert.Equal(expected, setting.Value);
        }

        Assert.Equal(Comments(text), Comments(written));
    }

    private static List<string> Comments(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text.TrimStart('﻿'));
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        var comments = new List<string>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.Comment) comments.Add(reader.GetComment());
        }

        return comments;
    }
}
