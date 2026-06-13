using System.Text;

namespace Common;

public sealed class ErrorSink
{
    private readonly List<object> _errors = [];
    public List<object> Errors => _errors;

    public void Add<TError>(TError error)
        where TError : notnull
    {
        _errors.Add(error);
    }

    public void ThrowIfHasErrors()
    {
        if (_errors.Count == 0)
        {
            return;
        }
        throw new AggregatedException(this);
    }
}

public sealed class AggregatedException(ErrorSink _errors) : Exception
{
    public ErrorSink ErrorSink => _errors;
    public override string Message
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var e in _errors.Errors)
            {
                sb.AppendLine(e.ToString());
            }
            var ret = sb.ToString();
            return ret;
        }
    }
}

