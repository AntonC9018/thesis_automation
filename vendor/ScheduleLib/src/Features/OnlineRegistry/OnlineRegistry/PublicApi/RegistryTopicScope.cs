using System.Text;
using Anton.Utilities;

namespace ScheduleLib.OnlineRegistry;

/// <summary>
/// Readable <c>(scope)</c> suffixes for grouped registry topics.
/// Formats, appends, and splits validated audience strings.
/// </summary>
/// <remarks>
/// Canonical <see cref="Format"/> layout (documented choice):
/// <code>
/// Parent1 (ro), Parent2 (en) /alt:Alt /spec:Spec /I
/// </code>
/// <list type="bullet">
/// <item>Parents are ordered by <see cref="Group.Name"/> (<see cref="StringComparison.Ordinal"/>),
/// then language, then id, and joined with <c>", "</c>.</item>
/// <item>Each parent carries its teaching language <c>(ro|ru|en)</c> (lowercase via
/// <see cref="LanguageHelper.GetName"/>) when the language is known.
/// <see cref="Language.None"/> (and any non-teaching value) emits no suffix.</item>
/// <item>Explicit partition dimensions follow the parents, each as a <c>/</c> token
/// joined with single spaces, in <see cref="PartitionDimensions.DisplayOrder"/>
/// (alternative, specialization, subgroup):
/// <c>/alt:Value</c>, <c>/spec:Value</c>, and the subgroup token.</item>
/// <item>Subgroup tokens: language subgroups emit <c>/ro|/ru|/en</c> (canonical short
/// form, so <c>eng</c> becomes <c>/en</c>); numeric subgroups emit their canonical
/// upper-roman form (<c>/I</c>, <c>/II</c>); every other subgroup emits
/// <c>/sub:Value</c> verbatim.</item>
/// <item>Specialization and alternative values always carry <c>spec:</c>/<c>alt:</c>
/// prefixes (even when only one dimension is active) so multi-dimension scopes
/// stay unambiguous.</item>
/// </list>
/// <see cref="TrySplit"/> treats scopes as opaque: a terminal balanced <c>(...)</c>
/// is a scope only when its complete contents equal a supplied known audience
/// string (case-insensitive) or a safe language/numeric/spacing alias of one.
/// Arbitrary topic text such as <c>Feature (optional)</c> never matches.
/// </remarks>
internal static class RegistryTopicScope
{
    internal static string Format(
        Schedule schedule,
        LessonGroups groups,
        GroupPartitionKey partition)
    {
        ArgumentNullException.ThrowIfNull(schedule);

        var ids = new List<GroupId>();
        foreach (var id in groups)
        {
            ids.Add(id);
        }
        ids.Sort((a, b) =>
        {
            var nameA = schedule.Get(a).Name;
            var nameB = schedule.Get(b).Name;
            int comparison = string.Compare(
                strA: nameA,
                strB: nameB,
                StringComparison.Ordinal);
            if (comparison != 0)
            {
                return comparison;
            }

            var languageA = schedule.Get(a).Language;
            var languageB = schedule.Get(b).Language;
            comparison = languageA.CompareTo(languageB);
            if (comparison != 0)
            {
                return comparison;
            }
            return a.Value.CompareTo(b.Value);
        });

        var parents = new List<string>(ids.Count);
        foreach (var id in ids)
        {
            var group = schedule.Get(id);
            if (group.Language is Language.Ro or Language.Ru or Language.En)
            {
                var languageLabel = group.Language.GetName();
                parents.Add($"{group.Name} ({languageLabel})");
            }
            else
            {
                parents.Add(group.Name);
            }
        }
        var basePart = string.Join(", ", parents);

        var tokens = new List<string>(3);
        if (!string.IsNullOrEmpty(partition.Alternative.Value))
        {
            tokens.Add($"/alt:{partition.Alternative.Value}");
        }
        if (!string.IsNullOrEmpty(partition.Specialization.Value))
        {
            tokens.Add($"/spec:{partition.Specialization.Value}");
        }
        if (!string.IsNullOrEmpty(partition.SubGroup.Value))
        {
            var subGroupToken = FormatSubGroupToken(partition.SubGroup.Value!);
            tokens.Add(subGroupToken);
        }

        if (tokens.Count == 0)
        {
            return basePart;
        }
        if (basePart.Length == 0)
        {
            return string.Join(" ", tokens);
        }
        return $"{basePart} {string.Join(" ", tokens)}";
    }

    private static string FormatSubGroupToken(string value)
    {
        if (string.Equals(
                value,
                SpecialSubGroups.Eng.Value,
                StringComparison.OrdinalIgnoreCase))
        {
            return "/en";
        }
        if (LanguageHelper.ParseName(value.AsSpan()) is { } language
            && language is Language.Ro or Language.Ru or Language.En)
        {
            return $"/{language.GetName()}";
        }
        var upper = value.ToUpperInvariant();
        if (NumberHelper.FromRoman(upper.AsSpan()) is not null)
        {
            return $"/{upper}";
        }
        if (int.TryParse(value, out int arabic))
        {
            if (arabic >= 1)
            {
                if (arabic <= 10)
                {
                    string toRoman = NumberHelper.ToRoman(arabic);
                    return $"/{toRoman}";
                }
            }
        }
        return $"/sub:{value}";
    }

    // Replacing a recognized trailing scope keeps re-emission idempotent. Blank topics stay
    // unchanged so that missing topics are not concealed.
    internal static string? Append(
        string? topic,
        string scope,
        IReadOnlyCollection<string> knownScopes)
    {
        ArgumentNullException.ThrowIfNull(knownScopes);
        if (string.IsNullOrWhiteSpace(scope))
        {
            throw new ArgumentException(message: "Scope must not be empty.", paramName: nameof(scope));
        }
        if (string.IsNullOrWhiteSpace(topic))
        {
            return topic;
        }
        if (!TrySplit(
                topic: topic,
                knownScopes,
                baseTopic: out var baseTopic,
                scope: out _))
        {
            return $"{topic.TrimEnd()} ({scope})";
        }

        if (baseTopic!.Length == 0)
        {
            return $"({scope})";
        }
        return $"{baseTopic} ({scope})";
    }

    // Unknown trailing parentheses such as "Feature (optional)" are topic text and stay intact.
    internal static bool TrySplit(
        string? topic,
        IReadOnlyCollection<string> knownScopes,
        out string? baseTopic,
        out string? scope)
    {
        baseTopic = null;
        scope = null;
        ArgumentNullException.ThrowIfNull(knownScopes);
        if (knownScopes.Count == 0)
        {
            return false;
        }

        if (!TryExtractTrailingParentheses(
                topic: topic,
                baseTopic: out var extractedBase,
                inner: out var inner))
        {
            return false;
        }

        if (!TryMatchKnownScope(
                inner: inner,
                knownScopes: knownScopes,
                matchedScope: out var matchedScope))
        {
            return false;
        }

        baseTopic = extractedBase;
        scope = matchedScope;
        return true;
    }

    /// <summary>
    /// Returns true when <paramref name="topic"/> carries a trailing scope belonging to a foreign
    /// (single, merged, or retired canonical language-tagged) audience rather than any of
    /// <paramref name="ownKnownScopes"/> or <paramref name="ownGroupNames"/>.
    /// </summary>
    internal static bool IsForeignScopedTopic(
        string? topic,
        IReadOnlyCollection<string> foreignKnownScopes,
        IReadOnlyCollection<string>? ownKnownScopes = null,
        IReadOnlySet<string>? ownGroupNames = null)
    {
        ArgumentNullException.ThrowIfNull(foreignKnownScopes);
        if (!TryExtractTrailingParentheses(
                topic: topic,
                baseTopic: out _,
                inner: out var inner))
        {
            return false;
        }

        if (ownKnownScopes is { Count: > 0 })
        {
            if (TryMatchKnownScope(
                    inner: inner,
                    knownScopes: ownKnownScopes,
                    matchedScope: out _))
            {
                return false;
            }
        }

        if (TryMatchKnownScope(
                inner: inner,
                knownScopes: foreignKnownScopes,
                matchedScope: out _))
        {
            return true;
        }

        var parts = inner.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length >= 2)
        {
            bool allForeign = true;
            foreach (var part in parts)
            {
                if (part.Length == 0)
                {
                    allForeign = false;
                    break;
                }

                if (!IsSingleForeignScopePart(part, foreignKnownScopes, ownGroupNames))
                {
                    allForeign = false;
                    break;
                }
            }

            if (allForeign)
            {
                return true;
            }
        }

        if (IsCanonicalForeignGroupScope(inner, ownGroupNames))
        {
            return true;
        }

        return false;
    }

    private static bool IsSingleForeignScopePart(
        string part,
        IReadOnlyCollection<string> foreignKnownScopes,
        IReadOnlySet<string>? ownGroupNames)
    {
        if (TryMatchKnownScope(
                inner: part,
                knownScopes: foreignKnownScopes,
                matchedScope: out _))
        {
            return true;
        }

        if (IsCanonicalForeignGroupScope(part, ownGroupNames))
        {
            return true;
        }

        return false;
    }

    // Matches canonical group scopes such as "DJ2503 (en)" or "DJ2503 (en) /I" whose parent group
    // is not in ownGroupNames, so retired fallback rows stay protected even after removal from schedule.
    private static bool IsCanonicalForeignGroupScope(
        string candidate,
        IReadOnlySet<string>? ownGroupNames)
    {
        if (ownGroupNames is null)
        {
            return false;
        }

        var open = candidate.IndexOf('(');
        if (open <= 0)
        {
            return false;
        }

        var close = candidate.IndexOf(')', startIndex: open + 1);
        if (close <= open + 1)
        {
            return false;
        }

        var groupToken = candidate.Substring(startIndex: 0, length: open)
            .Trim();
        if (groupToken.Length == 0 || groupToken.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var languageLength = close - open - 1;
        var languageToken = candidate.Substring(startIndex: open + 1, length: languageLength)
            .Trim();
        if (LanguageHelper.ParseName(languageToken.AsSpan()) is not (Language.Ro or Language.Ru or Language.En))
        {
            return false;
        }

        var remainder = candidate.Substring(startIndex: close + 1)
            .Trim();
        if (remainder.Length > 0)
        {
            if (!remainder.StartsWith('/'))
            {
                return false;
            }
        }

        if (!ownGroupNames.Contains(groupToken))
        {
            return true;
        }

        return false;
    }

    private static bool TryExtractTrailingParentheses(
        string? topic,
        out string baseTopic,
        out string inner)
    {
        baseTopic = "";
        inner = "";
        if (string.IsNullOrWhiteSpace(topic))
        {
            return false;
        }

        var trimmed = topic.TrimEnd();
        if (!trimmed.EndsWith(')'))
        {
            return false;
        }

        int depth = 0;
        int open = -1;
        for (int i = trimmed.Length - 1; i >= 0; i--)
        {
            char c = trimmed[i];
            if (c == ')')
            {
                depth++;
            }
            else if (c == '(')
            {
                depth--;
                if (depth == 0)
                {
                    open = i;
                    break;
                }
                if (depth < 0)
                {
                    return false;
                }
            }
        }

        if (open < 0)
        {
            return false;
        }

        var innerLength = trimmed.Length - open - 2;
        var extractedInner = trimmed.Substring(startIndex: open + 1, length: innerLength)
            .Trim();
        if (extractedInner.Length == 0)
        {
            return false;
        }

        baseTopic = trimmed.Substring(startIndex: 0, length: open)
            .TrimEnd();
        inner = extractedInner;
        return true;
    }

    private static bool TryMatchKnownScope(
        string inner,
        IReadOnlyCollection<string> knownScopes,
        out string matchedScope)
    {
        matchedScope = "";
        if (knownScopes.Count == 0)
        {
            return false;
        }

        foreach (var known in knownScopes)
        {
            if (string.IsNullOrWhiteSpace(known))
            {
                continue;
            }
            if (string.Equals(
                    a: inner,
                    b: known,
                    StringComparison.OrdinalIgnoreCase))
            {
                matchedScope = known;
                return true;
            }
        }

        var normalizedInner = NormalizeAlias(inner);
        foreach (var known in knownScopes)
        {
            if (string.IsNullOrWhiteSpace(known))
            {
                continue;
            }
            var normalizedKnown = NormalizeAlias(known);
            if (string.Equals(
                    a: normalizedInner,
                    b: normalizedKnown,
                    StringComparison.OrdinalIgnoreCase))
            {
                matchedScope = known;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Safe older-spelling normalization for language/numeric partitions plus spacing
    /// tolerance around <c>/</c>. Applied to both sides before comparison, so only
    /// exact-variant matches count; arbitrary text is never stripped.
    /// Covers: <c>(eng)</c> to <c>(en)</c>, <c>/eng</c> to <c>/en</c>,
    /// <c>/1</c> to <c>/I</c> (1-10), and <c> /</c> to <c>/</c>.
    /// </summary>
    private static string NormalizeAlias(string value)
    {
        var result = value.Trim();
        result = result.Replace(
            " (",
            "(",
            StringComparison.Ordinal);
        while (result.Contains(" /", StringComparison.Ordinal))
        {
            result = result.Replace(
                " /",
                "/",
                StringComparison.Ordinal);
        }
        result = result.Replace(
            "(eng)",
            "(en)",
            StringComparison.OrdinalIgnoreCase);
        result = ReplaceToken(
            value: result,
            oldToken: "/eng",
            newToken: "/en");
        for (int number = 10; number >= 1; number--)
        {
            var oldPartition = "/" + number;
            var roman = NumberHelper.ToRoman(number);
            var newPartition = $"/{roman}";
            result = ReplaceToken(
                value: result,
                oldToken: oldPartition,
                newToken: newPartition);
        }
        return result;
    }

    private static string ReplaceToken(
        string value,
        string oldToken,
        string newToken)
    {
        var result = new StringBuilder(value.Length);
        int i = 0;
        while (i < value.Length)
        {
            bool MatchesTokenBoundary()
            {
                if (i + oldToken.Length > value.Length)
                {
                    return false;
                }
                if (!value.AsSpan(start: i, length: oldToken.Length)
                        .Equals(oldToken, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (i + oldToken.Length == value.Length)
                {
                    return true;
                }

                if (!char.IsLetterOrDigit(value[i + oldToken.Length]))
                {
                    return true;
                }

                return false;
            }

            if (MatchesTokenBoundary())
            {
                result.Append(newToken);
                i += oldToken.Length;
            }
            else
            {
                result.Append(value[i]);
                i++;
            }
        }
        return result.ToString();
    }
}
