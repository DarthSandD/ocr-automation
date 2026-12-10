using OcrAutomation.Models;
using OcrAutomation.Services;

namespace OcrAutomation.Tests;

public class MappingServiceTests
{
    private static MappingService ServiceWith(params MappingRule[] rules)
    {
        var service = new MappingService();
        service.Rules.Rules.AddRange(rules);
        return service;
    }

    [Fact]
    public void ValidateRules_AcceptsValidRules()
    {
        var service = ServiceWith(new MappingRule
        {
            Name = "Greeting",
            Pattern = "^hello",
            Actions = new List<AutomationAction>()
        });

        Assert.Empty(service.ValidateRules());
    }

    [Fact]
    public void ValidateRules_FlagsInvalidRegex()
    {
        var service = ServiceWith(new MappingRule { Name = "Broken", Pattern = "([a-z" });

        var errors = service.ValidateRules();

        Assert.Single(errors);
        Assert.Contains("Broken", errors[0]);
    }

    [Fact]
    public void ValidateRules_FlagsMissingPatternAndName()
    {
        var service = ServiceWith(
            new MappingRule { Name = "NoPattern", Pattern = "" },
            new MappingRule { Name = "", Pattern = "^x" });

        var errors = service.ValidateRules();

        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Contains("NoPattern"));
    }

    [Fact]
    public async Task LoadRulesAsync_LoadsCamelCaseSampleFile()
    {
        // Regression test for the v2.5 bug: the shipped sample_mappings.json
        // is camelCase ("rules", "name", "type", "value") while the model is
        // PascalCase, and the default case-sensitive deserializer silently
        // loaded 0 rules on every build.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? path = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "sample_mappings.json");
            if (File.Exists(candidate)) { path = candidate; break; }
            dir = dir.Parent;
        }
        Assert.True(path != null, "sample_mappings.json not found in any ancestor of the test output dir");

        var service = new MappingService();
        await service.LoadRulesAsync(path);

        Assert.Equal(7, service.Rules.Rules.Count);
        var first = service.Rules.Rules[0];
        Assert.Equal("Click OK button", first.Name);
        Assert.Equal("OK", first.Pattern);
        Assert.Single(first.Actions);
        Assert.Equal(ActionType.Click, first.Actions[0].Type);
        var keystroke = service.Rules.Rules.Single(r => r.Name == "Press Enter");
        Assert.Equal(ActionType.Keystroke, keystroke.Actions[0].Type);
        Assert.Equal("Enter", keystroke.Actions[0].Value);
    }

    [Fact]
    public void MatchText_IgnoresInvalidRulesSafely()
    {
        var service = ServiceWith(
            new MappingRule { Name = "Broken", Pattern = "([a-z" },
            new MappingRule
            {
                Name = "Good",
                Pattern = "^hello",
                Actions = new List<AutomationAction>
                {
                    new() { Type = ActionType.Keystroke, Value = "hi" }
                }
            });

        var actions = service.MatchText("hello world");

        Assert.Single(actions);
    }

    [Fact]
    public void MatchText_ReturnsEmptyWhenNothingMatches()
    {
        var service = ServiceWith(new MappingRule { Name = "Good", Pattern = "^bye" });

        Assert.Empty(service.MatchText("hello world"));
    }
}
