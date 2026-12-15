using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using IronyModManager.Models.Common;

namespace IronyModManager.Services;

public sealed class AchievementRules
{
    public AchievementStatus Evaluate(IEnumerable<string> prefixes, IReadOnlyList<string> names)
    {
        if (prefixes == null) return AchievementStatus.NotEvaluated;
        if (names.Count == 0) return AchievementStatus.AttemptedEvaluation;
        return names.Any(name => prefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            ? AchievementStatus.NotCompatible : AchievementStatus.Compatible;
    }

    public AchievementCompatibilitySchema Describe(IEnumerable<string> folders, int version = 1)
    {
        // Only fold when the evaluator agrees. In particular U+017F is not ASCII S.
        var keys = folders?.Select(prefix =>
        {
            var upper = prefix.ToUpperInvariant();
            return string.Equals(prefix, upper, StringComparison.OrdinalIgnoreCase) ? upper : prefix;
        }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { Format = 1, Prefixes = keys });
        return new(version, Convert.ToHexString(SHA256.HashData(bytes)), 1);
    }
}
