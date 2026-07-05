namespace FactDatabase;

public static class Functionality
{
    private static Task<IEnumerable<FactId>> InvalidateFacts<TNewFact>(
        TaskExecutionContext context,
        FactDb db,
        IEnumerable<FactId> newFacts)
    {
        // 2. Find facts with the same type that depend on the same set of facts in the db?
        var selections = db.Model.GetProvidedSelections<TNewFact>();
        foreach (var selection in selections)
        {
            var dependentTypes = selections.GetDependentTypes();
        }



        // 3. Get dependents of the updated facts.
        // 4. Pull them from the database.
        // 5. Get previous hash for each (stored in a field)
        // 6. Compute the new hash for each. 
        //    We have the database model that stores the properties that give you the ids.
        //    We just need to pass the new overriden ids in place of old ones in the function 
        //    that computes the hash for that field.
        //    Note that this is not available in the db.
        // 7. Compare old hash to new hash, return the facts that didn't match.
    }

    // Assumes new facts are already in
    // Return invalidated facts
    public static Task<IEnumerable<FactId>> InvalidateFacts(
        TaskExecutionContext context,
        FactDb db)
    {
        // 1. Get dependencies of updated facts
        var newFacts = db.GetNewFacts();
        foreach (var newFact in newFacts)
        {
        }


    }
}
