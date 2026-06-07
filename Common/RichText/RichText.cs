using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using ScheduleLib.Helper;

namespace Common;

public sealed class RichTextFactory
{
    public static IRichTextNode Create(RichTextInterpolatedStringHandler h)
    {
        return h.Build();
    }

    public static StyledText Styled(string text, StyleFlags flags)
    {
        return new()
        {
            Text = text,
            Style = flags,
        };
    }
    public static PlainText Text(string text)
    {
        return new PlainText
        {
            Text = text,
        };
    }

    public static StyledText Italic(string text)
    {
        return Styled(text, StyleFlags.Italic);
    }

    public static StyledText Bold(string text)
    {
        return Styled(text, StyleFlags.Bold);
    }

    public static StyledText Code(string text)
    {
        return Styled(text, StyleFlags.Code);
    }

    public static StyledText Formula(string text)
    {
        return Styled(text, StyleFlags.Formula);
    }

    public static StyledText Caps(string text)
    {
        return Styled(text, StyleFlags.Caps);
    }

    public static MultilineCodeBlock MultilineCode(
        ProgrammingLanguage language,
        string code)
    {
        return new MultilineCodeBlock
        {
            Code = code,
            Language = language,
        };
    }

    public static MultilineCodeBlock MultilineCode(string code)
    {
        return MultilineCode(ProgrammingLanguage.None, code);
    }

    public static Href Href(string url, string rt)
    {
        return Href(url, new PlainText
        {
            Text = rt,
        });
    }

    public static Href Href(string url, RichTextInterpolatedStringHandler rt)
    {
        var ret = Href(url, rt.Build());
        return ret;
    }

    public static Href Href(string url, IRichTextNode text)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"The given url '{url}' must be a valid url");
        }
        return new()
        {
            Url = uri,
            Text = text,
        };
    }
}

public interface IRichTextNode
{
}

[Flags]
public enum StyleFlags
{
    Italic = 1 << 0,
    Bold = 1 << 1,
    Code = 1 << 2,
    Formula = 1 << 3,
    Caps = 1 << 4,
}

public sealed class StyledText : IRichTextNode
{
    public required string Text { get; init; }
    public required StyleFlags Style { get; init; }

    public override string ToString() => Text;
}

public sealed class Href : IRichTextNode
{
    public required Uri Url { get; init; }
    public required IRichTextNode Text { get; init; }

    public override string ToString() => Text.ToString()!;
}

public sealed class RichText : IRichTextNode
{
    public required ImmutableArray<IRichTextNode> Items { get; init; }

    public override string ToString() => string.Join("", Items);
}

public sealed class PlainText : IRichTextNode
{
    public required string Text { get; init; }

    public override string ToString() => Text;
}

public enum ProgrammingLanguage
{
    None,
    CSharp,
    CPP,
}

public sealed class MultilineCodeBlock : IRichTextNode
{
    public required string Code { get; init; }
    public required ProgrammingLanguage Language { get; init; }

    public override string ToString() => Code;
}

public readonly struct RichTextBuilder(int len)
{
    private readonly ImmutableArray<IRichTextNode>.Builder Builder =
        ImmutableArray.CreateBuilder<IRichTextNode>(len);

    public void Add(IRichTextNode t)
    {
        Builder.Add(t);
    }

    public IRichTextNode Build()
    {
        if (Builder.Count == 0)
        {
            return new RichText
            {
                Items = ImmutableArray<IRichTextNode>.Empty,
            };
        }
        if (Builder.Count == 1)
        {
            return Builder[0];
        }

        var x = Builder.DrainToImmutable();
        return new RichText
        {
            Items = x,
        };
    }
}

[InterpolatedStringHandler]
public readonly struct RichTextInterpolatedStringHandler
{
    private readonly RichTextBuilder _builder;

    public RichTextInterpolatedStringHandler(
        int literalLen,
        int formattedCount)
    {
        int segmentCountEstimate = formattedCount + literalLen / 8;
        _builder = new(segmentCountEstimate);
    }

    public void AppendLiteral(string s)
    {
        if (s.Length == 0)
        {
            return;
        }
        _builder.Add(new PlainText
        {
            Text = s,
        });
    }

    public void AppendFormatted(string s)
    {
        AppendLiteral(s);
    }

    public void AppendFormatted(IRichTextNode rt)
    {
        _builder.Add(rt);
    }

    public IRichTextNode Build()
    {
        return _builder.Build();
    }
}

public delegate void DefaultVisit(IRichTextNode node, RichTextVisitor visitor);
public delegate DefaultVisit Visit(DefaultVisit next);
public delegate void DefaultVisit<T>(T node, RichTextVisitor visitor);
public delegate DefaultVisit<T> Visit<T>(DefaultVisit<T> next);
public delegate IEnumerator<IRichTextNode> GetChildren(IRichTextNode node);
public delegate IEnumerator<IRichTextNode> GetChildren<T>(T node);

public sealed class RichTextVisitationMapBuilder
{
    private sealed class Impl()
    {
        public Delegate? Default = null;
        public Delegate? GetChildren = null;
        public List<Delegate> List = new(1);
    }

    private bool _wrapUnhanldedInEach = false;
    private DefaultVisit? _unhandled = null;
    private List<Visit>? _each = null;
    private readonly Dictionary<Type, Impl> _impls;

    public RichTextVisitationMapBuilder(RichTextVisitationMapBuilder other)
    {
        _impls = other._impls.ToDictionary();
    }

    public RichTextVisitationMapBuilder()
    {
        _impls = new();
    }

    // private Visit Wrap<T>(Visit<T> func) => (node, visitor) => func((T) node, visitor);

    private Impl GetOrAdd<T>()
    {
        ref var x = ref CollectionsMarshal.GetValueRefOrAddDefault(_impls, typeof(T), out bool exists);
        if (!exists)
        {
            x = new();
        }
        return x!;
    }

    public RichTextVisitationMapBuilder Children<T>(GetChildren<T> func)
    {
        var x = GetOrAdd<T>();
        x.GetChildren = func;
        return this;
    }

    public RichTextVisitationMapBuilder OnUnhandled(DefaultVisit func)
    {
        _unhandled = func;
        return this;
    }

    public RichTextVisitationMapBuilder IgnoreUnhandled()
    {
        _unhandled = (_, _) => {};
        return this;
    }

    public RichTextVisitationMapBuilder WrapUnhandled(bool value = true)
    {
        _wrapUnhanldedInEach = value;
        return this;
    }

    public RichTextVisitationMapBuilder SetDefault<T>(DefaultVisit<T> func)
    {
        var x = GetOrAdd<T>();
        x.Default = func;
        return this;
    }

    public RichTextVisitationMapBuilder Default<T>()
    {
        var x = GetOrAdd<T>();
        // TODO: Some flag to ensure this.
        // Maybe add default action flag to validate
        _ = x;
        return this;
    }

    public RichTextVisitationMapBuilder DefaultDoNothing<T>()
    {
        return SetDefault<T>((a, b) =>
        {
            _ = a;
            _ = b;
        });
    }

    public RichTextVisitationMapBuilder Override<T>(Visit<T> func)
    {
        var x = GetOrAdd<T>();
        x.List.Add(func);
        return this;
    }

    public RichTextVisitationMapBuilder Each(Visit func)
    {
        _each ??= new();
        _each.Add(func);
        return this;
    }

    public RichTextVisitationMapBuilder Copy() => new(this);

    public RichTextVisitationMap Build()
    {
        var unhandled = _unhandled ?? (static (a, b) =>
        {
            _ = b;
            throw new InvalidOperationException($"Unhandled type {a.GetType()}");
        });
        if (_wrapUnhanldedInEach)
        {
            unhandled = WrapWithEach(unhandled);
        }
        return new(unhandled, Ret().ToFrozenDictionary());

        IEnumerable<KeyValuePair<Type, RichTextVisitationMap.Impl>> Ret()
        {
            foreach (var (type, list) in _impls)
            {
                var factory = GenericHandleList
                    .MakeGenericMethod(type)
                    .CreateDelegate<Func<Impl, RichTextVisitationMap.Impl>>(this);
                var handler = factory(list);
                yield return new(type, handler);
            }
        }
    }

    private DefaultVisit WrapWithEach(DefaultVisit x)
    {
        if (_each is { } each)
        {
            for (int i = each.Count - 1; i >= 0; i--)
            {
                var e = each[i];
                x = e(x);
            }
        }
        return x;
    }

    private RichTextVisitationMap.Impl HandleList<T>(Impl list)
        where T : IRichTextNode
    {
        var span = CollectionsMarshal.AsSpan(list.List);
        var current = ((DefaultVisit<T>?) list.Default);

        GetChildren? getChildrenRet = null;
        {
            if (list.GetChildren is { } getChildren)
            {
                var c = (GetChildren<T>) getChildren;
                getChildrenRet = n => c((T) n);
            }
        }

        {
            if (current is null && list.GetChildren is { } getChildren)
            {
                var c = (GetChildren<T>) getChildren;
                current = (a, b) =>
                {
                    using var children = c(a);
                    while (true)
                    {
                        if (!children.MoveNext())
                        {
                            return;
                        }
                        if (b.Data.Action != VisitationAction.Recurse)
                        {
                            return;
                        }
                        b.Visit(children.Current);
                    }
                };
            }
        }
        if (current is null)
        {
            current = static (a, b) =>
            {
                _ = a;
                _ = b;
            };
        }
        foreach (var x in span)
        {
            var t = (Visit<T>) x;
            current = t(current);
        }

        DefaultVisit untypedVisit = (a, b) => current((T) a, b);
        untypedVisit = WrapWithEach(untypedVisit);

        return new(
            Visit: untypedVisit,
            GetChildren: getChildrenRet);
    }

    private static readonly MethodInfo GenericHandleList = typeof(RichTextVisitationMapBuilder)
        .GetMethod(nameof(HandleList), BindingFlags.Instance | BindingFlags.NonPublic)!;
}



public sealed class RichTextVisitationMap
{
    internal readonly record struct Impl(DefaultVisit Visit, GetChildren? GetChildren);
    private readonly DefaultVisit _onUnhandled;
    private readonly FrozenDictionary<Type, Impl> _impls;
    private static readonly CompletedEnumeratorT CompletedEnumerator = new();

    private sealed class CompletedEnumeratorT : IEnumerator<IRichTextNode>
    {
        public bool MoveNext() => false;
        public void Reset()
        {
        }
        public IRichTextNode Current => throw new InvalidOperationException();
        object? IEnumerator.Current => Current;
        public void Dispose()
        {
        }
    }

    internal RichTextVisitationMap(
        DefaultVisit onUnhandled,
        FrozenDictionary<Type, Impl> impls)
    {
        _impls = impls;
        _onUnhandled = onUnhandled;
    }

    public DefaultVisit GetHandler(Type type)
    {
        if (_impls.TryGetValue(type, out var i))
        {
            return i.Visit;
        }
        return _onUnhandled;
    }

    public IEnumerator<IRichTextNode> GetChildren(IRichTextNode node)
    {
        var type = node.GetType();
        if (_impls.TryGetValue(type, out var t) && t.GetChildren is { } getChildren)
        {
            return getChildren(node);
        }
        return CompletedEnumerator;
    }

    public RichTextVisitor CreateVisitor()
    {
        return new(this, new());
    }

    public RichTextVisitor CreateVisitor(VisitationContextData contextData)
    {
        return new(this, contextData);
    }
}

public readonly record struct Key(string Value);
public readonly record struct Key<T>(Key Value);

public enum VisitationAction
{
    Recurse,
    Default = Recurse,
    Stop,
}

public sealed class VisitationContextData()
{
    private struct V
    {
        public V(Key key) => Key = key;
        public readonly Key Key;
        public object? Value;
    }
    private readonly List<V> _values = new();
    public VisitationAction Action { get; set; }

    public void Clear() => _values.Clear();

    public void Set<T>(Key<T> key, T value)
    {
        ref var x = ref GetOrAdd(key.Value);
        x = value;
    }
    public T GetOrAdd<T>(Key<T> key, Func<T> factory)
    {
        ref object? obj = ref GetRef(key.Value, out bool exists);
        if (exists)
        {
            return (T) obj!;
        }
        var ret = factory();
        AddRef(key.Value) = ret;
        return ret;
    }
    public void Add<T>(Key<T> key, T value)
    {
        _ = ref GetRef(key.Value, out bool exists);
        if (exists)
        {
            throw new InvalidOperationException($"Cannot reset key '{key.Value.Value}' that has not been added!");
        }
        AddRef(key.Value) = value;
    }
    public void Reset<T>(Key<T> key, T value)
    {
        ref var x = ref GetRef(key.Value, out bool exists);
        if (!exists)
        {
            throw new InvalidOperationException($"Cannot reset key '{key.Value.Value}' that has not been added!");
        }
        x = value;
    }
    public T Get<T>(Key<T> key)
    {
        ref object? obj = ref GetRef(key.Value, out bool exists);
        if (!exists)
        {
            throw new InvalidOperationException($"Cannot reset key '{key.Value.Value}' that has not been added!");
        }
        return (T) obj!;
    }
    public bool TryGet<T>(Key<T> key, [NotNullWhen(true)] out T? value)
    {
        ref object? obj = ref GetRef(key.Value, out bool exists);
        if (!exists)
        {
            value = default;
        }
        else
        {
            value = (T) obj!;
        }
        return exists;
    }

    private ref object? GetOrAdd(Key key)
    {
        {
            ref object? obj = ref GetRef(key, out bool exists);
            if (exists)
            {
                return ref obj;
            }
        }
        {
            return ref AddRef(key);
        }
    }

    private ref object? AddRef(Key key)
    {
        _values.Add(new V(key));
        return ref CollectionsMarshal.AsSpan(_values)[^1].Value;
    }

    private ref object? GetRef(Key key, out bool exists)
    {
        var span = CollectionsMarshal.AsSpan(_values);
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i].Key == key)
            {
                exists = true;
                return ref span[i].Value;
            }
        }
        exists = false;
        return ref Unsafe.NullRef<object?>();
    }
}

public readonly struct RichTextVisitor
{
    private readonly RichTextVisitationMap _visitationMap;
    public VisitationContextData Data { get; }

    public RichTextVisitor(
        RichTextVisitationMap visitationMap,
        VisitationContextData data)
    {
        _visitationMap = visitationMap;
        Data = data;
    }

    public void Visit(IRichTextNode node)
    {
        if (node is null)
        {
            Debugger.Break();
            return;
        }
        var type = node.GetType();
        var handler = _visitationMap.GetHandler(type);
        handler(node, this);
    }

    public IEnumerator<IRichTextNode> GetChildren(IRichTextNode node)
    {
        return _visitationMap.GetChildren(node);
    }
}

public static class RichTextVisitorDefaults
{
    private static RichTextVisitationMapBuilder Builder { get; } =
        new RichTextVisitationMapBuilder()
            .Children<Href>(node => SingleItemEnumerator.Create(node.Text))
            .Children<RichText>(GetChildren)
        // .OnUnhandled((node, c) =>
        // {
        //     _ = node;
        //     _ = c;
        // })
        ;


    extension (RichTextVisitor visitor)
    {
        public StringBuilder GetOutput()
        {
            return visitor.Data.Get(OutputKey);
        }

        public StringBuilder AddOutput()
        {
            var x = new StringBuilder();
            visitor.Data.Add(OutputKey, x);
            return x;
        }
    }


    private static IEnumerator<IRichTextNode> GetChildren(RichText rt)
    {
        foreach (var x in rt.Items)
        {
            yield return x;
        }
    }

    public static RichTextVisitationMapBuilder CreateBuilder() => Builder.Copy();
    public static readonly Key<StringBuilder> OutputKey = new(new("Output"));
}