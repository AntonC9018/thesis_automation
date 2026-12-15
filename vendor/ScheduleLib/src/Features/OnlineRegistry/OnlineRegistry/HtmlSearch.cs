using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ScheduleLib.Dates;
using Anton.Utilities;
using ScheduleLib.Parsing;
using Anton.Utilities.Parsing;
using ScheduleLib.Parsing.GroupParser;

namespace ScheduleLib.OnlineRegistry;

public readonly record struct CourseLink(
    CourseId CourseId,
    Uri Url);

public readonly record struct GroupLink
{
    public readonly FoundGroups Groups;
    public readonly GroupPartitionKey GroupPartition;
    public readonly Uri Uri;
    public readonly Uri EvaluationUri;
    public readonly bool IsAdditionalCourses;

    public GroupLink(
        in FoundGroups groups,
        GroupPartitionKey groupPartition,
        Uri uri,
        Uri evaluationUri,
        bool isAdditionalCourses = false)
    {
        Groups = groups;
        GroupPartition = groupPartition;
        Uri = uri;
        EvaluationUri = evaluationUri;
        IsAdditionalCourses = isAdditionalCourses;
    }
}

public readonly record struct RemoteLessonInstance : IDateTime
{
    public required DateTime DateTime { get; init; }
    public required LessonType LessonType { get; init; }
    public required Uri EditUri { get; init; }
    public required Uri ViewUri { get; init; }
    public required Attendance[] Attendance { get; init; }
    public required string? Topic { get; init; }
}

internal readonly struct ScanCoursesParams
{
    public required IDocument Document { get; init; }
    public required Semester Semester { get; init; }
    public required Func<string, CourseId?> FindCourse { get; init; }
}

internal readonly struct ScanGroupsParams
{
    public required IDocument Document { get; init; }
    public required GroupParseContext GroupParseContext { get; init; }
    public required GroupPartitionResolver GroupPartitionResolver { get; init; }
    public required SearchGroupId SearchGroupId { get; init; }
    public required ParseErrorHandler ParseErrorHandler { get; init; }
}

internal delegate LessonGroups SearchGroupId(ref GroupForSearch group);

public readonly record struct GroupParseErrorContext(
    GroupParsingException Exception,
    string String);

internal delegate void ParseErrorHandler(GroupParseErrorContext context);

internal readonly struct ScanLessonsParams
{
    public required IDocument Document { get; init; }
    public required IRegistryLessonParserErrorHandler ErrorHandler { get; init; }
    public required Func<Task<IDocument>> GetAddLessonDocument { get; init; }
}

internal readonly struct ScanLessonResult
{
    public required IEnumerable<RemoteLessonInstance> Lessons { get; init; }
    public required HtmlStudent[] Students { get; init; }
}

internal readonly record struct HtmlStudent(
    string Name,
    bool IsExpelled);

internal static class HtmlSearch
{
    internal static IEnumerable<CourseLink> ScanCoursesDocumentForLinks(ScanCoursesParams p)
    {
        string semString = SemString(p.Semester);
        var queryString = $"#nav-{semString} > div > span:nth-of-type(2) > a";

        var anchors = p.Document.QuerySelectorAll(queryString);
        foreach (var el in anchors)
        {
            var anchor = (IHtmlAnchorElement) el;
            var url = anchor.Href;
            var courseName = anchor.Text;
            if (courseName.EndsWith(','))
            {
                courseName = courseName[..^1];
            }
            if (p.FindCourse(courseName) is { } courseId)
            {
                yield return new(courseId, new(url));
            }
        }

        static string SemString(Semester session)
        {
            return session switch
            {
                Semester.Sem1 => "1",
                Semester.Sem2 => "2",
                _ => throw new UnsupportedSemesterException(session),
            };
        }
    }

    internal static IEnumerable<GroupLink> ScanGroupsDocumentForLinks(ScanGroupsParams p)
    {
        const string path = """form[name="lesson"] > div.row:nth-of-type(2) > div.col:nth-of-type(1) > div.row""";
        var rows = p.Document.QuerySelectorAll<IHtmlDivElement>(path);
        foreach (var row in rows)
        {
            var urls = row.QuerySelectorAll<IHtmlAnchorElement>("a")
                .ToArray();
            if (urls.Length != 2)
            {
                throw new UnexpectedGroupLinkCountException(
                    actualCount: urls.Length,
                    expectedCount: 2);
            }

            Uri groupUri;
            GroupPartitionKey groupPartition;
            FoundGroups foundGroups;
            bool isAdditionalCourses;
            {
                var anchor = urls[0];
                var url = anchor.Href;
                var groupName = anchor.Text;
                GroupForSearch groupForSearch;
                try
                {
                    groupForSearch = RegistryScraping.ParseGroupFromOnlineRegistry(p.GroupParseContext, groupName);
                }
                catch (GroupParsingException e)
                {
                    var scanGroupsParams = p;
                    GroupParseErrorContext context = new(e, groupName);
                    scanGroupsParams.ParseErrorHandler(context);
                    continue;
                }

                // Repeats and unconfirmed historical (S)/(D) markers are skipped
                // before producing navigable links or accessing remote lessons.
                bool ShouldSkipGroup(in GroupForSearch candidate)
                {
                    if (candidate.IsRepeat)
                    {
                        return true;
                    }
                    var subGroupName = candidate.SubGroupName.Span;
                    if (subGroupName.Equals("S", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if (subGroupName.Equals("D", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    return false;
                }

                if (ShouldSkipGroup(in groupForSearch))
                {
                    continue;
                }
                var groups = p.SearchGroupId(ref groupForSearch);
                if (groups.Count == 0)
                {
                    continue;
                }

                if (groupForSearch.IsWildcard && groups.Count == 0)
                {
                    throw new NonWildcardGroupMatchRequiredException();
                }
                groupPartition = p.GroupPartitionResolver.Resolve(in groupForSearch);
                groupUri = new Uri(url);
                isAdditionalCourses = groupForSearch.IsAdditionalCourses;
                foundGroups = new()
                {
                    Value = groups,
                    IsWildcard = groupForSearch.IsWildcard,
                    IsCombined = RegistryFacultyLabels.IsCombined(groupForSearch.FacultyName),
                };
            }

            Uri evaluationUri;
            {
                var anchor = urls[1];
                var url = anchor.Href;
                evaluationUri = new Uri(url);
            }

            yield return new(
                uri: groupUri,
                evaluationUri: evaluationUri,
                groups: foundGroups,
                groupPartition: groupPartition,
                isAdditionalCourses: isAdditionalCourses);
        }
    }

    internal static Uri ScanForLessonAddLink(IDocument doc)
    {
        var anchor = doc
            .QuerySelectorAll<IHtmlAnchorElement>("div > a")
            .First(a => IgnoreDiacriticsAndCaseComparer.Instance.Equals(x: a.TextContent, y: "Adaugare"));
        var href = anchor.Href;
        var uri = new Uri(href);
        return uri;
    }

    private readonly struct EditableLessonsInfoEnumerable : IEnumerable<RemoteLessonInstance>
    {
        private readonly EditableLessonsHelper _editableTable;
        private readonly AttendanceTableHelper _attendanceTable;

        public EditableLessonsInfoEnumerable(
            EditableLessonsHelper editableTable,
            AttendanceTableHelper attendanceTable)
        {
            _editableTable = editableTable;
            _attendanceTable = attendanceTable;
        }

        public Enumerator GetEnumerator()
        {
            return new Enumerator(this);
        }

        IEnumerator<RemoteLessonInstance> IEnumerable<RemoteLessonInstance>.GetEnumerator()
        {
            return new Enumerator(this);
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return new Enumerator(this);
        }

        public struct Enumerator : IEnumerator<RemoteLessonInstance>
        {
            private readonly EditableLessonsInfoEnumerable _e;
            private int _indexEditable;
            private int _indexNonEditable;
            private EditableLessonsHelper.Lesson _editableLesson;

            public Enumerator(EditableLessonsInfoEnumerable e)
            {
                _e = e;
                _indexEditable = -1;
                _indexNonEditable = -1;
            }

            public bool MoveNext()
            {
                _indexEditable++;
                if (_indexEditable >= _e._editableTable.LessonCount)
                {
                    return false;
                }
                _editableLesson = _e._editableTable.GetLesson(_indexEditable);

                while (true)
                {
                    _indexNonEditable++;
                    if (_indexNonEditable >= _e._attendanceTable.LessonCount)
                    {
                        throw new AttendanceLessonCountMismatchException(
                            editableIndex: _indexEditable,
                            attendanceLessonCount: _e._attendanceTable.LessonCount);
                    }

                    var info = _e._attendanceTable.GetLesson(_indexNonEditable);
                    if (info.DateTime > _editableLesson.DateTime)
                    {
                        throw new AttendanceTableMissingLessonDateTimeException(_editableLesson.DateTime);
                    }
                    if (info.DateTime == _editableLesson.DateTime)
                    {
                        return true;
                    }
                }
            }

            public RemoteLessonInstance Current
            {
                get
                {
                    var attendanceCells = _e._attendanceTable.DayCells(_indexNonEditable);
                    var attendance = ExtractAttendance(attendanceCells.Cells);
                    return new()
                    {
                        EditUri = _editableLesson.EditUri,
                        ViewUri = _editableLesson.ViewUri,
                        DateTime = _editableLesson.DateTime,
                        LessonType = _editableLesson.LessonType,
                        Attendance = attendance,
                        Topic = _editableLesson.Topic,
                    };
                }
            }

            private Attendance[] ExtractAttendance(IEnumerable<IHtmlTableCellElement> attendanceValues)
            {
                var b = ArrayBuilder.Create<Attendance>(_e._attendanceTable.StudentCount);
                foreach (var x in attendanceValues)
                {
                    var t = x.TextContent.AsSpan()
                        .Trim();
                    var attendance = AttendanceHelper.Parse(t);
                    b.Add(attendance);
                }
                return b.Complete();
            }

            object? IEnumerator.Current => Current;

            public void Dispose()
            {
            }

            public void Reset()
            {
                throw new NotSupportedException();
            }
        }
    }

    private readonly struct EditableLessonsHelper
    {
        private readonly IHtmlTableElement _table;
        private readonly IRegistryLessonParserErrorHandler _errorHandler;
        private const int lessonRowStart = 1;

        public EditableLessonsHelper(
            IHtmlTableElement table,
            IRegistryLessonParserErrorHandler errorHandler)
        {
            _table = table;
            _errorHandler = errorHandler;
        }

        private const int attendanceStartColIndex = 3;
        private const int attendanceStartRowIndex = 1; // skip header

        public int StudentCount
        {
            get
            {
                if (_table == null)
                {
                    return 0;
                }
                return _table.Rows.Length - attendanceStartRowIndex;
            }
        }

        public int LessonCount
        {
            get
            {
                return _table.Rows.Length - lessonRowStart;
            }
        }

        public record struct Lesson
        {
            public required LessonType LessonType { get; init; }
            public required DateTime DateTime { get; init; }
            public required Uri ViewUri { get; init; }
            public required string Topic { get; init; }
            public required Uri EditUri { get; init; }
        }

        public readonly record struct LessonHeader(LessonType LessonType, DateTime DateTime, Uri ViewUri);

        public Lesson GetLesson(int i)
        {
            var row = _table.Rows[i + lessonRowStart];
            var header = ProcessFirst(row.Cells[0], _errorHandler);
            var topic = ExtractTopic(row.Cells[1]);
            var editUri = ProcessEdit(row.Cells[2]);
            return new Lesson
            {
                LessonType = header.LessonType,
                DateTime = header.DateTime,
                ViewUri = header.ViewUri,
                Topic = topic,
                EditUri = editUri,
            };
        }

        private static LessonHeader ProcessFirst(
            IHtmlTableCellElement cell,
            IRegistryLessonParserErrorHandler errorHandler)
        {
            var dateTimeAndTypeCell = (IHtmlTableDataCellElement) cell;
            var children = dateTimeAndTypeCell.ChildNodes;

            LessonType lessonType;
            {
                var typeNode = children[^1];
                var typeText = typeNode.TextContent;
                lessonType = ParseLessonType(typeText, errorHandler);
            }

            var anchor = children.OfType<IHtmlAnchorElement>()
                .First();

            DateTime dateTime;
            {
                var dateTimeText = anchor.Text;
                var span = dateTimeText.AsSpan();
                span = span.Trim();
                const string format = "dd.MM.yyyy HH:mm";
                bool success = DateTime.TryParseExact(
                    format: format,
                    s: span,
                    provider: CultureInfo.InvariantCulture,
                    style: DateTimeStyles.AssumeLocal,
                    result: out dateTime);
                if (!success)
                {
                    throw new RegistryDateTimeParseException(
                        value: span.ToString(),
                        expectedFormat: format);
                }
            }

            Uri viewUri = new(anchor.Href);

            return new(
                lessonType,
                dateTime,
                viewUri);
        }

        private static string ExtractTopic(IHtmlTableCellElement cell)
        {
            var topicRaw = cell.TextContent;
            var parser = new SequenceReader(topicRaw);

            // Number in front.
            parser.SkipWhitespace();
            parser.SkipNumbers();
            parser.SkipWhitespace();

            // Padded with space at the end.
            var t = parser.PeekSpanUntilEnd()
                .TrimEnd();
            var topic = t.ToString();
            return topic;
        }

        private static Uri ProcessEdit(
            IHtmlTableCellElement cell)
        {
            var editCell = (IHtmlTableDataCellElement) cell;
            var editAnchor = (IHtmlAnchorElement) editCell.Children[0];
            var ret = new Uri(editAnchor.Href);
            return ret;
        }
    }

    private readonly struct AttendanceTableHelper
    {
        private readonly IHtmlTableElement? _table;

        public AttendanceTableHelper(IHtmlTableElement? table)
        {
            _table = table;
        }

        private const int attendanceStartColIndex = 3;
        private const int attendanceStartRowIndex = 1; // skip header

        public int StudentCount
        {
            get
            {
                if (_table == null)
                {
                    return 0;
                }
                return _table.Rows.Length - attendanceStartRowIndex;
            }
        }

        public int LessonCount
        {
            get
            {
                if (_table == null)
                {
                    return 0;
                }
                var headerRow = _table.Rows[0];
                var columnCount = headerRow.Cells.Length;
                return columnCount - attendanceStartColIndex;
            }
        }

        public IEnumerable<IHtmlTableCellElement> Cells(int column)
        {
            for (int i = 0; i < StudentCount; i++)
            {
                var row = _table!.Rows[attendanceStartRowIndex + i];
                var cell = row.Cells[column];
                yield return cell;
            }
        }

        public readonly record struct LessonAttendance(IEnumerable<IHtmlTableCellElement> Cells);

        public readonly record struct AttendanceLessonHeader(LessonType LessonType, DateTime DateTime);

        public LessonAttendance DayCells(int index)
        {
            return new(Cells(attendanceStartColIndex + index));
        }

        public AttendanceLessonHeader GetLesson(int index)
        {
            var headerRow = _table!.Rows[0];
            var cell = headerRow.Cells[attendanceStartColIndex + index];

            var parser = new SequenceReader(cell.TextContent);
            parser.SkipWhitespace();

            DateTime dateTime;
            {
                var bparser = parser.BufferedView();
                var skipResult = bparser.SkipUntilAny([',']);
                if (!skipResult.SkippedAny)
                {
                    throw new UnsupportedAttendanceHeaderDateFormatException(cell.TextContent);
                }

                var dateTimeSpan = parser.PeekSpanUntilPosition(bparser.Position);
                const string format = "dd.MM.yy HH:mm";
                bool success = DateTime.TryParseExact(
                    format: format,
                    s: dateTimeSpan,
                    provider: CultureInfo.InvariantCulture,
                    style: DateTimeStyles.AssumeLocal,
                    result: out dateTime);
                if (!success)
                {
                    throw new RegistryDateTimeParseException(
                        value: dateTimeSpan.ToString(),
                        expectedFormat: format);
                }
                parser.MoveTo(bparser.Position);
            }

            LessonType lessonType;
            {
                parser.SkipWhitespace();
                var bparser = parser.BufferedView();
                var skipped = bparser.SkipNotWhitespace();
                if (!skipped.SkippedAny)
                {
                    lessonType = LessonType.Unspecified;
                }
                else
                {
                    var span = parser.PeekSpanUntilPosition(bparser.Position);
                    lessonType = ParseLessonType(span);
                    parser.MoveTo(bparser.Position);
                }
            }

            return new(lessonType, dateTime);
        }
    }

    internal static async ValueTask<ScanLessonResult> ScanLessonsDocumentForLessonInstances(
        ScanLessonsParams p)
    {
        var tables = p.Document.QuerySelectorAll<IHtmlTableElement>("table")
            .Take(2)
            .ToArray();
        var lessonTable = new EditableLessonsHelper(tables[0], p.ErrorHandler);
        IHtmlTableElement? studentTableElement = tables.Length > 1 ? tables[1] : null;

        var attendanceTable = new AttendanceTableHelper(studentTableElement);

        HtmlStudent[] studentNames = [];
        if (attendanceTable.StudentCount != 0)
        {
            studentNames = attendanceTable
                .Cells(1)
                .Select(ParseCellAsStudent)
                .ToArray();
        }
        if (studentNames.Length == 0)
        {
            // Must query this from the lesson add thing.
            var addDoc = await p.GetAddLessonDocument();
            var table = (IHtmlTableElement?) addDoc.QuerySelector("table:last-of-type")!;
            if (table != null)
            {
                studentNames = FindStudents(table);
            }
        }

        var ret = new ScanLessonResult
        {
            Lessons = E(),
            Students = studentNames,
        };
        return ret;

        IEnumerable<RemoteLessonInstance> E()
        {
            var enumerable = new EditableLessonsInfoEnumerable(lessonTable, attendanceTable);
            return enumerable;
        }
    }

    internal static IHtmlTableElement FindAttendanceTable(IDocument doc)
    {
        var querySelectorAll =
            doc.QuerySelectorAll("table");
        var table = (IHtmlTableElement) querySelectorAll.Last();
        return table;
    }

    internal static IHtmlFormElement GetLessonForm(IDocument doc)
    {
        var lessonDateBox = doc.GetElementById("LessonDate") as IHtmlInputElement;
        return lessonDateBox?.Form ?? throw new RegistryLessonFormMissingException();
    }

    internal static void UpdateForm(SendUpdatedFormParams p)
    {
        {
            var lessonDateBox = (IHtmlInputElement) p.Document.GetElementById("LessonDate")!;
            lessonDateBox.Value = p.Lesson.DateTime.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
            Debug.Assert(lessonDateBox.Value is not null and not "");
        }

        SelectLessonType();

        void SelectLessonType()
        {
            var lessonTypeBox = (IHtmlSelectElement) p.Document.GetElementById("LessonMode")!;
            var lessonType = p.Lesson.RegistryLessonType;
            var lessonName = GetLessonTypeName(lessonType);
            if (lessonName is null)
            {
                var noTypeCurrently = lessonTypeBox.Options.None(x => x.IsSelected);
                // Can't save unless something is selected.
                if (noTypeCurrently)
                {
                    const LessonType defaultType = LessonType.Lab;
                    lessonName = GetLessonTypeName(defaultType);
                }
                else
                {
                    return;
                }
            }

            foreach (var option in lessonTypeBox.Options)
            {
                if (option.Value.Equals(lessonName, StringComparison.Ordinal))
                {
                    option.IsSelected = true;
                    continue;
                }
                option.IsSelected = false;
            }
        }

        if (p.Lesson.Topic is { } topic)
        {
            var topicInput = (IHtmlTextAreaElement) p.Document.GetElementById("LessonTopic")!;
            topicInput.Value = topic;
        }
        if (p.Lesson.Attendance is { } attendance)
        {
            var table = FindAttendanceTable(p.Document);
            int firstIndex = 1;
            int htmlStudentCount = table.Rows.Length - firstIndex;
            if (attendance.Length != htmlStudentCount)
            {
                throw new RegistryFormAttendanceCountMismatchException(
                    attendanceCount: attendance.Length,
                    studentRowCount: htmlStudentCount);
            }
            var actualStudents = FindStudents(table);

            var headerRow = table.Rows[0];
            int attendanceColumnIndex = FindIndexOfAttendance();
            for (int i = 0; i < attendance.Length; i++)
            {
                var a = attendance[i];
                if (a == Attendance.None)
                {
                    continue;
                }

                var actual = actualStudents[i];

                if (p.ExpectedStudents is not null)
                {
                    var expected = p.ExpectedStudents[i];

                    bool AreStudentsEqual()
                    {
                        Name? ParseStudent(HtmlStudent s)
                        {
                            var studentParser = new SequenceReader(s.Name);
                            var parsedStudent = NameHelper.TryParseName(ref studentParser);
                            return parsedStudent;
                        }

                        var expectedName = ParseStudent(expected);
                        var actualName = ParseStudent(actual);
                        if (expectedName == actualName && expected.IsExpelled == actual.IsExpelled)
                        {
                            return true;
                        }

                        return false;
                    }

                    if (!AreStudentsEqual())
                    {
                        var expectedSnapshot = new RegistryFormStudent(expected.Name, expected.IsExpelled);
                        var actualSnapshot = new RegistryFormStudent(actual.Name, actual.IsExpelled);
                        throw new RegistryFormStudentMismatchException(
                            index: i,
                            expected: expectedSnapshot,
                            actual: actualSnapshot);
                    }
                }

                // Has been replaced with None so should have exited already
                Debug.Assert(!actual.IsExpelled);

                var row = table.Rows[i + firstIndex];
                var cell = row.Cells[attendanceColumnIndex];
                var input = (IHtmlInputElement) cell.QuerySelector("""input:not([type="hidden"])""")!;
                input.Value = a.ToStringValue();
            }

            int FindIndexOfAttendance()
            {
                for (int i = 0; i < headerRow.Cells.Length; i++)
                {
                    var cell = headerRow.Cells[i];
                    if (cell.TextContent == "frecvența/nota")
                    {
                        return i;
                    }
                }
                throw new RegistryFormAttendanceColumnMissingException();
            }
        }
    }

    internal static async Task SendForm(IDocument doc, CancellationToken cancellationToken = default)
    {
        var form = GetLessonForm(doc);
        cancellationToken.ThrowIfCancellationRequested();
        var ret = await form.SubmitAsync()
                .WaitAsync(cancellationToken)
            ?? throw new IOException("Registry returned no submission response.");
        var validationErrors = ret.QuerySelectorAll<IHtmlDivElement>(".validation-summary-errors")
            .SelectMany(x => x.Children)
            .SelectMany(x => x.Children)
            .Select(x => x.Text())
            .ToArray();
        if (validationErrors.Length != 0)
        {
            throw new RegistryFormValidationRejectedException(validationErrors);
        }
    }


    private static HtmlStudent ParseCellAsStudent(IHtmlTableCellElement x)
    {
        var t = x.ChildNodes
                .FirstOrDefault(a => a.NodeType == NodeType.Text
                    && a.TextContent.AsSpan()
                        .Trim().Length
                    > 0)
            ?? x.Children[0];
        var text = t.TextContent.AsSpan()
            .Trim();
        Debug.Assert(!text.EndsWith(" exmatr"));
        var i = x.QuerySelector("i.text-danger");
        bool isExtmatr = false;
        if (i != null)
        {
            isExtmatr = i.TextContent.AsSpan()
                .Trim()
                .SequenceEqual("exmatr");
        }
        return new HtmlStudent(text.ToString(), isExtmatr);
    }

    internal static HtmlStudent[] FindStudents(IHtmlTableElement table)
    {
        const int firstRow = 1;
        var ret = new HtmlStudent[table.Rows.Length - firstRow];
        for (int i = 0; i < ret.Length; i++)
        {
            var row = table.Rows[i + firstRow];
            ret[i] = ParseCellAsStudent(row.Cells[1]);
        }
        return ret;
    }

    // Intentionally duplicated, because the strings are actually different.
    internal static LessonType ParseLessonType(
        string s,
        IRegistryLessonParserErrorHandler errorHandler)
    {
        var parser = new SequenceReader(s);
        parser.SkipWhitespace();
        if (parser.IsEmpty)
        {
            return LessonType.Unspecified;
        }
        var bparser = parser.BufferedView();
        _ = bparser.SkipNotWhitespace();
        var lessonTypeSpan = parser.PeekSpanUntilPosition(bparser.Position);
        var lessonType = ParseLessonType(lessonTypeSpan);
        if (lessonType == LessonType.Custom)
        {
            errorHandler.CustomLessonType(lessonTypeSpan);
        }

        parser.MoveTo(bparser.Position);

        parser.SkipWhitespace();
        if (!parser.IsEmpty)
        {
            throw new RegistryLessonTypeNotParsedFullyException(s);
        }
        return lessonType;
    }

    private static LessonType ParseLessonType(ReadOnlySpan<char> str)
    {
        static bool Equal(
            ReadOnlySpan<char> str,
            string literal)
        {
            return str.Equals(
                literal.AsSpan(),
                StringComparison.Ordinal);
        }

        for (var i = 0; i < LessonTypeNames.Length; i++)
        {
            if (Equal(str, LessonTypeNames[i]))
            {
                return (LessonType) i;
            }
        }
        return LessonType.Custom;
    }

    internal static string? GetLessonTypeName(LessonType type)
    {
        var typeIndex = (int) type;
        if (LessonTypeNames.Length <= typeIndex)
        {
            return null;
        }
        return LessonTypeNames[typeIndex];
    }


    private static readonly ImmutableArray<string> LessonTypeNames = CreateLessonTypeNames();

    private static ImmutableArray<string> CreateLessonTypeNames()
    {
        // ReSharper disable once CollectionNeverUpdated.Local
        var ret = ImmutableArray.CreateBuilder<string>();
        ret.Capacity = 3;
        ret.Count = 3;

        Set(LessonType.Lab, "laborator");
        Set(LessonType.Curs, "curs");
        Set(LessonType.Seminar, "seminar");

        Debug.Assert(ret.All(x => x != null));

        return ret.ToImmutable();

        void Set(LessonType t, string value)
        {
            ret[(int) t] = value;
        }
    }
}

internal readonly struct SendUpdatedFormParams
{
    public required IDocument Document { get; init; }

    public required LessonInstance Lesson { get; init; }

    public required Schedule Schedule { get; init; }
    public required HtmlStudent[]? ExpectedStudents { get; init; }
}
