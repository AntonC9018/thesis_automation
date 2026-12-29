using FactsLibTrial.Pipeline;

namespace FactsLibTrial.Matching;

/// <summary>Decides whose the pages of one scan are.</summary>
public static class PageAssignment
{
    /// <summary>
    /// If the names in the scan fit only one student, all its forms are theirs, like in the old code.
    /// Otherwise a form without a name is of the student before it, unless they already have such a
    /// form. Then it is of the next one. A form whose name does not fit one student clearly is left
    /// out.
    /// </summary>
    /// <param name="pages">In the order of the scan.</param>
    public static PageOwner[] Assign(PageContent[] pages, StudentMatcher matcher)
    {
        var named = pages
            .Select(x => x.Name is null ? null : matcher.Find(x.Name))
            .ToArray();
        if (named.OfType<Guid>().Distinct().ToArray() is [var onlyStudent])
        {
            return
            [
                .. pages
                    .Where(x => x.Kind != FormKind.None)
                    .Select(x => new PageOwner(x.Page, onlyStudent)),
            ];
        }

        var taken = new HashSet<(Guid Student, FormKind Kind)>();
        foreach (var (page, student) in pages.Zip(named))
        {
            if (student is { } id)
            {
                taken.Add((id, page.Kind));
            }
        }

        var owners = new List<PageOwner>();
        Guid? previous = null;
        for (int i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            if (page.Kind == FormKind.None)
            {
                continue;
            }
            var owner = named[i];
            if (page.Name is null)
            {
                var next = named.Skip(i).FirstOrDefault(x => x is not null);
                owner = Take(previous, page.Kind) ?? Take(next, page.Kind);
            }
            if (owner is { } found)
            {
                owners.Add(new(page.Page, found));
                previous = found;
            }
        }
        return [.. owners];

        Guid? Take(Guid? student, FormKind kind)
        {
            return student is { } id && taken.Add((id, kind)) ? id : null;
        }
    }
}
