namespace Customer.Domain;

/// <summary>
/// ADR-015 scenario 7 (generics). A written generic parameter is never a repository symbol, so the
/// sites naming <c>TItem</c> are neither attempted nor reported (AC-76a); a reference that carries
/// generic arguments still resolves to the open type because the declared text is cut at the angle
/// bracket (AC-73d).
/// </summary>
/// <typeparam name="TItem">The cached item type.</typeparam>
public class TieredCache<TItem>
{
    private readonly TItem _fallback;

    /// <summary>Carries the fallback value the cache returns when nothing is stored.</summary>
    /// <param name="fallback">The fallback value.</param>
    public TieredCache(TItem fallback)
    {
        _fallback = fallback;
    }

    /// <summary>The fallback value carried in from the constructor.</summary>
    /// <returns>The fallback, when one was supplied.</returns>
    public TItem? Fallback() => _fallback;

    /// <summary>Tags an entry with a caller-supplied key type.</summary>
    /// <typeparam name="TKey">The key type (a method-level generic parameter).</typeparam>
    /// <param name="key">The key.</param>
    /// <returns>The same key.</returns>
    public TKey TagWith<TKey>(TKey key) => key;
}

/// <summary>
/// Names <see cref="TieredCache{TItem}"/> with a generic argument, which is the shape AC-73d requires:
/// the reference resolves to the open type, not to a invented closed-generic node.
/// </summary>
public class LoyaltyCache
{
    private readonly TieredCache<Customer> _cache;

    /// <summary>Injects the tiered cache.</summary>
    /// <param name="cache">The cache to read through.</param>
    public LoyaltyCache(TieredCache<Customer> cache)
    {
        _cache = cache;
    }

    /// <summary>Reads the fallback value through the cache.</summary>
    /// <returns>The fallback, when one exists.</returns>
    public Customer? Cached() => _cache.Fallback();

    /// <summary>Tags the cache with a string key, exercising a method-level generic call.</summary>
    /// <param name="key">The key to tag with.</param>
    /// <returns>The tagged key.</returns>
    public string Note(string key) => _cache.TagWith(key);
}
