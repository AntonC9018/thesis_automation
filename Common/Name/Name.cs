using System.Diagnostics;
using System.Text;
using Anton.Utilities;

namespace SimpleName;

public struct NameToStringParams()
{
    public bool IncludeLast = true;
    public bool IncludeFirst = true;
    public bool IncludePatronymic = true;

    public static NameToStringParams IncludeEverything => new();
}

public sealed class Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer : IEqualityComparer<Name>
{
    public static readonly Name_IgnoreDiacritics_AllowNoPatronymic_EqualityComparer Instance = new();

    public bool Equals(Name? x, Name? y)
    {
        if (ComparisonHelper.AtLeastOneIsNull(x, y, out bool b))
        {
            return b;
        }
        if (!IgnoreDiacriticsAndCaseComparer.Instance.Equals(x.FirstName, y.FirstName))
        {
            return false;
        }
        if (!IgnoreDiacriticsAndCaseComparer.Instance.Equals(x.LastName, y.LastName))
        {
            return false;
        }
        if (x.Patronymic == default || y.Patronymic == default)
        {
            return true;
        }
        if (!IgnoreDiacriticsAndCaseComparer.Instance.Equals(x.Patronymic, y.Patronymic))
        {
            return false;
        }
        return true;
    }

    public int GetHashCode(Name obj)
    {
        if (ComparisonHelper.NullGuardCompare(obj.FirstName, obj.LastName, out int score))
        {
            return score;
        }
        var a = IgnoreDiacriticsAndCaseComparer.Instance.GetHashCode(obj.FirstName);
        var b = IgnoreDiacriticsAndCaseComparer.Instance.GetHashCode(obj.LastName);
        // var c = IgnoreDiacriticsAndCase_Name_Comparer.Instance.GetHashCode(obj.Patronymic);
        return HashCode.Combine(a, b);
    }
}

public record struct NameFields
{
    public string? FirstName;
    public string? LastName;
    public string? Patronymic;

    public string ToString(NameToStringParams p)
    {
        StringBuilder ret = new();
        var spacesB = new ListStringBuilder(ret, " ");
        if (p.IncludeLast)
        {
            AppendName(LastName);
        }
        if (p.IncludeFirst)
        {
            AppendName(FirstName);
        }
        if (p.IncludePatronymic)
        {
            AppendName(Patronymic);
        }
        return ret.ToString();

        void AppendName(string? parts)
        {
            if (parts == default)
            {
                return;
            }
            spacesB.MaybeAppendSeparator();
            spacesB = spacesB.ResetBuilder;

            var list = new ListStringBuilder(ret, "-");
            list.Append(parts);
        }
    }

    public override string ToString()
    {
        return ToString(new NameToStringParams()
        {
            IncludePatronymic = false,
        });
    }
}

public sealed record Name
{
    private NameFields _fields;
    public ref readonly NameFields Fields => ref _fields;

    public string? FirstName
    {
        get => _fields.FirstName;
        set
        {
            AssertValid(value);
            _fields.FirstName = value;
        }
    }

    public string? LastName
    {
        get => _fields.LastName;
        set
        {
            AssertValid(value);
            _fields.LastName = value;
        }
    }

    public string? Patronymic
    {
        get => _fields.Patronymic;
        set
        {
            AssertValid(value);
            _fields.Patronymic = value;
        }
    }

    public Name(NameFields f = default)
    {
        _fields = f;
        AssertValid();
    }

    [Conditional("DEBUG")]
    private static void AssertValid(string? p)
    {
        Debug.Assert(p != "");
        Debug.Assert(p.Count(' ') == 0);
    }

    internal void AssertValid()
    {
        void F(string? p)
        {
            Debug.Assert(p != "");
        }
        F(FirstName);
        F(LastName);
        F(Patronymic);
    }

    public Name Copy() => (Name) MemberwiseClone();

    public string ToString(NameToStringParams p)
    {
        return _fields.ToString(p);
    }

    public override string ToString()
    {
        return _fields.ToString();
    }
}
