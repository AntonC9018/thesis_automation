using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace Common;

using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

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

public sealed class ErrorSink
{
    private readonly object _lock = new();

    private readonly List<List<object>> _stack = [[]];

    public LockedErrors UseErrors()
    {
        lock (_lock)
        {
            // Capture the current error list while holding the lock.
            // Without this, another thread could Push/Pop between
            // selecting the list and creating LockedErrors.
            return new LockedErrors(_lock, _stack[^1]);
        }
    }

    public IEnumerable<object> AllErrors
    {
        get
        {
            lock (_lock)
            {
                // Stable snapshot. If this becomes performance-critical,
                // implement a LockedAllErrors enumerable similar to
                // LockedErrors instead.
                return _stack.SelectMany(x => x).ToArray();
            }
        }
    }

    internal void Pop(int expectedLevel)
    {
        lock (_lock)
        {
            // Scopes must be disposed in LIFO order. This prevents
            // corruption of the stack when scopes are disposed out
            // of sequence.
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

