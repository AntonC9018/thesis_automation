using System.Collections;

namespace FactDatabase;


public sealed class FactDbModel
{
    public IEnumerable<FactId> GetNewFacts() => throw new NotImplementedException();
    public SelectionDefinitionCollection GetProvidedSelections(IEnumerable<Type> types) 
        => throw new NotImplementedException();
}

public interface ISelectorDefinition
{
}

public sealed class SelectionDefinitionCollection : IReadOnlyList<SelectionDefinition>
{
    public SelectionDefinition this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionDefinition> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionDefinition
{
    public SelectionProviderTypeCollection ProviderTypes => throw new NotImplementedException();
    public SelectionConsumerTypeCollection ConsumerTypes => throw new NotImplementedException();
    public SelectionConsumerFieldCollection ConsumerFields => throw new NotImplementedException();

    internal Lookup CreateLookup()
    {
        throw new NotImplementedException();
    }
}

public interface ISelectionBindingDefinition
{
    public SelectionDefinition SelectionDefinition { get; }
    public ISelectionConsumerDefinition Consumer { get; }
    public ISelectionProviderDefinition Provider { get; }
}

public interface ISelectionProviderDefinition
{
    public SelectionProviderType Type { get; }
    public ISelectionKeySelector KeySelector { get; }
}
public interface ISelectionConsumerDefinition
{
    public SelectionConsumerType Type { get; }
    public ISelectionKeySelector KeySelector { get; }
    public IDependencyFieldSet DependencyFields { get; }
    public IFactSelectionField FactField { get; }
}

public interface ISelectionKeySelector
{
    public FieldCollection Fields { get; }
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

public sealed class Lookup
{
}

public sealed class SelectionProviderTypeCollection : IReadOnlyList<SelectionProviderType>
{
    public SelectionProviderType this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionProviderType> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionConsumerFieldCollection : IReadOnlyList<ISelectionBindingDefinition>
{
    public ISelectionBindingDefinition this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<ISelectionBindingDefinition> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class SelectionProviderType
{
    public Type ClrType => throw new NotImplementedException();
}

public sealed class SelectionConsumerType
{
    public Type ClrType => throw new NotImplementedException();
}

public sealed class SelectionConsumerTypeCollection : IReadOnlyList<SelectionConsumerType>
{
    public SelectionConsumerType this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionConsumerType> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

