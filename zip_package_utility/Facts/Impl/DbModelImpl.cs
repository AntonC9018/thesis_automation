using System.Collections;

namespace FactDatabase;


public sealed class FactDbModel
{
    public SelectionDefinitionCollection GetProvidedSelections(IEnumerable<FactTypeInfo> types) 
        => throw new NotImplementedException();
    public SelectionDefinitionCollection Selections
        => throw new NotImplementedException();
    public SelectionBindingDefinitionCollection Bindings
        => throw new NotImplementedException();
    public FactTypeInfoCollection FactTypes
        => throw new NotImplementedException();
}

public interface FactTypeInfo
{
    public Type ClrType { get; }
    public IKeySelector NaturalKey { get; }
}

public sealed class FactTypeInfoCollection : IReadOnlyList<FactTypeInfo>
{
    public FactTypeInfo this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<FactTypeInfo> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionDefinitionCollection : IReadOnlyList<ISelection>
{
    public ISelection this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<ISelection> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

// Mental model:
// "selection" means allows the use of a selection key to have a fact binding occur at runtime;
// "selection key" is any comparable value by which it searches the current value;
// "binding" means a consumer fact id field receiving the current value of a selection slot;
// "selection slot" has a fact id, provided by one or more selection provider, which can be bound to selection fields;
// "selection field" is a fact id field on a consumer, which would receive the fact id of a selection slot;
// "provider" means slot + fact type whose latest version's id can be bound to a selection slot;
// "consumer" means selection field + fact type;
// "definition" in this context means that it's not bound to a particular fact, but to a fact type.
//
// Definititions:
// - selection (describes who provides, who consumes, which fields consume)
// - binding (describes a single provider-consumer pair) 
// - selection slot (lists the providers of this slot)
// - selection field (part of consumer)
// - consumer, provider
// - selection key (the type)
//
// Existing at runtime:
// - selection key (the value)
// - binding
public readonly record struct SelectionId(string Value);

public interface ISelection
{
    public SelectionId Id { get; }
    public IKeyDefinition Key { get; }
    // public SelectionProviderTypeDefinitionCollection ProviderTypes => throw new NotImplementedException();
    // public SelectionConsumerTypeCollection ConsumerTypes => throw new NotImplementedException();
    public SelectionBindingDefinitionCollection Bindings => throw new NotImplementedException();
    // public SelectionSlotDefinitionCollection Slots => throw new NotImplementedException();
}

public readonly record struct SelectionBindingId(int Value);

public interface ISelectionBindingDefinition
{
    public SelectionBindingId Id { get; }
    public ISelectionConsumerDefinition Consumer { get; }
    public ISelectionProviderDefinition Provider { get; }
}

// providers grouped by provided slot
public readonly record struct SelectionSlotId(int Value);

public interface ISelectionSlotDefinition
{
    public SelectionSlotId Id { get; }
    public IKeyDefinition Key { get; }
    public IEnumerable<ISelectionProviderDefinition> Providers { get; }
    // public IEnumerable<ISelectionBindingDefinition> Bindings { get; }
}
public interface IBindingSide
{
    public IKeySelector KeySelector { get; }
    // public ISelectionKeyDefinition Key { get; }
}
public interface ISelectionProviderDefinition : IBindingSide
{
    public SelectionProviderType ProviderType { get; }
    // public ISelectionKeySelector KeySelector { get; }
}

public interface ISelectionConsumerDefinition : IBindingSide
{
    public SelectionConsumerType ConsumerType { get; }
    // public ISelectionKeySelector KeySelector { get; }
    public IInvalidationPolicy InvalidationPolicy { get; }
    public IFactSelectionField FactField { get; }
}

public interface IKeyDefinition
{
    public Type ClrType { get; }
    // Cached constructor info maybe, idk
    // public TKey Create(SelectionKeySelector<T, TKey> selector
}

public interface IKeySelector
{
    public FieldCollection Fields { get; }
    public IKeyDefinition KeyType { get; }
    // public TKey Get(FactAccessor<TFact> fact);
}

public sealed class FieldCollection : IReadOnlyList<IFieldModel>
{
    public IFieldModel this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<IFieldModel> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public interface IFactSelectionField
{
    public IFieldModel Field { get; }
    public bool IsRequired { get; }
    public Type ProviderType { get; }
}

public sealed class SelectionProviderTypeDefinitionCollection : IReadOnlyList<SelectionProviderType>
{
    public SelectionProviderType this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionProviderType> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionSlotDefinitionCollection : IReadOnlyList<ISelectionSlotDefinition>
{
    public ISelectionSlotDefinition this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<ISelectionSlotDefinition> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionBindingDefinitionCollection : IReadOnlyList<ISelectionBindingDefinition>
{
    public IEnumerable<ISelectionBindingDefinition> GetByProviderTypes(IEnumerable<FactTypeInfo> types) 
        => throw new NotImplementedException();
    public ISelectionBindingDefinition this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<ISelectionBindingDefinition> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public readonly record struct FactTypeId(int Value);

public sealed class SelectionProviderType
{
    public FactTypeInfo Type => throw new NotImplementedException();
    public FactTypeId Id  => throw new NotImplementedException();
}

public sealed class SelectionConsumerType
{
    public FactTypeInfo Type => throw new NotImplementedException();
    public FactTypeId Id  => throw new NotImplementedException();
}

public sealed class SelectionConsumerTypeCollection : IReadOnlyList<SelectionConsumerType>
{
    public SelectionConsumerType this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionConsumerType> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public interface IInvalidationPolicy
{
    public bool IsAlwaysInvalidated { get; }
    public bool IsInvalidatedOnAnyFieldChange { get; }
    // Might not have this if the check function itself is 
    public IEnumerable<IFieldModel> Fields { get; }
}

public interface IFieldModel
{
    Type ClrType { get; }
    string Path { get; }
    // string DbName { get; }
}

public enum FactCurrentness
{
    Current,
    Suspended,
    Stale,
    Retired, // applied to e.g. the rows
    Invalid,
}
