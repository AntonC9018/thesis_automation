namespace Common;

public static class ListExtensions
{
    extension<T>(List<T> self)
    {
        public void SortBy<Key>(Func<T, Key> value)
            where Key : IComparable<Key>
        {
            self.Sort((a, b) => value(a).CompareTo(value(b)));
        }
    }
}
