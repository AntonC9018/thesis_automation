using System.Runtime.CompilerServices;
using System.Text;
using ScheduleLib;

public struct ValidationHelper()
{
    private List<string>? _missingFields = null;
    private List<string>? _errors = null;

    public List<string>? GetMissingFields() => _missingFields;

    public void ThrowIfInvalid()
    {
        StringBuilder? sb = null;
        if (_missingFields != null)
        {
            sb ??= new();
            sb.Append("Missing fields: ");
            var lb = new ListStringBuilder(sb, ",");
            foreach (var m in _missingFields)
            {
                lb.Append(m);
            }
            sb.AppendLine();
        }
        if (_errors != null)
        {
            sb ??= new();
            foreach (var e in _errors)
            {
                sb.AppendLine(e);
            }
        }
        if (sb != null)
        {
            throw new InvalidOperationException(sb.ToString());
        }
    }

    public void AddError(string fieldName, string error)
    {
        _errors ??= new();
        _errors.Add($"{fieldName}: {error}");
    }

    public void AddMissing(string fieldName)
    {
        _missingFields ??= new();
        _missingFields.Add(fieldName);
    }
    public void MissingCheck<T>(T value, [CallerArgumentExpression(nameof(value))] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(value, default))
        {
            AddMissing(name);
        }
    }
}