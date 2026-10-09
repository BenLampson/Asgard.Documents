---
title: "Redis 缓存实战"
description: "配置当前 Redis 缓存，完成回源、TTL、写后失效及故障诊断"
order: 52
section: "开发指南"
---

缓存用于加速可重建的数据，真实业务数据仍保存在数据库或其他权威数据源。这一篇接着[完整 CRUD API](/zh/asgard/docs/api-development/)增加 DTO 缓存，说明缓存命中、模块关闭、写后失效和 Redis 故障时分别发生什么。

**基线：Asgard 6.0.2；核验日期：2026-10-09。** 当前业务缓存是 Redis 单层缓存，接口为 `IAsgardCache`。没有运行期内存回退；OIDC Discovery/JWKS 的内部内存缓存是另一条链路。

## 1. 配置 Redis

准备可访问的 Redis，替换应用 YAML 中的 `caching` 节点：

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

这个配置只面向本地开发。远程部署按 Redis 服务的 TLS 与账户要求配置，密码通过安全环境或配置系统注入，不写进文档、代码和提交。

| 配置 | 单位与效果 |
| --- | --- |
| `enabled` | 默认 false；关闭时不连接 Redis |
| `instanceName` | 自动加入所有键的应用前缀；不同环境使用不同前缀 |
| `database` | 0–15，默认 0；同时满足实际 Redis 部署的限制 |
| `defaultExpirationMinutes` | 分钟，默认 30，必须大于零 |
| `connectTimeout` / `syncTimeout` / `asyncTimeout` | 毫秒，默认 5000，必须大于零 |
| `retryCount` | 连接重试参数，默认 3，不能为负数 |
| `retryIntervalMilliseconds` | 连接恢复策略间隔，默认 1000，必须大于零 |

连接重试参数不等于每次业务命令都会按这个次数重新执行。启用时宿主会建立连接并实际读取健康探测键；Redis 不可用会让初始化失败，而不是自动进入空缓存模式。

## 2. 理解命中、关闭和错误

| 情况 | 应用行为 |
| --- | --- |
| 键存在 | `GetAsync<T>` 反序列化返回快照 |
| 键不存在或过期 | 返回默认值；引用类型通常为 null，业务回源 |
| `caching.enabled: false` | 标准宿主注入空 `IAsgardCache`，读取未命中、写入与删除无操作 |
| 启用但启动时 Redis 不可用 | 初始化失败，需要修复连接或明确修改部署配置 |
| 启动后 Redis 命令失败 | 异常向调用方传播，不被静默当作未命中 |

引用类型缓存能直接用 null 区分未命中；值类型的默认值可能就是合法数据，应使用包装模型。自定义宿主通过 `context.Cache` 获取能力时仍需考虑可空性；本例直接注入标准宿主注册的 `IAsgardCache`。

## 3. 添加完整的读写封装

创建 `Services/NoteSnapshotCache.cs`。它复用 CRUD 指南中的 `NoteService`、`NoteInput` 和 `NoteDto`：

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

在 `NotesPlugin.OnConfigureServicesAsync` 中加入：

```csharp
context.Services.AddScoped<NoteSnapshotCache>();
```

在 `NotesController` 主构造函数中再注入 `NoteSnapshotCache snapshots`；GET 改调用 `snapshots.GetAsync`，PUT 改调用 `snapshots.UpdateAsync`，DELETE 改调用 `snapshots.DeleteAsync`，POST 保留原来的创建调用。**不要只替换 GET**，否则写入后自定义 DTO 键可能继续返回旧值。

这是演示自定义快照缓存的接线方式。框架仓储本身已有单实体缓存，单纯读取一条实体通常不必再叠加一层；真实业务更适合缓存昂贵的聚合视图或计算结果。不同缓存各自拥有明确失效规则。

显式 TTL 是两分钟，并且必须大于零。不传 `TimeSpan` 的 `SetAsync(key, value, cancellationToken)` 使用 YAML 中的默认分钟数。TTL 是陈旧数据上限的一部分，不能代替写后失效。

## 4. 设计键与失效

1. 键包含业务类型、模型版本和资源标识。`instanceName` 已由适配器添加，不要在业务键中再重复它。
2. 租户或用户相关 DTO 键必须加入**服务端验证过的**租户/用户/权限范围；授权在读取快照前执行。自定义缓存不会自动替你实现租户隔离。
3. 写入数据库成功后再删除受影响的详情、列表和聚合键。仓储内置实体失效不等于你的 DTO 和列表键已被清理。
4. 数据库事务中的自定义失效应安排在成功提交后；这个小例子没有额外事务，不能直接把方法搬进未提交事务后就认定正确。
5. `RemoveByPrefixAsync("notes:list:", cancellationToken)` 按当前命名空间中的字面前缀扫描；不是原子删除，也不是 FLUSHDB。并发回填仍可能与失效交错。

缓存失效失败时，数据库可能已经写入成功。不能把失败响应当作“数据库没写”，再次重复创建、扣款或其他不可重复操作。记录这类故障并修复失效；需要更强一致性时使用业务版本键或经验证的事件/补偿方案。

## 5. 用这些场景验证

| 场景 | 操作与验收 |
| --- | --- |
| 缓存关闭 | 保持 `enabled: false`，GET/PUT/DELETE 仍然通过真实数据源工作 |
| 首次回源 | 清理本例详情键，GET 后出现快照，TTL 接近 120 秒 |
| 缓存命中 | 再次 GET 返回相同 DTO；观测或测试替身确认回源次数未增加 |
| 更新失效 | 先 GET 再 PUT，下一次 GET 必须返回新标题 |
| 删除失效 | 先 GET 再 DELETE，下一次 GET 必须返回 404 |
| 过期回源 | 等待 TTL 到期后 GET，重新获得数据库结果 |
| 启动连接失败 | 使用隔离测试配置指向不可达端口，确认初始化明确失败 |
| 运行期断线 | 在可丢弃环境断开 Redis，确认错误可观测且不会返回伪造成功 |

本次对示例进行了编译及空缓存读写路径核验；这些 Redis 命中、过期和断线场景是部署验收步骤，不能仅凭编译通过就宣称已验证实际 Redis 行为。

## 常见问题

| 问题 | 处理 |
| --- | --- |
| 旧版配置加载失败 | 删除 `caching.memory`、`caching.redis.enabled`、`fallbackToMemoryCache`；即使值为 false 或 null，旧键仍会被迁移守卫拒绝 |
| 启动一直等连接 | 检查 DNS、端口、防火墙、TLS、账户权限及超时；不要提高超时掩盖错误地址 |
| 不同环境读到同一数据 | 分离 `instanceName` 和部署命名空间，检查连接是否指向同一 Redis |
| 更新后偶尔读旧值 | 检查遗漏失效的列表/DTO 键与并发回填；TTL 不提供线性一致性 |
| 关闭缓存后业务不工作 | 修复把缓存当作唯一数据源的代码；空缓存不是业务数据库 |
| 看不到普通字符串键值 | 适配器遵循 .NET 分布式缓存格式，不应假设原始 Redis GET 就是 DTO JSON |

## Agent 工作流与后续阅读

Agent 加载 `asgard-cache` 后再修改配置和业务缓存；涉及仓储或事务同时加载 `asgard-database`、`asgard-repository-service-registration` 并使用 `asgard-backend-guard` 复查。当前安装的 Skill 若与本页核验基线不一致，以当前实现和编译/运行结果为准，并报告差异。

接着阅读[基础设施边界](/zh/asgard/docs/infrastructure/)中的共享实体缓存、租户检查与工作单元；[配置指南](/zh/asgard/docs/configuration/)说明宿主配置加载和覆盖顺序。

## 源码依据

- [缓存接口](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Caching/IAsgardCache.cs)
- [配置校验](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Caching/CacheConfig.cs)
- [Redis 参数默认值](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Caching/RedisCacheOptions.cs)
- [初始化和失败行为](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Caching/CacheManager.cs)
- [连接参数实际装配](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Caching/RedisCacheConfigurator.cs)
- [Redis 适配器](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Caching/RedisAsgardCache.cs)
