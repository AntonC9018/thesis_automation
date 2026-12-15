using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Anton.Utilities;
using ScheduleLib.Parsing;
using Anton.Utilities.Parsing;

namespace ScheduleLib.Builders;

public partial class ScheduleBuilder
{
    public ListBuilder<TeacherBuilderModel> Teachers = new();
}

public sealed class TeacherIdList : List<int>
{
    public new void Add(int id)
    {
        Debug.Assert(!Contains(id));
        base.Add(id);
    }
}

public readonly struct TeachersByLastName()
{
    private readonly Dictionary<NameParts<string?>, TeacherIdList> _dict =
        new(IgnoreDiacriticsAndCase_Name_Comparer.Instance);

    // TODO:
    // Restore span overloads.
    // The problem is that generic NameParts<T> where T : allows ref struct is impossible.
    public TeacherIdList? Get(LastName lastName)
    {
        _dict.TryGetValue(lastName, out var ret);
        return ret;
    }

    public TeacherIdList AddOrGet(LastName lastName)
    {
        return _dict.GetOrAdd(lastName, _ => new());
    }

    public void Clear() => _dict.Clear();
}

public static class TeacherLookupHelper
{
    public static int FindIndexOfBestBuilderMatch(
        IReadOnlyList<TeacherBuilderModel> teachers,
        ReadOnlySpan<int> ids,
        NameParts<Word> name)
    {
        return FindIndexOfBestMatch(new BuilderTeachers(teachers), ids, name);
    }

    public static int FindIndexOfBestMatch(
        ImmutableArray<Teacher> teachers,
        ReadOnlySpan<int> ids,
        NameParts<Word> name)
    {
        return FindIndexOfBestMatch(new BuiltTeachers(teachers), ids, name);
    }

    private interface ITeacherFirstNames
    {
        NameParts<OptionalNamePart> FirstNameOf(int id);
    }

    private readonly struct BuilderTeachers(IReadOnlyList<TeacherBuilderModel> teachers) : ITeacherFirstNames
    {
        public NameParts<OptionalNamePart> FirstNameOf(int id) => teachers[id].Name.FirstName;
    }

    private readonly struct BuiltTeachers(ImmutableArray<Teacher> teachers) : ITeacherFirstNames
    {
        public NameParts<OptionalNamePart> FirstNameOf(int id) => teachers[id].PersonName.FirstName;
    }

    private enum FirstNameComparison
    {
        AllFull,
        AllAsShort,
        EitherFullOrShort,
        MatchFullAgainstShort,
        Count,
    }

    private static int FindIndexOfBestMatch<TTeachers>(
        TTeachers teachers,
        ReadOnlySpan<int> ids,
        NameParts<Word> name)
        where TTeachers : ITeacherFirstNames
    {
        Debug.Assert(name[0].Value.Length > 0);
        Debug.Assert(name.All(w => w.Value != null));
        bool onlyContainsFullNames = name.All(x => x == Word.Empty || x.LooksFull);

        for (FirstNameComparison i = 0; i < FirstNameComparison.Count; i++)
        {
            if (!ShouldCheckThisStep())
            {
                continue;
            }

            for (int teacherIndex = 0; teacherIndex < ids.Length; teacherIndex++)
            {
                int id = ids[teacherIndex];
                var teacherFirstName = teachers.FirstNameOf(id);
                if (CheckEquality(teacherFirstName))
                {
                    return teacherIndex;
                }
            }
            continue;

            bool ShouldCheckThisStep()
            {
                switch (i)
                {
                    case FirstNameComparison.AllFull:
                        {
                            return onlyContainsFullNames;
                        }
                    case FirstNameComparison.AllAsShort:
                        {
                            return true;
                        }
                    case FirstNameComparison.EitherFullOrShort:
                        {
                            if (!onlyContainsFullNames)
                            {
                                return true;
                            }

                            return false;
                        }
                    case FirstNameComparison.MatchFullAgainstShort:
                        {
                            return onlyContainsFullNames;
                        }
                    default:
                        {
                            throw Unreachable();
                        }
                }
            }

            bool CheckEquality(NameParts<OptionalNamePart> teacherName)
            {
                var nonEmptyCount = name.Count(x => x != Word.Empty);

                {
                    var teacherCount = teacherName.Count(x => !x.IsNull);
                    if (teacherCount != nonEmptyCount)
                    {
                        return false;
                    }
                }

                switch (i)
                {
                    case FirstNameComparison.AllFull:
                        {
                            var fullNameCount = teacherName.Count(x => x.Full != null);
                            if (fullNameCount != nonEmptyCount)
                            {
                                return false;
                            }

                            static bool FullPartsMatch(OptionalNamePart existingPart, Word newPart)
                            {
                                if (existingPart.Full is not { } full)
                                {
                                    return true;
                                }

                                if (IgnoreDiacriticsAndCaseComparer.Instance.Equals(x: full, y: newPart.Value))
                                {
                                    return true;
                                }

                                return false;
                            }

                            if (teacherName.EachEquals(name, FullPartsMatch))
                            {
                                return true;
                            }

                            return false;
                        }
                    case FirstNameComparison.AllAsShort:
                        {
                            var shortCount = teacherName.Count(x => x.Short != null);
                            if (shortCount != nonEmptyCount)
                            {
                                return false;
                            }

                            return teacherName.EachEquals(
                                name,
                                (existingPart, newPart) =>
                                {
                                    if (existingPart.Short is not { } teacherShort)
                                    {
                                        return true;
                                    }
                                    return IgnoreDiacriticsAndCaseComparer.Instance.Equals(
                                        // Ignore the separators as well
                                        x: newPart.Span.Shortened.Value,
                                        y: new WordSpan(teacherShort).Shortened.Value);
                                });
                        }
                    case FirstNameComparison.EitherFullOrShort:
                        {
                            if (FullOrShort(teacherName, name))
                            {
                                return true;
                            }

                            return false;
                        }
                    case FirstNameComparison.MatchFullAgainstShort:
                        {
                            static bool FullPartMatchesExisting(OptionalNamePart existingPart, Word newPart)
                            {
                                if (existingPart.IsNull)
                                {
                                    return true;
                                }

                                Debug.Assert(newPart.Span.LooksFull, "The new name part must be a full name.");

                                var newFull = newPart.Span.Value;
                                if (existingPart.Full is { } full)
                                {
                                    if (IgnoreDiacriticsAndCaseComparer.Instance.Equals(newFull, full))
                                    {
                                        return true;
                                    }

                                    return false;
                                }
                                if (existingPart.Short is { } shortName)
                                {
                                    if (IgnoreDiacriticsAndCaseComparer.Instance.StartsWith(
                                            x: newFull,
                                            y: new Word(shortName).Span.Shortened.Value))
                                    {
                                        return true;
                                    }

                                    return false;
                                }
                                throw Unreachable();
                            }

                            if (teacherName.EachEquals(name, FullPartMatchesExisting))
                            {
                                return true;
                            }

                            return false;
                        }
                    default:
                        {
                            throw Unreachable();
                        }
                }

                static bool FullOrShort(
                    NameParts<OptionalNamePart> a,
                    NameParts<Word> b)
                {
                    return a.EachEquals(
                        b,
                        (apart, bpart) =>
                        {
                            if (apart.IsNull)
                            {
                                return true;
                            }

                            if (apart.Full is { } full)
                            {
                                bool matches = false;
                                if (apart.Short is null)
                                {
                                    matches = IgnoreDiacriticsAndCaseComparer.Instance.StartsWith(
                                        x: full,
                                        y: bpart.Span.Shortened.Value);
                                }
                                else if (bpart.LooksFull)
                                {
                                    matches = IgnoreDiacriticsAndCaseComparer.Instance.Equals(
                                        x: full,
                                        y: bpart.Value);
                                }
                                if (matches)
                                {
                                    return true;
                                }
                            }
                            if (apart.Short is { } teacherShort)
                            {
                                // Ignore the separators as well
                                var longer = new WordSpan(teacherShort).Shortened.Value;
                                var shorter = bpart.Span.Shortened.Value;
                                if (longer.Length < shorter.Length)
                                {
                                    var t = longer;
                                    longer = shorter;
                                    shorter = t;
                                }

                                if (IgnoreDiacriticsAndCaseComparer.Instance.StartsWith(x: longer, y: shorter))
                                {
                                    return true;
                                }
                            }
                            return false;
                        });
                }
            }
        }

        return -1;
    }
}

public sealed class TeacherBuilderModel
{
    public NameModel Name;
    public ContactsModel Contacts;

    public record struct NameModel
    {
        // Includes the . at the end
        public NameParts<OptionalNamePart> FirstName;
        public LastName LastName;

        public NameFields AsNameFields()
        {
            var nameFields = new NameFields
            {
                FirstName = FirstName.Map(x => x.Longer),
                LastName = LastName,
            };
            return nameFields;
        }
    }

    public record struct ContactsModel
    {
        public string? PersonalEmail;
        public string? CorporateEmail;
        public string? PhoneNumber;

        public readonly PersonContacts ToPersonContacts()
        {
            return new(
                personalEmail: PersonalEmail,
                corporateEmail: CorporateEmail,
                phoneNumber: PhoneNumber);
        }
    }
}

public static class TeacherBuilderHelper
{
    public static TeacherBuilder Teacher(this ScheduleBuilder s, TeacherBuilderModel.NameModel name)
    {
        _ = s.Remappings.RemapTeacherName(ref name);

        Debug.Assert(name.FirstName.All(x =>
        {
            if (!(x.Longer is { } l))
            {
                return true;
            }

            if (l.Length > 0)
            {
                return true;
            }

            return false;
        }));

        var list = Lookup1();
        if (FindId(list) is { } id)
        {
            var b = new TeacherBuilder
            {
                Id = new(id),
                Schedule = s,
            };
            b.FirstName(name.FirstName);

            return b;
        }

        {
            var ret = s.Teachers.New();
            ret.Value = new();
            var builder = new TeacherBuilder
            {
                Id = new(ret.Id),
                Schedule = s,
            };
            builder.FullName(name, updateLookup: false);

            list?.Add(ret.Id);

            return builder;
        }

        int? FindId(TeacherIdList? lookup)
        {
            if (lookup is null)
            {
                return null;
            }
            var longer = name.FirstName.Longer()
                .Map(x => new Word(x ?? ""));
            if (longer.All(x => x == Word.Empty))
            {
                if (lookup.Count == 0)
                {
                    return null;
                }

                return lookup[0];
            }
            int i = TeacherLookupHelper.FindIndexOfBestBuilderMatch(
                s.Teachers.List,
                CollectionsMarshal.AsSpan(lookup),
                longer);
            if (i == -1)
            {
                return null;
            }

            int ret = lookup[i];
            return ret;
        }

        TeacherIdList? Lookup1()
        {
            if (s.LookupModule is not { } lookupModule)
            {
                return null;
            }

            var ret = lookupModule.TeachersByLastName.AddOrGet(name.LastName!);
            return ret;
        }
    }

    public static TeacherBuilder Teacher(this ScheduleBuilder s, string fullName)
    {
        var name = TeacherNameHelper.ParseName(fullName);
        var ret = s.Teacher(name);
        return ret;
    }

    internal static void ValidateTeachers(ScheduleBuilder s)
    {
        foreach (ref var teacher in CollectionsMarshal.AsSpan(s.Teachers.List))
        {
            if (teacher.Name.LastName.IsNull)
            {
                throw UninitializedScheduleModelException.ForTeacherLastNameNotInitialized();
            }
        }
    }
}

public readonly struct TeacherBuilder
{
    public required ScheduleBuilder Schedule { get; init; }
    public required TeacherId Id { get; init; }
    public ref TeacherBuilderModel Model => ref Schedule.Teachers.Ref(Id.Id);
    public static implicit operator TeacherId(TeacherBuilder r) => r.Id;

    public void FullName(string fullName, bool updateLookup = true)
    {
        var name = TeacherNameHelper.ParseName(fullName);
        FullName(name, updateLookup: updateLookup);
    }

    public void FullName(TeacherBuilderModel.NameModel name, bool updateLookup = true)
    {
        var newName = name.FirstName;
        newName.Update(
            Model.Name.FirstName,
            (a, b) => new()
            {
                Full = a.Full ?? b.Full,
                Short = a.Short ?? b.Short,
            });
        TeacherNameHelper.MaybeValidateInitialsCompatibility(newName);
        Model.Name.FirstName = newName;

        InternalLastName(name.LastName, updateLookup: updateLookup);
    }

    public void ShortFirstName(NameParts<Word> initials)
    {
        Debug.Assert(initials.Any(x => x != Word.Empty));

        var firstName = Model.Name.FirstName;
        firstName.Update(
            initials,
            (f, i) => new()
            {
                Full = f.Full,
                Short = i != Word.Empty ? i.Value : f.Short,
            });

        TeacherNameHelper.MaybeValidateInitialsCompatibility(firstName);
        Model.Name.FirstName = firstName;
    }

    public void FirstName(NameParts<OptionalNamePart> newName)
    {
        var firstName = Model.Name.FirstName;
        firstName.Update(
            newName,
            (old, new_) =>
            {
                var full = new_.Full ?? old.Full;
                var short_ = new_.Short ?? old.Short;

                if (full is not null)
                {
                    Debug.Assert(new WordSpan(full).LooksFull);
                }

                return new()
                {
                    Full = full,
                    Short = short_,
                };
            });

        TeacherNameHelper.MaybeValidateInitialsCompatibility(firstName);
        Model.Name.FirstName = firstName;
    }

    public void LastName(LastName lastName, bool updateLookup = true)
    {
        var prev = Model.Name;
        prev.LastName = lastName;
        FullName(prev, updateLookup);
    }

    private void InternalLastName(LastName lastName, bool updateLookup = true)
    {
        var prevLastName = Model.Name.LastName;
        Model.Name.LastName = lastName;

        if (!updateLookup)
        {
            return;
        }

        if (IgnoreDiacriticsAndCase_Name_Comparer.Instance.Equals(x: prevLastName, y: lastName))
        {
            return;
        }

        if (Schedule.LookupModule is not { } lookup)
        {
            return;
        }

        if (prevLastName != default)
        {
            var people = lookup.TeachersByLastName.Get(prevLastName);
            Debug.Assert(people != null);
            bool removed = people.Remove(Id.Id);
            Debug.Assert(removed);
        }

        {
            var people = lookup.TeachersByLastName.AddOrGet(lastName);
            people.Add(Id.Id);
        }
    }

    public void Contacts(TeacherBuilderModel.ContactsModel contacts)
    {
        Model.Contacts = contacts;
    }
}

public static class TeacherNameHelper
{
    public static TeacherBuilderModel.NameModel ParseName(string fullName)
    {
        var parser = new SequenceReader(fullName);
        var name = ParseName(ref parser);
        if (!parser.IsEmpty)
        {
            throw new ArgumentException(
                message: "The full name must contain a correct name syntax.",
                paramName: nameof(fullName));
        }
        if (name.LastName == default)
        {
            throw new ArgumentException(message: "Last name must be provided.", paramName: nameof(fullName));
        }
        return name;
    }

    /// <summary>
    /// The forms allowed:
    /// F. Last
    /// F.Last
    /// First Last
    /// Last
    /// F.-N. Last
    /// F.-Name Last
    /// First-Name Last
    /// First-N. Last
    /// First Last-Name
    /// F.-N. Last-Name
    /// etc.
    /// </summary>
    public static TeacherBuilderModel.NameModel ParseName(ref SequenceReader reader)
    {
        static ReadOnlySpan<char> Separators()
        {
            return
            [
                WordHelper.ShortenedWordCharacter,
                ' ',
                NameConstants.DoubleNameSeparatorChar,
            ];
        }

        var ret = new TeacherBuilderModel.NameModel();
        var nameA = ReadName(ref reader);
        // ( is for the maiden name syntax.
        // Not mentioned or used, but it is allowed.
        if (nameA.All(x => x.IsNull))
        {
            return ret;
        }
        // If only a single name has been given, it's the last name.
        if (reader.IsEmpty)
        {
            ret.LastName = new(MakeSureWithoutShortName(nameA));
            return ret;
        }

        ret.FirstName = nameA;

        RequireSpaceAfterFirstName(ref reader);
        if (reader.Current == ' ')
        {
            reader.Move();
        }
        RequireSpaceAfterFirstName(ref reader);

        if (reader.Current == ' ')
        {
            throw new ArgumentException("Only a single space in between first and last name allowed.");
        }

        var nameB = ReadName(ref reader);
        if (nameB == default)
        {
            throw new ArgumentException("The last name must be provided.");
        }

        ret.LastName = new(MakeSureWithoutShortName(nameB));

        return ret;

        static NameParts<string?> MakeSureWithoutShortName(NameParts<OptionalNamePart> x)
        {
            foreach (var a in x)
            {
                if (a.Short != null)
                {
                    throw new ArgumentException("Short names are not allowed in the last name.");
                }
            }

            return x.Map(a => a.Full);
        }

        static void IncompleteDoubleName(ref SequenceReader reader)
        {
            if (reader.IsEmpty)
            {
                throw new ArgumentException("The first name is required after the dash.");
            }
        }

        static void RequireSpaceAfterFirstName(ref SequenceReader reader)
        {
            if (reader.IsEmpty)
            {
                throw new ArgumentException("The last name is required after the first name.");
            }
        }

        static NameParts<OptionalNamePart> ReadName(ref SequenceReader reader)
        {
            var bparser = reader.BufferedView();
            var result = bparser.SkipUntilAny(Separators());
            if (!result.SkippedAny)
            {
                return default;
            }

            var ret = new NameParts<OptionalNamePart>();
            var retPartE = ret.AsRef()
                .GetEnumerator();
            while (true)
            {
                if (!retPartE.MoveNext())
                {
                    throw InvalidTeacherNameException.ForTooManyParts();
                }

                bool isShort = false;

                if (!bparser.IsEmpty && bparser.Current == WordHelper.ShortenedWordCharacter)
                {
                    bparser.Move();
                    isShort = true;
                }

                var nameSpan = reader.PeekSpanUntilPosition(bparser.Position);
                var namePartString = nameSpan.ToString();

                ref var currentOutput = ref retPartE.Current;
                if (isShort)
                {
                    currentOutput.Short = namePartString;
                }
                else
                {
                    currentOutput.Full = namePartString;
                }

                bparser.SkipWhitespace();

                if (bparser.IsEmpty)
                {
                    break;
                }

                if (!bparser.ConsumeExactString(NameConstants.DoubleNameSeparator))
                {
                    break;
                }

                IncompleteDoubleName(ref bparser);
                bparser.SkipWhitespace();
                IncompleteDoubleName(ref bparser);

                reader.MoveTo(bparser.Position);

                var skipResult = bparser.SkipUntilAny(Separators());
                if (!skipResult.SkippedAny)
                {
                    return ret;
                }
            }
            reader.MoveTo(bparser.Position);
            return ret;
        }
    }

    public struct RequiredFirstNamePart
    {
        public required string Full;
        public required Word Short;
    }

    public static void MaybeValidateInitialsCompatibility(NameParts<OptionalNamePart> name)
    {
        foreach (var x in name)
        {
            if (x.Full is not { } full)
            {
                continue;
            }
            Debug.Assert(full.Length > 0);
            if (x.Short is not { } short_)
            {
                continue;
            }
            Debug.Assert(short_.Length > 0);
            ValidateInitialsCompatibility(new()
            {
                Full = full,
                Short = new Word(short_),
            });
        }
    }

    private static void ValidateInitialsCompatibility(RequiredFirstNamePart requiredFirstName)
    {
        bool isOk = IgnoreDiacriticsAndCaseComparer.Instance.StartsWith(
            x: requiredFirstName.Full.AsSpan(),
            y: requiredFirstName.Short.Span.Shortened.Value);
        if (!isOk)
        {
            throw new ArgumentException(
                message: "The first name must start with initials when those are given.",
                paramName: nameof(requiredFirstName));
        }
    }

    public static void AsFileName(StringBuilder sb, PersonName teacherName)
    {
        var nameBuilder = new ListStringBuilder(sb, "_");
        {
            var firstNameBuilder = new ListStringBuilder(sb, NameConstants.DoubleNameSeparator);
            foreach (var fname in teacherName.FirstName)
            {
                if (fname.DisplayShort is not { } s)
                {
                    break;
                }

                var w = new Word(s);
                firstNameBuilder.Append(w.Span.Shortened.Value);
            }
        }
        nameBuilder.MaybeAppendSeparator();
        {
            var lastNameBuilder = new ListStringBuilder(sb, NameConstants.DoubleNameSeparator);
            foreach (var lname in teacherName.LastName.Parts)
            {
                if (lname is not { } s)
                {
                    break;
                }
                lastNameBuilder.Append(s);
            }
        }
    }
}
