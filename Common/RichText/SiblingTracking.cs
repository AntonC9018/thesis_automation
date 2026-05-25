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
                siblingC.Next();

                var children = c.GetChildren(node);
                if (children.MoveNext())
                {
                    siblingC.Add(children);
                }

                next(node, c);
            });
        }
    }


    private sealed class Context : List<IEnumerator<IRichTextNode>>
    {
        public IRichTextNode? Current { get; private set; }

        public void Next()
        {
            while (true)
            {
                if (Count == 0)
                {
                    Current = null;
                    return;
                }

                var last = this[^1];
                if (!last.MoveNext())
                {
                    RemoveAt(Count - 1);
                    continue;
                }

                Current = last.Current;
                break;
            }
        }
    }
    private static Key<Context> Key => new(new(nameof(SiblingTracking)));
}