using System;
using IronyModManager.Models.Common;
using Xunit;

namespace IronyModManager.Services.Tests;

public sealed class AchievementRulesTests
{
    private readonly AchievementRules rules = new();

    [Fact]
    public void Schema_respects_effective_prefix_semantics_and_independent_epochs()
    {
        var original = rules.Describe(["COMMON", "é", "in_game/common"]);
        Assert.Equal(original, rules.Describe(["É", "common", "common", "in_game/common"]));
        Assert.NotEqual(original, rules.Describe(["É", "common", "in_game/common", "gfx"]));
        Assert.NotEqual(original, rules.Describe(["É", "common ", "in_game/common"]));
        Assert.NotEqual(original, rules.Describe(["É", "common", "in_game\\common"]));
        Assert.NotEqual(original, rules.Describe(["É", "common", "in_game/common"], 2));
        Assert.NotEqual(original, original with { EvaluatorVersion = 2 });
        Assert.NotEqual(rules.Describe([]), rules.Describe(null));
        Assert.Equal(StringComparer.OrdinalIgnoreCase.Equals("ſ", "s"),
            rules.Describe(["ſ"]) == rules.Describe(["s"]));
    }

    [Theory]
    [InlineData("COMMON_extra/a", AchievementStatus.NotCompatible)]
    [InlineData("in_game/common_extra/a", AchievementStatus.NotCompatible)]
    [InlineData("in_gameplay/common/a", AchievementStatus.Compatible)]
    [InlineData("gfx/name", AchievementStatus.Compatible)]
    public void Preserves_prefix_not_component_matching(string name, AchievementStatus expected)
    {
        Assert.Equal(expected, rules.Evaluate(["common", "in_game/common"], [name]));
        Assert.Equal(AchievementStatus.NotEvaluated, rules.Evaluate(null, [name]));
        Assert.Equal(AchievementStatus.AttemptedEvaluation, rules.Evaluate([], []));
        Assert.Equal(AchievementStatus.Compatible, rules.Evaluate([], [name]));
    }
}
