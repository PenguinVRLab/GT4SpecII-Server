using System.Collections.Concurrent;

namespace Horizon.MUM
{
    /// <summary>
    /// GT4SpecII-Server (session security): the client, game, party and clan lookups were plain
    /// Dictionaries written from several threads (the login continuation is not awaited by the tick), so concurrent
    /// writes could lose entries or throw. This is a ConcurrentDictionary that keeps the Dictionary calls the existing
    /// code uses (Add throws on a duplicate key, Remove by key), plus RemoveIfSame: remove a key only while it still
    /// points to that object, so one session ending (or a duplicate being refused) never removes another live session's
    /// entries.
    /// </summary>
    public sealed class SafeDict<TKey, TValue> : ConcurrentDictionary<TKey, TValue> where TKey : notnull
    {
        public void Add(TKey key, TValue value)
        {
            if (!TryAdd(key, value))
                throw new ArgumentException($"An item with the same key has already been added. Key: {key}");
        }

        public bool Remove(TKey key) => TryRemove(key, out _);

        public bool Remove(TKey key, out TValue value) => TryRemove(key, out value!);

        public bool RemoveIfSame(TKey key, TValue value) => TryRemove(new KeyValuePair<TKey, TValue>(key, value));
    }
}
