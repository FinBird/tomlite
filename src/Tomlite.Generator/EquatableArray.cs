using System.Collections;
using System.Collections.Generic;

namespace Tomlite.Generator
{
    /// <summary>
    /// Value-equal wrapper over an array so models flowing through incremental
    /// pipeline stages compare by content (the default array equality is by
    /// reference, which would defeat the pipeline's output caching).
    /// </summary>
    internal sealed class EquatableArray<T> : IReadOnlyList<T>
    {
        private readonly T[] _items;

        public EquatableArray(T[] items)
        {
            _items = items;
        }

        public int Count => _items.Length;

        public T this[int index] => _items[index];

        public bool Equals(EquatableArray<T>? other)
        {
            if (other is null || _items.Length != other._items.Length)
            {
                return false;
            }
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < _items.Length; i++)
            {
                if (!comparer.Equals(_items[i], other._items[i]))
                {
                    return false;
                }
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var comparer = EqualityComparer<T>.Default;
            unchecked
            {
                int hash = 17;
                foreach (var item in _items)
                {
                    hash = (hash * 31) + (comparer.GetHashCode(item!));
                }
                return hash;
            }
        }

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)_items).GetEnumerator();
    }
}
