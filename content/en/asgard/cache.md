---
title: "Practical Redis caching"
description: "Configure the current Redis cache, implement source reads and TTL, invalidate after writes and diagnose failures"
order: 52
section: "Development"
---

A cache accelerates data that can be rebuilt; the database or another authoritative source retains business data. This guide extends the [complete CRUD API](/en/asgard/docs/api-development/) with a DTO cache and explains hits, disabled caching, invalidation and Redis failures.

**Baseline: Asgard 6.0.2; reviewed 2026-10-09.** Business caching is a single Redis layer through `IAsgardCache`, with no runtime memory fallback. Internal OIDC Discovery/JWKS memory caches are a separate path.

## 1. Configure Redis

Prepare an accessible Redis service and replace the application's `caching` YAML node:

```yaml
caching:
  enabled: true
  redis:
    connectionString: "localhost:6379"
    instanceName: "Notes:Dev:"
    database: 0
    defaultExpirationMinutes: 30
    connectTimeout: 5000
    syncTimeout: 5000
    asyncTimeout: 5000
    retryCount: 3
    retryIntervalMilliseconds: 1000
    allowAdmin: false
    ssl: false
```

This configuration is for local development. Remote deployments follow the Redis service's TLS and account requirements. Inject passwords through secure environment or configuration systems rather than documents, code or commits.

| Setting | Unit and effect |
| --- | --- |
| `enabled` | Defaults to false; no Redis connection when disabled |
| `instanceName` | Application prefix added to every key; separate environments with distinct prefixes |
| `database` | 0–15, default 0; also respect the actual Redis deployment's constraints |
| `defaultExpirationMinutes` | Minutes, default 30, must be positive |
| `connectTimeout` / `syncTimeout` / `asyncTimeout` | Milliseconds, default 5000, must be positive |
| `retryCount` | Connection retry setting, default 3, nonnegative |
| `retryIntervalMilliseconds` | Connection recovery interval, default 1000, positive |

Connection retry settings do not promise that every business command runs that many times. When enabled, the host establishes a connection and reads a health-probe key. Unavailable Redis fails initialization instead of activating a no-op cache automatically.

## 2. Distinguish hits, disabled caching and errors

| Situation | Application behavior |
| --- | --- |
| Key exists | `GetAsync<T>` deserializes a snapshot |
| Key missing or expired | Returns the default value; usually null for reference types, so read the source |
| `caching.enabled: false` | Standard host injects a no-op `IAsgardCache`; reads miss and writes/deletes do nothing |
| Redis unavailable during enabled startup | Initialization fails; fix the connection or explicitly change deployment configuration |
| Redis command fails after startup | The exception reaches the caller rather than silently becoming a miss |

Reference models distinguish misses with null. A value type's default may be valid data, so use a wrapper model. A custom host using `context.Cache` must still consider nullability; this example directly injects the standard host's `IAsgardCache`.

## 3. Add a complete read/write wrapper

Create `Services/NoteSnapshotCache.cs`, reusing `NoteService`, `NoteInput` and `NoteDto` from the CRUD guide:

```csharp
using Asgard.Abstractions.Caching;

/// <summary>演示自定义 DTO 缓存；它与仓储内置实体缓存是独立的失效边界。</summary>
public sealed class NoteSnapshotCache(NoteService notes, IAsgardCache cache)
{
    /// <summary>缓存未命中或禁用时从业务数据源读取；不缓存不存在结果。</summary>
    public async Task<NoteDto?> GetAsync(string id, CancellationToken cancellationToken)
    {
        var key = Key(id);
        var cached = await cache.GetAsync<NoteDto>(key, cancellationToken);
        if (cached is not null) return cached;
        var note = await notes.GetAsync(id, cancellationToken);
        if (note is not null)
            await cache.SetAsync(key, note, TimeSpan.FromMinutes(2), cancellationToken);
        return note;
    }

    /// <summary>业务写入成功后失效自定义键；数据库已成功时不应盲目重放写入。</summary>
    public async Task<NoteDto?> UpdateAsync(string id, NoteInput input, CancellationToken cancellationToken)
    {
        var note = await notes.UpdateAsync(id, input, cancellationToken);
        await cache.RemoveAsync(Key(id), CancellationToken.None);
        return note;
    }

    /// <summary>物理删除后失效自定义键，即使记录原本不存在也清理旧快照。</summary>
    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        var deleted = await notes.DeleteAsync(id, cancellationToken);
        await cache.RemoveAsync(Key(id), CancellationToken.None);
        return deleted;
    }

    /// <summary>使用版本化前缀；本地便笺为普通实体，不包含租户或权限敏感数据。</summary>
    private static string Key(string id) => $"notes:detail:v1:{id}";
}
```

Add this to `NotesPlugin.OnConfigureServicesAsync`:

```csharp
context.Services.AddScoped<NoteSnapshotCache>();
```

Inject `NoteSnapshotCache snapshots` in the `NotesController` primary constructor. Switch GET to `snapshots.GetAsync`, PUT to `snapshots.UpdateAsync`, and DELETE to `snapshots.DeleteAsync`; keep POST on the original creation method. **Do not change only GET**, or writes can leave the custom DTO key stale.

This demonstrates custom snapshot-cache wiring. Framework repositories already cache single entities, so a second layer is usually unnecessary for a simple entity read. Expensive aggregate views or calculations are better candidates. Each cache owns its own invalidation rules.

The explicit TTL is two minutes and must be positive. `SetAsync(key, value, cancellationToken)` without a `TimeSpan` uses the YAML default minutes. TTL contributes to the permitted stale-data window; it does not replace invalidation after writes.

## 4. Design keys and invalidation

1. Include business type, model version and resource identity. The adapter already adds `instanceName`; do not repeat it in the business key.
2. Tenant/user DTO keys include the **server-validated** tenant, user and authorization scope. Authorize before reading snapshots; custom caches do not automatically enforce tenant isolation.
3. After a successful database write, delete affected detail, list and aggregate keys. Built-in repository entity invalidation does not clear your custom DTO/list keys.
4. In a database transaction, schedule custom invalidation after successful commit. This small example has no additional transaction and cannot be moved into an uncommitted transaction without review.
5. `RemoveByPrefixAsync("notes:list:", cancellationToken)` scans a literal prefix in the current namespace. It is neither atomic nor FLUSHDB; concurrent cache population can interleave with invalidation.

If invalidation fails, the database write may already have succeeded. Do not interpret a failed response as proof that the database was unchanged and repeat creation, charging or another nonrepeatable operation. Record the failure and repair invalidation. Stronger consistency requires business-versioned keys or a verified event/compensation design.

## 5. Verify these scenarios

| Scenario | Operation and acceptance |
| --- | --- |
| Caching disabled | Keep `enabled: false`; GET/PUT/DELETE still work through the real data source |
| First source read | Clear the example detail key; GET creates a snapshot with TTL near 120 seconds |
| Cache hit | A second GET returns the same DTO; instrumentation or a test double proves no additional source read |
| Update invalidation | GET then PUT; the next GET must return the new title |
| Delete invalidation | GET then DELETE; the next GET must return 404 |
| Expiration | Wait for TTL, then GET and obtain the database result again |
| Startup connection failure | Use isolated test configuration with an unreachable port; initialization must fail clearly |
| Runtime disconnection | Disconnect Redis in a disposable environment; errors remain observable and do not become false success |

This change compiled the example and checked the no-op-cache read/write path. Redis hit, expiry and disconnection scenarios above are deployment acceptance steps; compilation alone does not prove actual Redis behavior.

## Common problems

| Problem | Action |
| --- | --- |
| Old configuration rejected | Remove `caching.memory`, `caching.redis.enabled` and `fallbackToMemoryCache`; migration guards reject these keys even when false or null |
| Startup waiting on connection | Check DNS, port, firewall, TLS, account permissions and timeouts; longer timeouts cannot fix a wrong address |
| Environments share data | Separate `instanceName` and deployment namespaces; inspect whether connections target the same Redis |
| Occasional stale reads after updates | Check missing DTO/list invalidation and concurrent population; TTL does not provide linear consistency |
| Business fails when caching is off | Fix code that treats the cache as its sole source; a no-op cache is not a database |
| Plain string values are not visible | The adapter follows .NET distributed-cache storage format; raw Redis GET is not necessarily DTO JSON |

## Agent workflow and further reading

Agents load `asgard-cache` before changing configuration or business caching. Repository/transaction work also needs `asgard-database`, `asgard-repository-service-registration` and review with `asgard-backend-guard`. If an installed Skill differs from this reviewed baseline, follow current implementation and build/runtime evidence and report the discrepancy.

Continue with shared entity caching, tenant checks and units of work in [infrastructure boundaries](/en/asgard/docs/infrastructure/). The [configuration guide](/en/asgard/docs/configuration/) explains host loading and override precedence.

## Source evidence

- [Cache interface](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Caching/IAsgardCache.cs)
- [Configuration validation](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Caching/CacheConfig.cs)
- [Redis option defaults](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Caching/RedisCacheOptions.cs)
- [Initialization and failures](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Caching/CacheManager.cs)
- [Actual connection wiring](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Caching/RedisCacheConfigurator.cs)
- [Redis adapter](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Caching/RedisAsgardCache.cs)
