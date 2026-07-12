using System.Collections;
using ScheduleLib.Helper;
using ScheduleLib.Helper.Helper;

namespace FactDatabase;

public sealed class GetDependentFactsQueryBuilder
{
    private TaskExecutionContext context;
    private FactDb db;

    public GetDependentFactsQueryBuilder(TaskExecutionContext context, FactDb db)
    {
        this.context = context;
        this.db = db;
    }

    public void AddKeySelector(
        SelectionConsumerType dependentType,
        object selector)
    {
        throw new NotImplementedException();
    }

    public QueryModel Build(TaskExecutionContext context)
    {
        throw new NotImplementedException();
    }

    public IQuerySelectionBuilder AddSelection(ISelection selection)
    {
        throw new NotImplementedException();
    }

    internal void AddSources(Type type, IEnumerable<FactId> enumerable)
    {
        throw new NotImplementedException();
    }

    public void AddSources(NewFactsReadCollection newFacts)
    {
        foreach (var type in newFacts.Types)
        {
            AddSources(type, newFacts.IdsByType(type));
        }
    }
}

public sealed class QueryModel
{
    // Some storage of keys
    // Mapping back to selections
    // Idk?
    public async Task<InvalidatedFactCollection> Run() => throw new NotImplementedException();
}

public readonly record struct ResolvedFact(
    IKeyDefinition KeyDefinition,
    ISelectionProviderDefinition ProviderDefinition,
    // SelectionKeyValue Key,
    OptionalFactId NewFactId);

public readonly record struct SelectionBindingChange(
    ISelectionBindingDefinition Binding);
    
public interface INewSelectionBinding
{
    public ISelectionBindingDefinition Definition { get; }
    public (OptionalFactId New, OptionalFactId Existing) GetProviders(FactId consumer);
}

public sealed class InvalidatedFactCollection : IEnumerable<FactId>
{
    public IEnumerable<INewSelectionBinding> Selections => throw new NotImplementedException();
    public IEnumerable<FactId> ForSelection(INewSelectionBinding selection) => throw new NotImplementedException();
    public IEnumerator<FactId> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public IEnumerable<FactId> NotIn(IEnumerable<FactId> x) => throw new NotImplementedException();
}

public interface IQuerySelectionBuilder
{
    public void AddSelectionBinding(ISelectionBindingDefinition binding);
}

public sealed class QuerySelectionBuilder<TFact, TKey>(FactDb _db) : IQuerySelectionBuilder
{
    public void AddKeySelector()
    {
        throw new NotImplementedException();
    }
}

public interface IFactLoader
{
    public Task Load(
        TaskExecutionContext context,
        FactDb db,
        Type factType,
        EnumBitArray<FactCurrentness> currentness);
    public Task Load(
        TaskExecutionContext context,
        FactDb db,
        IEnumerable<FactId> idsToLoad);
}

public static class Functionality
{
    private static async Task<InvalidatedFactCollection> LoadPotentiallyInvalidatedFacts(
        NewFactsReadCollection newFacts,
        TaskExecutionContext context,
        IFactLoader loader,
        FactDb db)
    {
        var selections = db.Model.GetProvidedSelections(newFacts.Types);

        var queryBuilder = new GetDependentFactsQueryBuilder(context, db);
        queryBuilder.AddSources(newFacts);

        foreach (var selection in selections)
        {
            var consumerFields = selection.Bindings;
            if (consumerFields.IsEmpty)
            {
                continue;
            }

            // This could be done in a myriad of ways, should minimize virtual calls in the end.
            var selectionBuilder = queryBuilder.AddSelection(selection);
            foreach (var consumerField in consumerFields)
            {
                var selector = consumerField.(selection);
                selectionBuilder.AddKeySelector(consumerField, selector);
            }
        }

        // This would be something like
        // 1. (foreach selector)
        //    new facts -> selector keys -> temp tables for the keys
        //
        // 2. (foreach provider_selector, consumer_selector) 
        //    (foreach consumer_provider_selector) -- all selectors that the consumer provides???
        //                                         -- or the natrual key? this needs examples...
        // 
        // SELECT TOP(consumer.id) FROM $consumer as consumer
        // -- Only invalidate the current facts? Is that correct?
        // -- GROUP BY $consumer_provider_selector(consumer)
        // -- ORDER BY DESCENDING consumer.created_at
        // INNER JOIN (
        //    SOMEHOW_SELECT_LATEST_RELEVANCY_ENTRIES ...)
        //    AS consumer_relevancy
        // ON consumer_relevancy.fact_id = consumer.id
        // WHERE consumer_relevancy == CURRENT
        // --
        // LEFT JOIN $provider AS previous_provider 
        // ON previous_provider.id = consumer.provider_id 
        // -- this only keeps the matching keys
        // INNER JOIN $temp_table_with_new_selector_keys as new_selector_key
        // ON $consumer_key_selector(consumer) = new_selector_key
        // --
        // LEFT JOIN (
        //     SELECT TOP(*) FROM $provider as provider
        //     GROUP BY $provider_selector(provider)
        //     ORDER BY DESCENDING provider.created_at) AS current_provider
        // WHERE $provider_selector(current_provider) = $consumer_selector(consumer)
        // WHERE previous_provider.id != current_provider.id
        // 
        // 3. Merge all the ids we got into one or by type idk and order by fact_id.
        // 4. Also make sure the dependencies are loaded up to the needed level.
        var query = queryBuilder.Build(context);

        var invalidatedFacts = await query.Run();

        // Instead of doing this could have a db temp table with 
        // the ids currently loaded in the application.
        var loadedFacts = db.GetLoadedFacts();
        var notLoadedFacts = invalidatedFacts.NotIn(loadedFacts);

        await loader.Load(context, db, notLoadedFacts);
        return invalidatedFacts;
    }

    // Assumes new facts are already in
    // Return invalidated facts
    public static async Task<IEnumerable<FactId>> InvalidateFacts(
        TaskExecutionContext context,
        IFactLoader loader,
        FactDb db)
    {
        // Then:
        // 1. Fields that actually invalidate them are checked against the previous dependencies.
        // 2. 

        // 5. Get previous hash for each (stored in a field)
        // 6. Compute the new hash for each. 
        //    We have the database model that stores the properties that give you the ids.
        //    We just need to pass the new overriden ids in place of old ones in the function 
        //    that computes the hash for that field.
        //    Note that this is not available in the db.
        // 7. Compare old hash to new hash, return the facts that didn't match.

        // TODO: We probably won't do this for all types, but for one type at a time.
        var newFacts = db.GetNewFacts();
        var potentiallyInvalidatedFacts = await LoadPotentiallyInvalidatedFacts(
            newFacts,
            context,
            loader,
            db);

        Dictionary<FactId, HashBuilder> _newHashes = new();
        foreach (var invalidatedId in potentiallyInvalidatedFacts)
        {
            _newHashes.Add(invalidatedId, new());
        }

        HashSet<FactId> actuallyInvalidatedFacts = new();

        // Here we're checking if any of the provider fields changed in the new provider.
        // TODO: Could this be done in the db rather than here?
        // Could this lead to multiple consumers being updated in a different way?
        foreach (var selection in potentiallyInvalidatedFacts.Selections)
        {
            var potentiallyInvalidatedFactsForSelection = potentiallyInvalidatedFacts.ForSelection(selection);
            var fieldSelector = selection.GetFieldSetSelector();

            foreach (var potentiallyInvalidatedId in potentiallyInvalidatedFactsForSelection)
            {
                // Instead, could construct the hash and check it against the stored dependency hash.
                var providers = selection.GetProviders(potentiallyInvalidatedId);
                if (providers.New == providers.Existing)
                {
                    continue;
                }

                // This should be under a generic
                bool selectionTheSame = IsSelectionEqual(
                    db,
                    fieldSelector,
                    providers);
                // Could also have this return the list of changed fields.
                if (!selectionTheSame)
                {
                    actuallyInvalidatedFacts.Add(potentiallyInvalidatedId);
                }
            }
        }

        // TODO:
        // Create new facts for one that did not effectively change 
        // with just the fact ids pointing at the new facts that superseded them.

        return actuallyInvalidatedFacts;
    }

    private static bool IsSelectionEqual(
        FactDb db,
        IInvalidationPolicy fieldSelector,
        (OptionalFactId New, OptionalFactId Existing) providers)
    {
        if (providers.New.HasValue != providers.Existing.HasValue)
        {
            return false;
        }
        var new_ = db.Get(providers.New.Value);
        var old_ = db.Get(providers.Existing.Value);
        
        if (fieldSelector.IsAlwaysInvalidated)
        {
            return false;
        }
        if (fieldSelector.IsInvalidatedOnAnyFieldChange)
        {
            if (new_.CommonData.FullContentHash != old_.CommonData.FullContentHash)
            {
                return false;
            }
        }

        // Dumb implementation: (should go into a concrete impl ideally)
        // foreach (var field in fieldSelector)
        // {
        //     if (field.Get(providers.New) != field.Get(providers.Existing))
        //     {
        //         return false;
        //     }
        // }
        return true;

        throw new NotImplementedException();
    }
}

