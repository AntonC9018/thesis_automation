using System.Collections.Immutable;

namespace FactDatabase;

public enum FactCurrentness
{
    // The latest fact with a given natural key.
    Current,
    // Another current fact exists with the same natural key.
    Superceded,
    // A dependency is missing but could come back.
    Suspended,
    // Must be reprocessed.
    // Dependencies have been confirmed to have changed.
    // After that is resolved, this fact will become current.
    Stale, 
    // One or more dependencies are stale, 
    // but this fact is not directly confirmed to be stale yet.
    PotentiallyStale,
    // A dependency is permanently missing.
    // The fact is not restorable.
    // All dependent facts are automatically retired as well.
    Retired, 
    Invalid,
}

public readonly record struct RetiredKeyBatch<TKey>(
    IEnumerable<TKey> Keys);

public interface IFactSuspender
{
    // First, send a db request that edits all facts recursively in the db.
    // Second, modify the state of all facts that are loaded in memory.
    public Task SuspendKeys<TKeyComponent>(
        TaskExecutionContext context,
        FactDb factDb,
        SuspensionCauseTag causeTag,
        IEnumerable<TKeyComponent> batch);
}

file readonly struct PreviousSuspensionLevel(
    SuspensionPlanBuilder _builder)
{
    public Enumerator GetEnumerator() => new(_builder);
    public struct Enumerator(
        SuspensionPlanBuilder _builder)
    {
        private int _current = _builder._previousLevelStart - 1;
        private readonly int _endExclusive = _builder._items.Count;

        public bool MoveNext()
        {
            _current++;
            if (_current >= _endExclusive)
            {
                return false;
            }
            return true;
        }
        public readonly SuspensionItem Current => _builder._items[_current];
    }
}

file struct SuspensionPlanBuilder(
    ImmutableArray<InitialSuspensionItem> _initial)
{
    internal readonly ImmutableArray<SuspensionItem>.Builder _items = 
        ImmutableArray.CreateBuilder<SuspensionItem>();
    internal int _previousLevelStart;

    public PreviousSuspensionLevel EndLevel()
    {
        var ret = new PreviousSuspensionLevel(this);
        _previousLevelStart = _items.Count;
        return ret;
    }
    public void Add(SuspensionCauseTag causeTag, ISelectionBindingDefinition binding) 
        => _items.Add(new(causeTag, binding));
    public bool AddedAnythingThisLevel => _previousLevelStart > _items.Count;

    public SuspensionPlan Build()
    {
        return new(
            _items.DrainToImmutable(),
            _initial);
    }
}

public readonly record struct SuspensionCauseTag(string Value);
public readonly record struct SuspensionItem(
    SuspensionCauseTag CauseTag,
    ISelectionBindingDefinition Binding);
public readonly record struct SuspensionLevel(
    ImmutableArray<SuspensionItem> Values);
public readonly record struct InitialSuspensionItem(
    FactTypeInfo Type,
    IFieldModel AffectedField);

public readonly record struct SuspensionPlan(
    ImmutableArray<SuspensionItem> CascadedItems,
    ImmutableArray<InitialSuspensionItem> InitialLevel);

public sealed class FactSuspender : IFactSuspender
{
    // TODO: Should cache this in a singleton store
    private SuspensionPlan CreatePlan(
        FactDbModel model,
        Type keyComponentType)
    {
        var firstAffected = model.FactTypes.Select(
            x => new InitialSuspensionItem(Type: x, AffectedField: x.NaturalKey.Fields.FirstOrDefault(
                    f => f.ClrType == keyComponentType)!))
            .Where(x => x.AffectedField != null)
            .ToImmutableArray();
        if (firstAffected.Length == 0)
        {
            throw new InvalidOperationException("No fact type would ever get affected by this!");
        }
        var planBuilder = new SuspensionPlanBuilder(firstAffected);
        var firstAffectedFactTypes = firstAffected.Select(x => x.Type).ToHashSet();

        // Optionals are processed normally.
        var alreadyIncludedBindings = new HashSet<ISelectionBindingDefinition>();
        var allBindings = model.Bindings;
        {
            foreach (var b in allBindings)
            {
                if (!firstAffectedFactTypes.Contains(b.Provider.ProviderType.Type))
                {
                    continue;
                }
                if (alreadyIncludedBindings.Add(b))
                {
                    planBuilder.Add(new("suspended-by-key"), b);
                }
            }
            if (!planBuilder.AddedAnythingThisLevel)
            {
                return planBuilder.Build();
            }
        }

        while (true)
        {
            var previousLevel = planBuilder.EndLevel();
            var consumerTypes = new HashSet<FactTypeInfo>();
            foreach (var it in previousLevel)
            {
                consumerTypes.Add(it.Binding.Consumer.ConsumerType.Type);
            }

            foreach (var b in allBindings.GetByProviderTypes(consumerTypes))
            {
                if (!alreadyIncludedBindings.Add(b))
                {
                    continue;
                }
                planBuilder.Add(new("provider-suspended-cascade"), b);
            }
            if (!planBuilder.AddedAnythingThisLevel)
            {
                break;
            }
        }

        return planBuilder.Build();
    }

    public async Task SuspendKeys<TKeyComponent>(
        TaskExecutionContext context,
        FactDb factDb,
        SuspensionCauseTag suspensionCauseTag,
        IEnumerable<TKeyComponent> batch)
    {
        var plan = CreatePlan(factDb.Model, typeof(TKeyComponent));
        _ = plan;
        
            /*
        TODO: This should be put in a temp table, don't store causes that aren't used.
        TODO: Remove causes that aren't referenced after suspensions are lifted.
        TODO: Maybe just store the cause inline? I guess that makes more sense.
        function insert_suspension_causes(keys, tag)
        {
            return SELECT key..., id FROM (
                BULK INSERT INTO fact_suspension_cause(key_removed, tag, created_at)
                VALUES keys AS key..., tag, current_time)
        }


        var initialSuspensionCauses = insert_suspension_causes(
            $encode($batch),
            $suspensionCauseTag);

        CREATE TEMP TABLE current_suspended(ord, fact_id, cause_id);

        -- First level:
        CREATE TEMP TABLE new_suspended(ord, fact_id, cause_id, fact_type_id);

        foreach (var $initial in $plan.InitialLevel[i])
        INSERT INTO new_suspension(fact_id, cause_id, fact_type_id)
        SELECT fact.id AS fact_id, suspension_causes.id AS cause_id 
            FROM $initial.Type as fact
        CROSS JOIN (SELECT fact_type_id FROM $initial.Type.Id)
        INNER JOIN new_suspension_causes AS suspension_causes
            ON suspension_causes.key... = $key_selector(fact)
        INNER JOIN fact_status
            ON fact.id = fact_status.fact_id
        WHERE fact_status.status in ('current', 'suspended')
        LEFT JOIN fact_suspensions
            ON fact_suspensions.id = fact_id AND fact_suspensions.cause_id = cause_id
        WHERE fact_suspensions.id = NULL;

        INSERT INTO fact_suspension(fact_id, cause_id)
        SELECT fact_id, cause_id FROM new_suspended       

        -- TODO: 
        -- cascadedItems should be a graph instead, 
        -- we should store some way
        -- this is really complicated and needs more time.
        $foreach (var item in $cascadedItems)
        {
            -- 1. get affected consumer's binding id, key selector, fact_type_id
            -- 2. get provider key selector, fact_type_id
            -- 3. join on keys
            -- 4. add new missing causes to the cause table (binding id included in the cause, maybe?)
            -- 5. add suspensions to new_suspended which are missing for the consumer
            -- 6. 
        }
        
        -- After all that, update status.
        -- go through each added suspension, modify state of fact to suspended.
        */
        
        return;
    }
}

// Should probably be in a single thing: Restored + Suspended + Retired + New at once?
public sealed class FactRestorer
{
    // How do we know the full key has been restored when a part is restored?
    public async Task RestoreFacts<TKeyComponent>(
        TaskExecutionContext context,
        FactDb factDb,
        IEnumerable<TKeyComponent> keyComponents)
    {
        // 1. Find involved bindings.
        // 2. Run query that removes causes with the given key components mentioned for all involved bingings.
        // 3. Recompute currentness.
    }
}

/*
   1. FactId of Dependency marked retired/suspended/stale/superceded/potentiallyStale
   Rules: 
   dependency fact status -> dependent fact status
   retired -> retired
   suspended -> suspended
   stale -> dependency stale
   superseded -> stale
   When dependency updates, we store the "dependency-update" status effect here.
   so it has to mention the dependency fact id in this case.

   NOTES ON superseded -> stale:
   Invalidation policy comes into play here:
   * ALWAYS - we could mark it as definitely needing recomputation. 
   * ON FIELDS - if fields didn't change, don't mark it as stale (keep the current state).
               - if they did, mark it as stale.
   So stale just means "needs recomputation".
   Note that we still need to mention the fact that we've handled that status update,
   so future healing attempts don't force a recomputation here.
   This info basically only makes sense for staleness.
   We probably want a flag telling if the state update is still applicable.
   And we want to add a procedural resolution cause for a field of a fact that
   says it resolved the staleness status of the fact by rerouting the new fact id to whatever the new one is.
   And the new one is going to come from the db.
   
   Another thing: 
   if a second consecutive supersession of a dependency fact exists, 
   the second one probably must close the state update for the first one 
   and add itself to the status update of the dependant.
   This can be done by looking for all state updates of the fact a given fact is superseding
   where the previous fact is the superseded fact.
   
   Another thing:
   When doing the healing procedure for a retired fact,
   I guess we could just apply the update of the current fact for the slot required by the dependent.
   This should be a separate state update type I guess, because it's not supersession, ig it's going
   to be just called recovery.
   Maybe we want to not have events registered for suspensions either?
   It doesn't really help if we have the healing procedure.

   2. Key component of a natural key is retired/suspended/restored
   retired -> retired
   suspended -> suspended
   restored -> previous suspension removal update, fact potentially becomes current
   
   3. Whole natural key is retired/suspended -- example? idk does this make sense even?
   4. Manually set to recompute / manually retired
   eligible choices: retired, suspended (directly, not by key), stale (manual cause)

   Updates on each:
   1. Fact id of dependency marked X
   Assert there's no record of self changing due to this change.
   If dependency is superseded
   Add F(X) to self with cause referencing the dependencies' cause.
   Cascade to all dependents, rerunning same logic for self as the dependency.
   Update own effective status.
   2. Key component of a natural key marked X.
   Assert there's no record of self changing due to this change.
   if X == retired/suspended {
       Add X to self with key update cause (exists).
   } else (X == restored) {
       Add restore event (maybe referencing the suspension event?)
   }
   3. N/A
   4. Manually set to stale / retired
   Add a manual cause to disambiguate this with actual retirement because of a dependency.
   Call procedure 1 on the dependents.


   Possible **causes** (not status change payloads):

   1. Dependency fact changed: 
   - if X == retired/suspended/stale/dependency stale: dependency_fact_id, dependency_status_change=X
   - if X == superseded: previous_dependency_fact_id, new_dependency_fact_id
   - (maybe allow manually doing these?)
   
   2. Key component of a natural key marked X.
   - encoded_key, key_type_id, key_component_type_id, status_change

   3. N/A
   4. Manually set to stale / retired.
   - dependent_fact_id, status_change

    
   Status change payloads:
   1. Dependency fact changed:
   - if X = retired/suspended/stale/dependency stale:
     cause_id, could skip the status change because could recompute it, but otherwise, like on the diagram.
   - if X = superseded: cause_id
   - if staleness resolution: cause_id, the new dependency can be queried from here, because that cause
     always has the new dependency fact id.

   2. Key component of a natural key marked X:
   - cause_id
   3. N/A
   4. Manually set to stale / retired.
   - 

   Another table with resolutions:
   - resolved_event_id, resolution_event_id?


   Example:
   Dependency superseded, the field selection didn't change, single event is added, 
   resolution table has not resolution event,
   but since it has a row with that resolved event,
   it counts as resolved.
   The dependent and its dependents are never made stale,
   because the field selection didn't change,
   but there is a resolved event.
   The resolution event is required to block healing events from adding it.

   Dependency superseded, the invalidation policy says to always update.
   It's just marked as stale.

   Dependency superseded, field selection did change.
   Resolution event is not added.
   
   If we want to support retire undo, need to add healing, which reapplies all changes,
   because it's going to ignore retired and superseded entries automatically
   not going to add updates for them.

   CREATE TABLE fact_status_events(
        id,
        fact_id,
        );

    CREATE TABLE fact_effective_status(
        fact_id,
        status FactCurrentness);

    CREATE TABLE causes(
        id,
        key_type_id,
        key_component_type_id,
        encoded_key,
        tag);
 */
