using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>
/// The Negotiate handler needs <see cref="IConnectionItemsFeature"/> (Kestrel/IIS provide it per connection). TestServer
/// has no connections, so every request gets its own items bag – enough for the handler to answer with a challenge.
/// </summary>
internal sealed class ConnectionItemsStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Features.Set<IConnectionItemsFeature>(new ConnectionItems());
            return nextMiddleware(context);
        });
        next(app);
    };

    private sealed class ConnectionItems : IConnectionItemsFeature
    {
        public IDictionary<object, object?> Items { get; set; } = new ItemsDictionary();
    }

    /// <summary>Like Kestrel's connection items: the indexer returns <c>null</c> for missing keys.</summary>
    private sealed class ItemsDictionary : IDictionary<object, object?>
    {
        private readonly Dictionary<object, object?> _inner = [];

        public object? this[object key]
        {
            get => _inner.TryGetValue(key, out var value) ? value : null;
            set => _inner[key] = value;
        }

        public ICollection<object> Keys => _inner.Keys;

        public ICollection<object?> Values => _inner.Values;

        public int Count => _inner.Count;

        public bool IsReadOnly => false;

        public void Add(object key, object? value) => _inner.Add(key, value);

        public void Add(KeyValuePair<object, object?> item) => _inner.Add(item.Key, item.Value);

        public void Clear() => _inner.Clear();

        public bool Contains(KeyValuePair<object, object?> item) => ((ICollection<KeyValuePair<object, object?>>)_inner).Contains(item);

        public bool ContainsKey(object key) => _inner.ContainsKey(key);

        public void CopyTo(KeyValuePair<object, object?>[] array, int arrayIndex) =>
            ((ICollection<KeyValuePair<object, object?>>)_inner).CopyTo(array, arrayIndex);

        public IEnumerator<KeyValuePair<object, object?>> GetEnumerator() => _inner.GetEnumerator();

        public bool Remove(object key) => _inner.Remove(key);

        public bool Remove(KeyValuePair<object, object?> item) => ((ICollection<KeyValuePair<object, object?>>)_inner).Remove(item);

        public bool TryGetValue(object key, [MaybeNullWhen(false)] out object? value) => _inner.TryGetValue(key, out value);

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
