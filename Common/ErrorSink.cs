using System.Text;
using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Common;

// TODO: May want to do this
public sealed class ErrorSink
{
    // private readonly object _lock = new();
    private object _lock => this;
    private readonly List<List<object>> _stack = [[]];

    public LockedErrors UseErrors() => new(_lock, _stack[^1]);

    public LockedAllErrors UseAllErrors() => new(_lock, _stack);

    internal void Pop(int expectedLevel)
    {
        // Not taking the lock here, because the scope disposal is always synchronized.
        
        if (_stack.Count != expectedLevel)
        {
            throw new InvalidOperationException(
                "ErrorSink scopes must be disposed in reverse order.");
        }

        // The root scope is permanent.
        if (_stack.Count == 1)
        {
            throw new InvalidOperationException(
                "Cannot pop the root error scope.");
        }

        _stack.RemoveAt(_stack.Count - 1);
    }

    public ErrorSinkScope Push()
    {
        lock (_lock)
        {
            _stack.Add([]);

            return new ErrorSinkScope(this, _stack.Count);
        }
    }

    public void Add<TError>(TError error)
        where TError : notnull
    {
        lock (_lock)
        {
            _stack[^1].Add(error);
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
        var errors = new List<object>();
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


public readonly struct LockedErrors : IEnumerable<object>
{
    private readonly object _lock;
    private readonly List<object> _errors;

    internal LockedErrors(object @lock, List<object> errors)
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

    IEnumerator<object> IEnumerable<object>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<object>
    {
        private readonly object _lock;
        private List<object>.Enumerator _enumerator;

        internal Enumerator(object @lock, List<object> errors)
        {
            _lock = @lock;
            _enumerator = errors.GetEnumerator();
        }

        public object Current => _enumerator.Current;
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
    private readonly List<List<object>> _stack;

    internal LockedAllErrors(object @lock, List<List<object>> stack)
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
        private readonly List<List<object>> _stack;
        private int _listIndex;
        private List<object>.Enumerator _currentEnumerator;
        private object? _current;

        internal Enumerator(object @lock, List<List<object>> stack)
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

                if (_listIndex >= _stack.Count)
                {
                    _current = null;
                    return false;
                }

                _currentEnumerator = _stack[_listIndex].GetEnumerator();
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


public sealed class AggregatedException(List<object> _errors) : Exception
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

