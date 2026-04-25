namespace Common;

public static class SiblingTracking
{
    extension(VisitationContextData data)
    {
        public void AddSiblingTracking()
        {
            data.Add(Key, new());
        }

        public IRichTextNode? GetSibling()
        {
            return data.Get(Key).Current;
        }
    }

    extension(RichTextVisitationMapBuilder builder)
    {
        public RichTextVisitationMapBuilder AddSiblingTracking()
        {
            return builder.Each(next => (node, c) =>
            {
                var siblingC = c.Data.Get(Key);
                var children = c.GetChildren(node);
                siblingC.Add(children);
                siblingC.Next();

                next(node, c);
            });
        }
    }


    private sealed class Context : List<IEnumerator<IRichTextNode>>
    {
        public IRichTextNode? Current
        {
            get
            {
                if (Count == 0)
                {
                    return null;
                }
                return this[^1].Current;
            }
        }
        public void Next()
        {
            while (true)
            {
                if (Count == 0)
                {
                    return;
                }

                var last = this[^1];
                if (!last.MoveNext())
                {
                    RemoveAt(Count - 1);
                }
            }
        }
    }
    private static Key<Context> Key => new(new(nameof(SiblingTracking)));
}