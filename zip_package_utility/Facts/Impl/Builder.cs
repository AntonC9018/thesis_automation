using System.Linq.Expressions;
using ScheduleLib.Helper;
using ScheduleLib.Helper.Expressions;

namespace FactDatabase;

public sealed class FactTypeCollectionBuilder
{
    public FactTypeBuilder<T> Fact<T>(Action<FactTypeBuilder<T>>? configure = null)
    {
        var builder = new FactTypeBuilder<T>();
        configure?.Invoke(builder);
        return builder;
    }

    public SelectionDeclaration<TKey> DeclareCurrentSelection<TKey>()
    {
        return new();
    }
}

public sealed class FactTypeBuilder<T>
{
    public FactTypeBuilder<T> NaturalKey<TKey>(
        Expression<Func<T, FactDb, TKey>> factory)
    {
        return this;
    }
    public FactTypeBuilder<T> NaturalKey<TKey>(
        Expression<Func<T, TKey>> factory)
    {
        return this;
    }

    public FactHelper<T, TDependency>.DependencyBuilder DependsOn<TDependency>(
        Expression<Func<T, OptionalFactId<TDependency>>> dependencyAccessor)
    {
        return new();
    }
    public FactHelper<T, TDependency>.DependencyBuilder DependsOn<TDependency>(
        Expression<Func<T, FactId<TDependency>>> dependencyAccessor)
    {
        return new();
    }

    public void ProvidesCurrent<TKey>(
        SelectionDeclaration<TKey> slot,
        Expression<Func<T, FactDb, TKey>> factory)
    {
        _ = slot;
        _ = factory;
    }

    public void ProvidesCurrent<TKey>(
        SelectionDeclaration<TKey> slot,
        Expression<Func<T, TKey>> searchKeySelector)
    {
        _ = slot;
        _ = searchKeySelector;
    }

    public void ProvidesCurrentWithNaturalKey<TKey>(
        SelectionDeclaration<TKey> slot)
    {
    }
}

public sealed class SelectionDeclaration<TKey>
{
}

public sealed class FactHelper<TFact, TDependency>
{
    public sealed class DependencyBuilder
    {
        public DependencyBuilder InvalidatedAlways()
        {
            return this;
        }

        public DependencyBuilder InvalidatedWhenAnyFieldChanges()
        {
            return this;
        }

        public DependencyBuilder InvalidatedWhenAnyOfTheseChange<TFields>(
            Expression<Func<TDependency, TFields>> selector)
        {
            return this;
        }

        // Whether it's required is implied via whether it's FactId or OptionalFactId.
        public SlotSelectorBuilder<TKey> ConsumesCurrent<TKey>(SelectionDeclaration<TKey> slot)
        {
            return new();
        }
    }

    public sealed class SlotSelectorBuilder<TKey>
    {
        // This is the default, doesn't need to be called.
        public void MatchingOwnNaturalKey()
        {
        }
        public void Matching(Expression<Func<TFact, TKey>> selector)
        {
        }
        public void Matching(Expression<Func<TFact, FactDb, TKey>> selector)
        {
        }
    }
}

public sealed class HashBuilder
{
    public void Append<T>(T val)
    {
        _ = val;
    }
}

public sealed class FactArrayHelper<
    TFact,
    TDependency,
    TArrayItem,
    TArrayIndex>
{
    public sealed class Data
    {
        public required Expression<Func<TFact, TArrayIndex, TArrayItem>> ItemAccessor { get; init; }
        public required IEnumerable<TArrayIndex> Indices { get; init; }
        public required Expression<Func<TArrayItem, OptionalFactId<TDependency>>> DependencySelector { get; init; }
        public required bool IsRequiredDependency { get; init; }
    }

    // Applies to all items in the array according to index
    private static void ApplyToAll(Data data)
    {
        // Specific case of OneForEachEnumMember
        foreach (var index in data.Indices)
        {
            var boxedIndex = Box.Create(index);
            var thisItemAccessor = data.ItemAccessor.CurrySecondParameter(boxedIndex);
            _ = thisItemAccessor;
            // E.g. make the builders / builder models here and store them.
            // Then when any action is done, it's done for each model.
            // Alternatively, have the system know about arrays to begin with.
        }
    }

    public sealed class DependencyBuilder(Data _data)
    {
        public DependencyBuilder RecreateWhenAnythingChanges()
        {
            ApplyToAll(_data);
            return this;
        }

        public DependencyBuilder RecreateWhenAnyOfTheseChange<TFields>(
            Expression<Func<TDependency, TFields>> selector)
        {
            ApplyToAll(_data);
            return this;
        }

        // Whether it's required is implied via whether it's FactId or OptionalFactId.
        public SlotBuilder<TKey> SelectLatest<TKey>(SelectionDeclaration<TKey> slot)
        {
            ApplyToAll(_data);
            return new(_data);
        }
    }

    public sealed record class ItemContext(
        TFact Fact,
        TArrayItem Item,
        TArrayIndex Index,
        FactDb Db);

    public sealed class SlotBuilder<TKey>(Data _data)
    {
        public void Matching(Expression<Func<ItemContext, TKey>> selector)
        {
            ApplyToAll(_data);
        }
    }
}

public static class BuilderExtensions
{
    // Working around the fact that expression cannot return by reference.
    private static TItem Get<TEnum, TItem>(OneForEachEnumMemberArray<TEnum, TItem> arr, TEnum e)
        where TEnum : struct, Enum
    {
        return arr[e];
    }

    extension<TFact>(FactTypeBuilder<TFact> builder)
    {
        public FactArrayHelper<TFact, TDependency, TItem, TEnum>.DependencyBuilder 
            DependsOnEach<TEnum, TItem, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, TItem>>> arraySelector,
            Expression<Func<TItem, FactId<TDependency>>> factSelector)

            where TEnum : struct, Enum
        {
            Expression<Func<OneForEachEnumMemberArray<TEnum, TItem>, TEnum, TItem>> arrayToItem = 
                (arr, e) => Get(arr, e);

            var factToItem = ExpressionHelper.ReplaceParameter(
                arrayToItem,
                AccessExpression.Create(arraySelector));

            return new(new()
            {
                Indices = new EnumMembers<TEnum>(),
                ItemAccessor = factToItem,
                // cannot assign factSelector, must be normalized to OptionalFactId
                DependencySelector = default!,
                IsRequiredDependency = true,
            });
        }

        public FactArrayHelper<TFact, TDependency, TItem, TEnum>.DependencyBuilder 
            DependsOnEach<TEnum, TItem, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, TItem>>> arraySelector,
            Expression<Func<TItem, OptionalFactId<TDependency>>> factSelector)

            where TEnum : struct, Enum
        {
            return default!;
        }

        public FactArrayHelper<TFact, TDependency, FactId<TDependency>, TEnum>.DependencyBuilder 
            DependsOnEach<TEnum, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, FactId<TDependency>>>> arraySelector)

            where TEnum : struct, Enum
        {
            return new(new()
            {
                Indices = new EnumMembers<TEnum>(),
                ItemAccessor = default!,
                // cannot assign factSelector, must be normalized to OptionalFactId
                DependencySelector = item => item,
                IsRequiredDependency = true,
            });
        }

        public FactArrayHelper<TFact, TDependency, OptionalFactId<TDependency>, TEnum>.DependencyBuilder
            DependsOnEach<TEnum, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, OptionalFactId<TDependency>>>> arraySelector)

            where TEnum : struct, Enum
        {
            return new(new()
            {
                Indices = new EnumMembers<TEnum>(),
                ItemAccessor = default!,
                DependencySelector = item => item,
                IsRequiredDependency = false,
            });
        }
    }
}
