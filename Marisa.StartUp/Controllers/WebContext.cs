using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using WebContextStore = Marisa.Plugin.Shared.Util.WebContext;

namespace Marisa.StartUp.Controllers;

[ApiController]
[Route("Api/[controller]/[action]")]
public class WebContext : Controller
{
    public const int DefaultMaxEntries = 200;
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);

    private static readonly WebContextLruPool SharedPool = new(DefaultMaxEntries, DefaultTtl);

    private readonly WebContextLruPool _pool;

    public WebContext() : this(SharedPool)
    {
    }

    internal WebContext(WebContextLruPool pool)
    {
        _pool = pool;
    }

    public static WebContext CreateWithPool(WebContextLruPool pool) => new(pool);

    public static void ClearCache() => SharedPool.Clear();

    public static int CachedCount => SharedPool.Count;

    [HttpGet]
    [HttpGet("/Api/WebContext")]
    public IActionResult Get([FromQuery] Guid id, [FromQuery] string? name)
    {
        if (id == Guid.Empty)
        {
            return BadRequest(new { message = "Invalid context id" });
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return BadRequest(new { message = "Missing context name" });
        }

        var normalizedName = name.Trim();
        if (_pool.TryGet(id, normalizedName, out var cached))
        {
            return Content(cached, "text/plain; charset=utf-8");
        }

        object obj;
        try
        {
            obj = WebContextStore.Get(id, normalizedName);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Context not found or expired" });
        }

        var str = obj is string s ? s : JsonConvert.SerializeObject(obj);
        _pool.Set(id, normalizedName, str);

        return Content(str, "text/plain; charset=utf-8");
    }
}

public sealed class WebContextLruPool
{
    private readonly record struct CacheKey(Guid Id, string Name);

    private sealed class CacheEntry
    {
        public required CacheKey Key { get; init; }
        public required string Value { get; set; }
        public required DateTimeOffset ExpiresAt { get; set; }
    }

    private readonly object _sync = new();
    private readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> _map = new();
    private readonly LinkedList<CacheEntry> _lru = new();
    private readonly int _maxEntries;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;

    public WebContextLruPool(
        int maxEntries = WebContext.DefaultMaxEntries,
        TimeSpan? ttl = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (maxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _maxEntries = maxEntries;
        _ttl = ttl ?? WebContext.DefaultTtl;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                PurgeExpiredLocked(_clock());
                return _map.Count;
            }
        }
    }

    public bool TryGet(Guid id, string name, out string value)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(name))
        {
            value = "";
            return false;
        }

        var key = new CacheKey(id, name);
        lock (_sync)
        {
            var now = _clock();
            if (!_map.TryGetValue(key, out var node))
            {
                value = "";
                return false;
            }

            if (node.Value.ExpiresAt <= now)
            {
                RemoveNodeLocked(node);
                value = "";
                return false;
            }

            // Refresh recency (MRU at head)
            if (!ReferenceEquals(_lru.First, node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }

            value = node.Value.Value;
            return true;
        }
    }

    public void Set(Guid id, string name, string value)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var key = new CacheKey(id, name);
        lock (_sync)
        {
            var now = _clock();
            PurgeExpiredLocked(now);

            var expiresAt = now + _ttl;
            if (_map.TryGetValue(key, out var existing))
            {
                existing.Value.Value = value;
                existing.Value.ExpiresAt = expiresAt;
                if (!ReferenceEquals(_lru.First, existing))
                {
                    _lru.Remove(existing);
                    _lru.AddFirst(existing);
                }
                return;
            }

            while (_map.Count >= _maxEntries && _lru.Last is not null)
            {
                RemoveNodeLocked(_lru.Last);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry
            {
                Key = key,
                Value = value,
                ExpiresAt = expiresAt
            });
            _lru.AddFirst(node);
            _map[key] = node;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _map.Clear();
            _lru.Clear();
        }
    }

    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        var current = _lru.Last;
        while (current is not null)
        {
            var prev = current.Previous;
            if (current.Value.ExpiresAt <= now)
            {
                RemoveNodeLocked(current);
            }
            current = prev;
        }
    }

    private void RemoveNodeLocked(LinkedListNode<CacheEntry> node)
    {
        _lru.Remove(node);
        _map.Remove(node.Value.Key);
    }
}
