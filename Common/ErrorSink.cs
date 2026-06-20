using System.Text;
using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Common;

public readonly record struct Severity(int Value)
{
    public static Severity Error => new(100);
    public static Severity Warning => new(50);

    public override string ToString() => $"{Value}/100";
}

public readonly record struct Error(
    Severity Severity,
    object Payload)
{
}

internal readonly struct ErrorFrame()
{
    public List<Error> Errors { get; } = new();

    public struct Enumerator(ErrorFrame f) : IEnumerator<Error>
    {
        private List<Error>.Enumerator _impl = f.Errors.GetEnumerator();

        public Error Current => _impl.Current;
        object IEnumerator.Current => Current;
        public void Dispose() => _impl.Dispose();
        public bool MoveNext() => _impl.MoveNext();
        public void Reset() => throw new NotSupportedException();
    }
    public Enumerator GetEnumerator() => new(this);
}

internal readonly struct ErrorStack()
{
    public List<ErrorFrame> Frames { get; } = [new()];

    public struct Enumerator(ErrorStack s) : IEnumerator<ErrorFrame>
    {
        private List<ErrorFrame>.Enumerator _impl = s.Frames.GetEnumerator();

        public ErrorFrame Current => _impl.Current;
        object IEnumerator.Current => Current;
        public void Dispose() => _impl.Dispose();
        public bool MoveNext() => _impl.MoveNext();
        public void Reset() => throw new NotSupportedException();
    }
    public Enumerator GetEnumerator() => new(this);
}

// TODO: May want to do this
public sealed class ErrorSink
{
    // private readonly object _lock = new();
    private object _lock => this;
    private readonly ErrorStack _stack = new();

    public LockedErrors UseErrors() => new(_lock, _stack.Frames[^1]);

    public LockedAllErrors UseAllErrors() => new(_lock, _stack);

    internal void Pop(int expectedLevel)
    {
        // Not taking the lock here, because the scope disposal is always synchronized.
        
        if (_stack.Frames.Count != expectedLevel)
        {
            throw new InvalidOperationException(
                "ErrorSink scopes must be disposed in reverse order.");
        }

        // The root scope is permanent.
        if (_stack.Frames.Count == 1)
        {
            throw new InvalidOperationException(
                "Cannot pop the root error scope.");
        }

        _stack.Frames.RemoveAt(_stack.Frames.Count - 1);
    }

    public ErrorSinkScope Push()
    {
        lock (_lock)
        {
            _stack.Frames.Add(new());

            return new ErrorSinkScope(this, _stack.Frames.Count);
        }
    }

    // TODO: Remove
    public void Add<TError>(TError error)
        where TError : notnull
    {
        Add(Severity.Error, error);
    }

    public void Add<TError>(Severity severity, TError error)
        where TError : notnull
    {
        lock (_lock)
        {
            _stack.Frames[^1].Errors.Add(
                new(severity, (object) error));
        }
    }

    [DoesNotReturn]
    public void Throw()
    {
        ThrowIfHasErrors();
        Debug.Fail("No error");
        throw new InvalidOperationException("No errors found");
    }

    public void ThrowIfHasErrors()
    {
        using var errorE = UseErrors().GetEnumerator();
        if (!errorE.MoveNext())
        {
            return;
        }
        var errors = new List<Error>();
        while (true)
        {
            errors.Add(errorE.Current);
            if (!errorE.MoveNext())
            {
                break;
            }
        }

        throw new AggregatedException(errors);
    }
}

public readonly struct ErrorSinkScope : IDisposable
{
    private readonly ErrorSink? _errorSink;
    private readonly int _level;

    internal ErrorSinkScope(ErrorSink errorSink, int level)
    {
        _errorSink = errorSink;
        _level = level;
    }

    public void Dispose()
    {
        _errorSink?.Pop(_level);
    }
}


public readonly struct LockedErrors : IEnumerable<Error>
{
    private readonly object _lock;
    private readonly ErrorFrame _errors;

    internal LockedErrors(object @lock, ErrorFrame errors)
    {
        _lock = @lock;
        _errors = errors;
    }

    public Enumerator GetEnumerator()
    {
        // Locking begins when enumeration begins rather than when
        // the LockedErrors instance is created. This avoids holding
        // the lock if the enumerable is never consumed.
        Monitor.Enter(_lock);

        return new Enumerator(_lock, _errors);
    }

    IEnumerator<Error> IEnumerable<Error>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<Error>
    {
        private readonly object _lock;
        private List<Error>.Enumerator _enumerator;

        internal Enumerator(object @lock, ErrorFrame errors)
        {
            _lock = @lock;
            _enumerator = errors.Errors.GetEnumerator();
        }

        public Error Current => _enumerator.Current;
        object IEnumerator.Current => Current;
        public bool MoveNext() => _enumerator.MoveNext();
        public void Reset() => throw new NotSupportedException();

        public void Dispose()
        {
            _enumerator.Dispose();
            Monitor.Exit(_lock);
        }
    }
}

public readonly struct LockedAllErrors : IEnumerable<object>
{
    private readonly object _lock;
    private readonly ErrorStack _stack;

    internal LockedAllErrors(object @lock, ErrorStack stack)
    {
        _lock = @lock;
        _stack = stack;
    }

    public Enumerator GetEnumerator()
    {
        Monitor.Enter(_lock);
        return new Enumerator(_lock, _stack);
    }

    IEnumerator<object> IEnumerable<object>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<object>
    {
        private readonly object _lock;
        private readonly ErrorStack _stack;
        private int _listIndex;
        private ErrorFrame.Enumerator _currentEnumerator;
        private object? _current;

        internal Enumerator(object @lock, ErrorStack stack)
        {
            _lock = @lock;
            _stack = stack;
            _listIndex = -1;
            _currentEnumerator = default;
            _current = null;
        }

        public readonly object Current => _current!;

        readonly object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            while (true)
            {
                if (_listIndex >= 0 && _currentEnumerator.MoveNext())
                {
                    _current = _currentEnumerator.Current;
                    return true;
                }

                _currentEnumerator.Dispose();

                _listIndex++;

                if (_listIndex >= _stack.Frames.Count)
                {
                    _current = null;
                    return false;
                }

                _currentEnumerator = _stack.Frames[_listIndex].GetEnumerator();
            }
        }

        public void Reset() => throw new NotSupportedException();

        public void Dispose()
        {
            _currentEnumerator.Dispose();
            Monitor.Exit(_lock);
        }
    }
}


public sealed class AggregatedException(List<Error> _errors) : Exception
{
    public override string Message
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var e in _errors)
            {
                sb.AppendLine(e.ToString());
            }
            var ret = sb.ToString();
            return ret;
        }
    }
}

