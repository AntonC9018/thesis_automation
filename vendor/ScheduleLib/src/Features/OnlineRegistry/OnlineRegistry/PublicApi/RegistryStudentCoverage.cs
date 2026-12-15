using ScheduleLib.Parsing;

namespace ScheduleLib.OnlineRegistry;

/// <summary>Aggregates roster coverage without treating additional-course lists as new attendance audiences.</summary>
internal sealed class RegistryStudentCoverage(
    StudentAttendanceList attendance,
    IReadOnlyDictionary<string, string>? aliases)
{
    private static readonly IEqualityComparer<Name> NameComparer =
        Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer.Instance;

    private readonly Dictionary<StudentsLookupKey, SourceCoverage> _sources = [];
    private readonly List<RosterCoverage> _rosters = [];

    internal void Observe(
        HtmlStudent[] students,
        IEnumerable<StudentsLookupKey> routedKeys,
        IEnumerable<StudentsLookupKey> membershipKeys,
        IReadOnlyCollection<Name>? extraMatchedNames = null)
    {
        foreach (var key in routedKeys.Distinct())
        {
            foreach (var source in attendance.StudentNameSources(key))
            {
                var audience = source.Key;
                if (!_sources.TryGetValue(audience, out var coverage))
                {
                    coverage = new();
                    _sources.Add(audience, coverage);
                }

                coverage.Names.UnionWith(source.Names.Select(student => student.Key));
                coverage.Rosters.Add(students);
            }
        }

        var sources = new Dictionary<StudentsLookupKey, NamesInDb>();
        var complete = true;
        foreach (var key in membershipKeys.Distinct())
        {
            var matchingSources = attendance.StudentNameSources(key)
                .ToArray();
            var coveredGroups = matchingSources.SelectMany(source => source.Key.Groups)
                .ToHashSet();

            bool HasIncompleteAttendanceCoverage()
            {
                if (matchingSources.Length == 0)
                {
                    return true;
                }

                if (matchingSources.Any(source => source.Names.Count == 0))
                {
                    return true;
                }

                if (key.Groups.Any(parent => !coveredGroups.Contains(parent)))
                {
                    return true;
                }

                return false;
            }

            if (HasIncompleteAttendanceCoverage())
            {
                complete = false;
            }

            foreach (var source in matchingSources)
            {
                var audience = source.Key;
                NamesInDb namesInDb;
                if (sources.TryGetValue(audience, out var known))
                {
                    namesInDb = NamesInDb.Create([
                        .. known.Concat(source.Names)
                            .Select(student => student.Key)
                            .Distinct(NameComparer),
                    ]);
                }
                else
                {
                    namesInDb = source.Names;
                }

                sources[audience] = namesInDb;
            }
        }

        var matchedExtras = new HashSet<Name>(NameComparer);
        if (extraMatchedNames is not null)
        {
            matchedExtras.UnionWith(extraMatchedNames);
        }

        _rosters.Add(new RosterCoverage(
            students,
            sources,
            complete,
            matchedExtras));
    }

    internal void ObserveFallbackSourceMatches(
        StudentsLookupKey routedKey,
        IReadOnlyCollection<Name> matchedFallbackNames)
    {
        if (matchedFallbackNames.Count == 0)
        {
            return;
        }

        foreach (var source in attendance.StudentNameSources(routedKey))
        {
            var audience = source.Key;
            if (!_sources.TryGetValue(audience, out var coverage))
            {
                coverage = new();
                _sources.Add(audience, coverage);
            }

            coverage.Names.UnionWith(source.Names.Select(student => student.Key));
            foreach (var studentName in matchedFallbackNames)
            {
                if (!source.Names.NameToIndex(studentName).IsInvalid)
                {
                    coverage.Matched.Add(studentName);
                }
            }
        }
    }

    // Called only after every relevant list for the course was processed successfully.
    internal void Report(
        Schedule schedule,
        CourseId course,
        RegistrySyncDiagnostics? diagnostics)
    {
        if (diagnostics is null)
        {
            return;
        }

        foreach (var (key, source) in _sources)
        {
            var names = NamesInDb.Create([.. source.Names]);
            foreach (var roster in source.Rosters)
            {
                _ = StudentNameRemapHelper.Create(
                    roster,
                    names,
                    [],
                    aliases,
                    source.Matched);
            }

            var missing = source.Names
                .Where(student => !source.Matched.Contains(student))
                .ToList();
            if (missing.Count == 0)
            {
                continue;
            }

            var courseName = schedule.Get(course).FullName;
            var groupNames = key.Groups.ToString(schedule);
            diagnostics.ReportAttendanceStudentsNotInRegistry(
                course: courseName,
                @group: groupNames,
                students: missing,
                lessonType: key.LessonType,
                partition: key.GroupPartition);
        }

        // Related lists share one diagnostic, while each roster is checked only against
        // its own membership sources. A combined list must not validate a name in
        // an unrelated parent-only list through a transitive source connection.
        var remaining = _rosters.ToList();
        while (remaining.Count != 0)
        {
            var component = new List<RosterCoverage> { remaining[0] };
            remaining.RemoveAt(0);
            var sources = new Dictionary<StudentsLookupKey, NamesInDb>(component[0].Sources);
            for (var index = 0; index < component.Count; index++)
            {
                foreach (var roster in remaining.Where(roster => roster.Sources.Keys.Any(sources.ContainsKey))
                             .ToArray())
                {
                    component.Add(roster);
                    remaining.Remove(roster);
                    foreach (var source in roster.Sources)
                    {
                        sources.TryAdd(source.Key, source.Value);
                    }
                }
            }
            var unknown = new List<Name>();
            foreach (var roster in component.Where(roster =>
                     {
                         if (!roster.Complete)
                         {
                             return false;
                         }

                         if (roster.Sources.Count != 0)
                         {
                             return true;
                         }

                         return false;
                     }))
            {
                var names = NamesInDb.Create([
                    .. roster.Sources.SelectMany(source =>
                        {
                            var sourceNames = source.Value.Select(student => student.Key);
                            var coveredNames = _sources.TryGetValue(source.Key, out var coverage)
                                ? (IEnumerable<Name>) coverage.Names
                                : [];
                            return sourceNames.Concat(coveredNames);
                        })
                        .Concat(roster.ExtraMatchedNames)
                        .Distinct(NameComparer),
                ]);
                _ = StudentNameRemapHelper.Create(
                    roster.Students,
                    names,
                    unknown,
                    aliases,
                    excludeExpelled: true);
            }
            var unknownStudents = unknown.Distinct(NameComparer)
                .ToList();
            if (unknownStudents.Count == 0)
            {
                continue;
            }

            var groups = string.Join(
                ", ",
                sources.Keys.SelectMany(key => key.Groups)
                    .Distinct()
                    .Select(parent => schedule.Get(parent).Name)
                    .Order(StringComparer.Ordinal));
            var partitions = string.Join(
                "; ",
                sources.Keys.Select(key => RegistrySyncDiagnostics.DescribePartition(key.GroupPartition))
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal));
            var types = string.Join(
                ", ",
                sources.Keys.Select(key => key.LessonType)
                    .Distinct()
                    .Order());
            var courseName = schedule.Get(course).FullName;
            diagnostics.ReportUnmatchedAttendanceStudents(
                course: courseName,
                @group: groups,
                students: unknownStudents,
                lessonTypes: types,
                partitions: partitions);
        }
    }

    private sealed class SourceCoverage
    {
        internal HashSet<Name> Names { get; } = new(NameComparer);
        internal HashSet<Name> Matched { get; } = new(NameComparer);
        internal HashSet<HtmlStudent[]> Rosters { get; } = [];
    }

    private sealed record RosterCoverage(
        HtmlStudent[] Students,
        Dictionary<StudentsLookupKey, NamesInDb> Sources,
        bool Complete,
        HashSet<Name> ExtraMatchedNames);
}
