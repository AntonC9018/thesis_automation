using Common;

namespace ThesisReview.Common;

public delegate string PresenterFunc(object Error);
public delegate string PresenterFunc<T>(T Error);

public sealed class ErrorPresenter
{
    public readonly Dictionary<Type, PresenterFunc> _handlers = new();
    public PresenterFunc _fallbackHandler = new(x => x.ToString()!);

    public void SetFallback(PresenterFunc func)
    {
        _fallbackHandler = func;
    }

    public void SetHandler<T>(PresenterFunc<T> func)
    {
        _handlers.Add(typeof(T), x => func((T) x));
    }

    public void Handle(ErrorSink sink, TextWriter output)
    {
        foreach (var err in sink.UseAllErrors())
        {
            var func = _handlers.GetValueOrDefault(err.GetType(), _fallbackHandler);
            output.WriteLine(func(err));
        }
    }
}

