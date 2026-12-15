using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ScheduleLib.Builders;
using Anton.Utilities;
using Anton.Utilities.Parsing;
using ScheduleLib.Parsing.CourseName;
using ScheduleLib.Parsing.Lesson;

namespace ScheduleLib.Parsing.WordDoc;

internal readonly record struct SlowCourse(
    ParsedCourseName Name,
    CourseId CourseId);

internal readonly record struct ColumnCounts(SkippedHeaderColumnsInfo Skipped, int Good)
{
    public int SkippedSize => Skipped.Size;
    public int Total => Skipped.Size + Good;
}

internal readonly record struct GroupColumnWidthSpan(GroupId GroupId, int StartDxa, int EndDxa)
{
    /// <summary>
    /// Checks whether this header column's horizontal midpoint falls within the half-open
    /// cell span [<paramref name="cellStartDxa"/>, <paramref name="cellEndDxa"/>).
    /// </summary>
    public bool MidpointFallsWithin(int cellStartDxa, int cellEndDxa)
    {
        int doubledMidpoint = StartDxa + EndDxa;
        return cellStartDxa * 2 <= doubledMidpoint && doubledMidpoint < cellEndDxa * 2;
    }
}

internal struct TimeParsingState()
{
    public int TimeSlotOrdinal;
    public TimeSlot TimeSlot;
}

internal struct TableParsingState()
{
    public DayOfWeek? CurrentDay;
    public TimeParsingState? Time;
    public ColumnCounts? ColumnCounts;
    public SizedItemArray<GroupId> CurrentGroups = new();
    public List<GroupColumnWidthSpan>? HeaderGroupWidths;
    public bool UseHeaderWidthMapping;
    public int? Format = null;

    public readonly SizedItem<GroupId> GroupId(int colIndex)
    {
        int i = colIndex - ColumnCounts!.Value.SkippedSize;
        return CurrentGroups.FindBucket(i);
    }
}

public struct ParseWordParams
{
    public required ScheduleImportContext Context { get; init; }
    public required WordprocessingDocument Document { get; init; }
}

public static class WordScheduleParser
{
    private const int DayColumnIndex = 0;
    private const int TimeSlotColumnIndex = 1;
    private const int LeadingNonGroupColumnCount = 2;

    private sealed class CopyableRowEnumerator : IEnumerator<TableRow>
    {
        private List<TableRow>.Enumerator _enumerator;

        public CopyableRowEnumerator(List<TableRow>.Enumerator enumerator)
        {
            _enumerator = enumerator;
        }

        public List<TableRow>.Enumerator Copy() => _enumerator;

        public void Dispose() => _enumerator.Dispose();
        public bool MoveNext() => _enumerator.MoveNext();
        public TableRow Current => _enumerator.Current;
        object IEnumerator.Current => Current;
        public void Reset() => throw new NotSupportedException();
    }

    public static void ParseToSchedule(ParseWordParams p)
    {
        var doc = p.Document;
        var c = p.Context;

        if (doc.MainDocumentPart?.Document.Body is not { } bodyElement)
        {
            return;
        }

        // Multirow cell has <w:vMerge w:val="restart"/> on the first cell, and an empty <w:vMerge /> on the next cells
        // Multicolumn cell has <w:gridSpan w:val="2" /> where 2 indicates the column size
        // May be combined
        var tables = bodyElement.ChildElements
            .OfType<Table>();
        var state = new TableParsingState { };

        foreach (var table in tables)
        {
            var rows = table.ChildElements.OfType<TableRow>()
                .ToList();
            // NOTE: has to be copyable, but also pass-by-reference.
            using var rowEnumerator = new CopyableRowEnumerator(rows.GetEnumerator());
            if (!rowEnumerator.MoveNext())
            {
                break;
            }

            var headerParseResult = MaybeParseHeaderRow(
                c,
                ref state,
                rowEnumerator);
            switch (headerParseResult.Status)
            {
                case HeaderRowParseStatus.HeaderParsed:
                    {
                        state.Format = headerParseResult.Format;
                        state.UseHeaderWidthMapping = false;

                        // Table with no rows other than the header is allowed ig.
                        if (!rowEnumerator.MoveNext())
                        {
                            continue;
                        }
                        break;
                    }
                case HeaderRowParseStatus.NoHeaderParsed:
                    {
                        state.UseHeaderWidthMapping = false;
                        if (ShouldUseHeaderWidthMapping(rows, state.HeaderGroupWidths))
                        {
                            state.UseHeaderWidthMapping = true;
                            break;
                        }

                        if (!UpdateSizesByInspectingFutureCells())
                        {
                            throw new UnsupportedWordTableWidthLayoutException(state.ColumnCounts?.Total);
                        }
                        break;

                        bool UpdateSizesByInspectingFutureCells()
                        {
                            var rowEnumeratorCopy = rowEnumerator.Copy();
                            var newGroupsArr = new SizedItemArray<GroupId>();
                            while (true)
                            {
                                int skippedSize = 0;

                                foreach (var cell in IterateCellColumns(rowEnumeratorCopy.Current))
                                {
                                    switch (cell.ColumnType)
                                    {
                                        case ColumnType.Regular:
                                            {
                                                var size = cell.ColSpan;
                                                int pos = cell.ColumnSizeCounter - skippedSize;

                                                var result = newGroupsArr.ReplaceAt(
                                                    pos,
                                                    new SizedItem<GroupId>(GroupId.Invalid, size),
                                                    allowAddToEnd: true);
                                                Debug.Assert(result is ReplaceItemStatus.Spliced
                                                    or ReplaceItemStatus.FullyReplaced
                                                    or ReplaceItemStatus.PartlyReplaced
                                                    or ReplaceItemStatus.AddedAtEnd
                                                    or ReplaceItemStatus.ExistingItemTooSmall);
                                                break;
                                            }
                                        case ColumnType.TimeSlot:
                                        case ColumnType.DayOfWeek:
                                            {
                                                skippedSize += cell.ColSpan;
                                                break;
                                            }
                                    }
                                }

                                if (state.CurrentGroups.Count != newGroupsArr.Count)
                                {
                                    if (!rowEnumeratorCopy.MoveNext())
                                    {
                                        return false;
                                    }
                                    continue;
                                }

                                {
                                    var group = state.CurrentGroups.GetEnumerator();
                                    var newGroup = newGroupsArr.EnumerateWithPosition()
                                        .GetEnumerator();
                                    while (true)
                                    {
                                        bool g = group.MoveNext();
                                        bool ng = newGroup.MoveNext();
                                        Debug.Assert(g == ng);
                                        if (!g)
                                        {
                                            break;
                                        }

                                        newGroupsArr.ReplaceItem(
                                            newGroup.Current.Position,
                                            group.Current.Item);
                                    }
                                }

                                state.ColumnCounts = new(
                                    Skipped: new SkippedHeaderColumnsInfo(Count: 2, Size: skippedSize),
                                    Good: newGroupsArr.TotalSize);
                                state.CurrentGroups = newGroupsArr;
                                return true;
                            }
                        }
                    }
                // The master doc has a table used for alignment
                // with general info before the main table.
                // We ignore it.
                case HeaderRowParseStatus.SkipTable:
                    {
                        continue;
                    }
            }

            while (true)
            {
                ParseRegularRow();

                if (!rowEnumerator.MoveNext())
                {
                    break;
                }
            }
            continue;

            static IEnumerable<ColumnCell> IterateCellColumns(TableRow row)
            {
                int columnIndex = 0;
                int columnSizeCounter = 0;
                int regularStartDxa = 0;
                foreach (var cell in row.Cells())
                {
                    var props = cell.TableCellProperties;
                    var colSpan = props?.GridSpan?.Val ?? 1;

                    ColumnType colType;
                    switch (columnIndex)
                    {
                        case DayColumnIndex:
                            {
                                colType = ColumnType.DayOfWeek;
                                break;
                            }
                        case TimeSlotColumnIndex:
                            {
                                colType = ColumnType.TimeSlot;
                                break;
                            }
                        default:
                            {
                                colType = ColumnType.Regular;
                                break;
                            }
                    }

                    int widthDxa = 0;
                    int cellStartDxa = regularStartDxa;
                    if (colType == ColumnType.Regular)
                    {
                        if (TryGetCellWidthDxa(cell, out var parsedWidthDxa))
                        {
                            widthDxa = parsedWidthDxa;
                            regularStartDxa += widthDxa;
                        }
                    }

                    yield return new ColumnCell(
                        ColumnType: colType,
                        ColumnSizeCounter: columnSizeCounter,
                        ColSpan: colSpan,
                        StartDxa: cellStartDxa,
                        WidthDxa: widthDxa,
                        Cell: cell);

                    switch (colType)
                    {
                        case ColumnType.TimeSlot:
                        case ColumnType.DayOfWeek:
                            {
                                columnIndex += 1;
                                break;
                            }
                        default:
                            {
                                columnIndex += colSpan;
                                break;
                            }
                    }
                    columnSizeCounter += colSpan;
                }
            }

            void ParseRegularRow()
            {
                foreach (var cell in IterateCellColumns(rowEnumerator.Current))
                {
                    switch (cell.ColumnType)
                    {
                        case ColumnType.DayOfWeek:
                            {
                                var newDay = DayOfWeekCol(state.CurrentDay);
                                if (newDay != state.CurrentDay)
                                {
                                    state.CurrentDay = newDay;
                                    state.Time = null;
                                }
                                break;
                            }
                        case ColumnType.TimeSlot:
                            {
                                state.Time = TimeSlotCol(state.Time);
                                break;
                            }
                        case ColumnType.Regular:
                            {
                                NormalCol(cell);
                                break;
                            }
                        default:
                            {
                                throw Unreachable();
                            }
                    }

                    if (!state.UseHeaderWidthMapping)
                    {
                        int countLeft = state.ColumnCounts!.Value.Total - cell.ColumnSizeCounter;
                        if (countLeft < cell.ColSpan)
                        {
                            throw new WordTableColumnCountOverflowException(
                                remainingColumns: countLeft,
                                cellColSpan: cell.ColSpan);
                        }
                    }

                    continue;

                    DayOfWeek DayOfWeekCol(DayOfWeek? currentDay)
                    {
                        if (cell.Cell.TableCellProperties?.VerticalMerge is not { } mergeStart)
                        {
                            throw new MissingDayVerticalMergeException(cell.Cell.InnerText);
                        }

                        if (mergeStart.Val is not { } mergeStartVal
                            || mergeStartVal == MergedCellValues.Continue)
                        {
                            if (currentDay is { } v)
                            {
                                return v;
                            }
                            throw new MissingMergedCellBaselineException(MergedCellBaselineColumn.DayOfWeek);
                        }

                        if (mergeStart.Val != MergedCellValues.Restart)
                        {
                            throw new UnsupportedMergeCellCommandException(mergeStart.Val);
                        }

                        if (cell.Cell.InnerText is not { } dayNameText)
                        {
                            throw new MissingScheduleDayNameException();
                        }

                        if (c.DayNameParser.Map(dayNameText) is not { } day)
                        {
                            throw new InvalidScheduleDayNameException(dayNameText);
                        }

                        return day;
                    }

                    TimeParsingState TimeSlotCol(TimeParsingState? currentTime)
                    {
                        {
                            if (cell.Cell.TableCellProperties?.VerticalMerge is { } mergeStart)
                            {
                                if (mergeStart.Val is not { } mergeStartVal
                                    || mergeStartVal == MergedCellValues.Continue)
                                {
                                    if (currentTime is not { } v)
                                    {
                                        throw new MissingMergedCellBaselineException(MergedCellBaselineColumn.TimeSlot);
                                    }
                                    return v;
                                }

                                if (mergeStart.Val != MergedCellValues.Restart)
                                {
                                    throw new UnsupportedMergeCellCommandException(mergeStart.Val);
                                }
                            }
                        }

                        // I
                        // 8:00-9:30

                        // May be two paragraphs, may be one
                        {
                            using var paragraphs = cell.Cell.ChildElements.OfType<Paragraph>()
                                .GetEnumerator();
                            if (!paragraphs.MoveNext())
                            {
                                throw new EmptyTimeSlotCellException(cell.Cell.InnerText);
                            }
                        }

                        var timeSlotCellText = cell.Cell.InnerText;
                        var parser = new SequenceReader(timeSlotCellText);

                        int newTimeSlotOrdinal;
                        {
                            var maybeNum = parser.ReadRoman();
                            if (maybeNum.Status != ReadRomanStatus.Ok)
                            {
                                throw new InvalidTimeSlotRomanNumeralException(timeSlotCellText);
                            }
                            int currentOrdinal = currentTime?.TimeSlotOrdinal ?? 0;
                            int num = maybeNum.Number;
                            if (num != currentOrdinal + 1)
                            {
                                throw new OutOfOrderTimeSlotOrdinalException(
                                    expectedOrdinal: currentOrdinal + 1,
                                    actualOrdinal: num);
                            }

                            newTimeSlotOrdinal = num;
                        }

                        if (parser.SkipWhitespace().EndOfInput)
                        {
                            throw InvalidScheduleDocumentException.ForMissingTimeAfterSlot();
                        }

                        var parsedTime = parser.ParseTimeInterval();

                        {
                            var timeStarts = c.TimeConfig.TimeSlotStarts;
                            int timeSlotIndex = NextTimeSlotIndex();
                            if (timeStarts[timeSlotIndex] != parsedTime.Start)
                            {
                                throw new NonConsecutiveTimeSlotException(
                                    expectedStart: timeStarts[timeSlotIndex],
                                    actualStart: parsedTime.Start);
                            }

                            var expectedEndTime = parsedTime.Start.Add(c.TimeConfig.LessonDuration);
                            if (expectedEndTime != parsedTime.End)
                            {
                                throw new UnequalScheduleLessonDurationException(c.TimeConfig.LessonDuration);
                            }

                            return new()
                            {
                                TimeSlot = new(timeSlotIndex),
                                TimeSlotOrdinal = newTimeSlotOrdinal,
                            };
                        }

                        int NextTimeSlotIndex()
                        {
                            if (currentTime is { } x)
                            {
                                return x.TimeSlot.Index + 1;
                            }

                            int ret = c.FindTimeSlotIndex(parsedTime.Start);
                            return ret;
                        }
                    }

                    void NormalCol(ColumnCell regularCell)
                    {
                        if (!ShouldAdd())
                        {
                            return;
                        }

                        var l = Lines();
                        try
                        {
                            var lessons = c.ParseLessons(l);

                            foreach (var lesson in lessons)
                            {
                                c.AddOrMergeLesson(
                                    in state,
                                    in lesson,
                                    regularCell);
                            }
                        }
                        catch (WrongFormatException e)
                        {
                            // ReSharper disable once PossibleMultipleEnumeration
                            var syntax = string.Join('\n', l);
                            throw new UnsupportedLessonSyntaxException(syntax, e);
                        }

                        return;

                        bool ShouldAdd()
                        {
                            if (cell.Cell.TableCellProperties?.VerticalMerge is not { } merge)
                            {
                                return true;
                            }

                            if (merge.Val is { } val
                                && val == MergedCellValues.Restart)
                            {
                                return true;
                            }

                            return false;
                        }

                        IEnumerable<ReadOnlyMemory<char>> Lines()
                        {
                            var copy = cell.Cell.CloneNode(deep: true);
                            RemoveHyperlinks(copy);

                            foreach (var para in copy.ChildElements.OfType<Paragraph>())
                            {
                                yield return para.InnerText.AsMemory();
                            }
                            yield break;

                            void RemoveHyperlinks(OpenXmlElement el)
                            {
                                el.RemoveAllChildren<Hyperlink>();
                                foreach (var child in el.ChildElements)
                                {
                                    RemoveHyperlinks(child);
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    [DoesNotReturn]
    private static void TimeSlotError()
    {
        throw new MissingTimeRangeInTimeSlotException();
    }

    private static void AddOrMergeLesson(
        this ScheduleImportContext c,
        in TableParsingState state,
        in ParsedLesson lesson,
        ColumnCell cell)
    {
        var groups = new List<GroupId>();
        if (state.UseHeaderWidthMapping)
        {
            int cellEndDxa = cell.StartDxa + cell.WidthDxa;
            foreach (var groupSpan in state.HeaderGroupWidths!)
            {
                if (groupSpan.MidpointFallsWithin(cellStartDxa: cell.StartDxa, cellEndDxa: cellEndDxa))
                {
                    groups.Add(groupSpan.GroupId);
                }
            }

            if (groups.Count == 0)
            {
                throw new WordTableCellWidthUnmappedException(
                    cellStartDxa: cell.StartDxa,
                    cellWidthDxa: cell.WidthDxa);
            }
        }
        else
        {
            int i = 0;
            while (i < cell.ColSpan)
            {
                var groupBucket = state.GroupId(i + cell.ColumnSizeCounter);
                i += groupBucket.Size;
                groups.Add(groupBucket.Item);
            }
        }
        var scheduleImportContext = c;
        ImportedLessonInput input = new(
            lesson,
            state.CurrentDay!.Value,
            state.Time!.Value.TimeSlot,
            groups);
        scheduleImportContext.AddOrMergeLesson(input);
    }

    private static bool TryGetCellWidthDxa(TableCell cell, out int widthDxa)
    {
        widthDxa = 0;
        if (cell.TableCellProperties?.TableCellWidth is not { Width.Value: { } widthText } width)
        {
            return false;
        }

        if (width.Type is not null && width.Type.Value != TableWidthUnitValues.Dxa)
        {
            return false;
        }

        if (!int.TryParse(widthText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return false;
        }

        if (parsed <= 0)
        {
            return false;
        }

        widthDxa = parsed;
        return true;
    }

    private static bool ShouldUseHeaderWidthMapping(
        List<TableRow> rows,
        List<GroupColumnWidthSpan>? headerGroupWidths)
    {
        if (headerGroupWidths is null || headerGroupWidths.Count == 0)
        {
            return false;
        }

        bool hasWiderThanGridSpanCell = false;
        foreach (var row in rows)
        {
            int regularStartDxa = 0;
            int columnIndex = 0;
            foreach (var cell in row.Cells())
            {
                int colSpan = cell.TableCellProperties?.GridSpan?.Val ?? 1;
                if (columnIndex < LeadingNonGroupColumnCount)
                {
                    columnIndex += 1;
                    continue;
                }

                if (!TryGetCellWidthDxa(cell, out int widthDxa))
                {
                    return false;
                }

                int cellEndDxa = regularStartDxa + widthDxa;
                int matchedCount = 0;
                foreach (var groupSpan in headerGroupWidths)
                {
                    if (groupSpan.MidpointFallsWithin(cellStartDxa: regularStartDxa, cellEndDxa: cellEndDxa))
                    {
                        matchedCount += 1;
                    }
                }

                if (matchedCount > colSpan)
                {
                    hasWiderThanGridSpanCell = true;
                }
                else if (matchedCount == 0)
                {
                    if (!string.IsNullOrWhiteSpace(cell.InnerText))
                    {
                        return false;
                    }
                }

                regularStartDxa = cellEndDxa;
                columnIndex += colSpan;
            }
        }

        return hasWiderThanGridSpanCell;
    }

    private static IEnumerable<TableCell> Cells(this TableRow row)
    {
        return row.ChildElements.OfType<TableCell>();
    }

    private static HeaderRowParseResult MaybeParseHeaderRow(
        ScheduleImportContext c,
        ref TableParsingState state,
        IEnumerator<TableRow> rowEnumerator)
    {
        IEnumerator<TableCell>? cellEnumerator = null;
        try
        {
            cellEnumerator = rowEnumerator.Current.Cells()
                .GetEnumerator();
            if (!cellEnumerator.MoveNext())
            {
                throw new EmptyWordScheduleTableException();
            }

            // empties    group names
            var skippedInfo = TryFirstFormat();
            int format = 0;
            if (skippedInfo.IsNotMatch)
            {
                // sem    date range, year
                // ---  group names
                skippedInfo = TrySecondFormat();
                format = 1;
            }

            if (skippedInfo.IsNotMatch)
            {
                if (state.ColumnCounts is null)
                {
                    return new(HeaderRowParseStatus.SkipTable, format);
                }
                return new(HeaderRowParseStatus.NoHeaderParsed, format);
            }

            // Currently the enumerator is at the group names (already primed with MoveNext).
            {
                state.CurrentGroups.Clear();
                var headerWidths = new List<GroupColumnWidthSpan>();
                int groupCount = AddGroups(state.CurrentGroups, headerWidths);
                state.HeaderGroupWidths = headerWidths.Count == state.CurrentGroups.Count ? headerWidths : null;
                state.ColumnCounts = new(skippedInfo, groupCount);
                return new(HeaderRowParseStatus.HeaderParsed, format);
            }
        }
        finally
        {
            cellEnumerator?.Dispose();
        }

        SkippedHeaderColumnsInfo TryFirstFormat()
        {
            var skippedInfo = TrySkipEmpties();
            if (skippedInfo.Count == 0)
            {
                return skippedInfo;
            }
            if (skippedInfo.Count != LeadingNonGroupColumnCount)
            {
                throw new UnexpectedEmptyHeaderColumnCountException(LeadingNonGroupColumnCount);
            }
            return skippedInfo;
        }

        void MoveToNextCellForGroupRow()
        {
            if (!cellEnumerator.MoveNext())
            {
                throw new MissingWordHeaderGroupColumnsException();
            }
        }

        SkippedHeaderColumnsInfo TrySkipEmpties()
        {
            int skippedCount = 0;
            int skippedSize = 0;
            while (true)
            {
                var cell = cellEnumerator.Current;
                // TODO: Try HasChildren
                var text = cell.InnerText;
                if (text != "")
                {
                    break;
                }
                skippedCount++;

                int size = cell.GetWidth();
                skippedSize += size;
                MoveToNextCellForGroupRow();
            }
            return new(Count: skippedCount, Size: skippedSize);
        }

        SkippedHeaderColumnsInfo TrySecondFormat()
        {
            var skippedWidth = TrySecondFormatUpperLeftMostHeader();
            if (skippedWidth == 0)
            {
                return SkippedHeaderColumnsInfo.NotMatch();
            }

            // Now make sure we skip the same size on the next row.
            rowEnumerator.MoveNext();
            cellEnumerator.Dispose();
            cellEnumerator = rowEnumerator.Current.Cells()
                .GetEnumerator();

            if (!cellEnumerator.MoveNext())
            {
                throw new MissingSecondHeaderRowException();
            }

            var width = cellEnumerator.Current.GetWidth();
            if (width != skippedWidth)
            {
                throw new MismatchedHeaderColumnWidthException(
                    expectedWidth: skippedWidth,
                    actualWidth: width);
            }

            MoveToNextCellForGroupRow();

            return new(Count: 1, Size: skippedWidth);
        }

        int TrySecondFormatUpperLeftMostHeader()
        {
            var cell = cellEnumerator.Current;
            using var paragraphs = cell
                .ChildElements
                .OfType<Paragraph>()
                .GetEnumerator();
            if (!paragraphs.MoveNext())
            {
                return 0;
            }
            if (ParseSem() is not { } semNumber)
            {
                return 0;
            }
            if (!paragraphs.MoveNext())
            {
                throw new MissingSecondFormatDateIntervalException(semNumber);
            }

            {
                var parser = new SequenceReader(paragraphs.Current.InnerText);
                var interval = parser.ParseDateInterval("dd.MM.yy");

                // Ignored for now.
                _ = semNumber;
                _ = interval;
            }

            // Could make sure the next one is the year?
            // The rest of this row is ignored.
            return cell.GetWidth();

            int? ParseSem()
            {
                var semPara = paragraphs.Current.InnerText;
                var parser = new SequenceReader(semPara);
                parser.SkipWhitespace();
                if (!parser.ConsumeExactString("Sem."))
                {
                    return null;
                }

                parser.SkipWhitespace();
                var res = parser.ReadRoman();
                if (res.Status != ReadRomanStatus.Ok)
                {
                    throw InvalidScheduleDocumentException.ForSemesterWithoutRoman();
                }

                if (!parser.IsEmpty)
                {
                    throw InvalidScheduleDocumentException.ForTrailingAfterSemesterRoman();
                }

                return res.Number;
            }
        }

        int AddGroups(SizedItemArray<GroupId> outputGroups, List<GroupColumnWidthSpan> outputWidths)
        {
            int startDxa = 0;
            bool allWidthsValid = true;
            while (true)
            {
                var cell = cellEnumerator.Current;
                var groupName = cell.InnerText;
                var group = c.Schedule.Group(groupName);
                var colSpan = cell.GetWidth();

                outputGroups.Add(new SizedItem<GroupId>(group, colSpan));
                if (allWidthsValid)
                {
                    if (TryGetCellWidthDxa(cell, out int widthDxa))
                    {
                        int endDxa = startDxa + widthDxa;
                        outputWidths.Add(new GroupColumnWidthSpan(group, StartDxa: startDxa, EndDxa: endDxa));
                        startDxa = endDxa;
                    }
                    else
                    {
                        allWidthsValid = false;
                    }
                }

                if (!cellEnumerator.MoveNext())
                {
                    if (!allWidthsValid)
                    {
                        outputWidths.Clear();
                    }
                    return outputGroups.TotalSize;
                }
            }
        }
    }

    private enum HeaderRowParseStatus
    {
        HeaderParsed,
        NoHeaderParsed,
        SkipTable,
    }

    private readonly record struct HeaderRowParseResult(HeaderRowParseStatus Status, int Format);
}

public static class WordprocessingHelper
{
    public static int GetWidth(this TableCell cell)
    {
        return cell.TableCellProperties?.GridSpan?.Val ?? 1;
    }

    public static IEnumerable<TableCellWithPosition> WithPosition(this IEnumerable<TableCell> e)
    {
        var pos = 0;
        foreach (var x in e)
        {
            yield return new(x, pos);
            pos += x.GetWidth();
        }
    }
}

public readonly record struct TableCellWithPosition(TableCell Cell, int Position);

internal readonly record struct SkippedHeaderColumnsInfo(int Count, int Size)
{
    public static SkippedHeaderColumnsInfo NotMatch() => default;
    public bool IsNotMatch => Count == 0;
}

internal enum ColumnType
{
    DayOfWeek,
    TimeSlot,
    Regular,
}

internal readonly record struct ColumnCell(
    ColumnType ColumnType,
    int ColumnSizeCounter,
    int ColSpan,
    int StartDxa,
    int WidthDxa,
    TableCell Cell);
