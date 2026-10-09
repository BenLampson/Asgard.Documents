---
title: "Build a complete database CRUD API"
description: "Create a SQLite notes application file by file, then test create, read, update and delete over HTTP"
order: 45
section: "Development"
---

This guide connects Entity, Repository, Service, DTO, VO and Controller into a working application. You will create notes at `/api/notes`, read them by ID, update their titles and delete them. Records you retain survive an application restart.

**Baseline: Asgard 6.0.2 and .NET 10; reviewed 2026-10-09.** The example uses a SQLite file and disables Redis, messaging and jobs. It is an anonymous teaching application bound to loopback, with ordinary entities rather than tenant entities. Complete [identity and authorization](/en/asgard/docs/security/) before exposing it externally.

## 1. Create the project and files

Follow [Run your first API](/en/asgard/docs/quick-start/) to create the application and install `Asgard.PluginSdk` 6.0.2. Add the SQLite driver:

```bash
dotnet add package FreeSql.Provider.Sqlite --version 3.5.311
```

Keep the `Content` item that copies configuration into build and publish output. The files below replace the quick-start plugin; its Status files may remain.

```text
Program.cs
NotesPlugin.cs
config/app.yaml
Models/Entities/Note.cs
Models/DTO/NoteInput.cs
Models/DTO/NoteDto.cs
Models/VO/NoteVo.cs
Domains/Repositories/NoteRepository.cs
Services/NoteService.cs
Controllers/NotesController.cs
```

The repository accesses data, the service owns business operations, and the Controller handles HTTP and DTO → VO mapping. This example registers Scoped services explicitly, so no scanning attributes are needed. Larger plugins can use `[Repository]`, `[Service]` and `AddPluginConventions<TPlugin, TConfig>()`; do not register the same services through both paths.

## 2. Enable the database and wire the plugin

Replace `config/app.yaml` with the following. The port is `5087`; `notes.db` lives in the application working directory. Drivers come from project dependencies, so changing the provider name does not install every database driver.

```yaml
host:
  application:
    name: ApiNotes
    environment: Development
    detailedErrors: true
  kestrel:
    endpoints:
      http:
        url: "http://127.0.0.1:5087"
  auth:
    enabled: false
  swagger:
    enabled: true
    title: Notes API
    version: v1
    routePrefix: swagger
  healthCheck:
    enabled: true
    path: /health
    readyPath: /health/ready
    livePath: /health/live
  staticFiles:
    enabled: false
plugin:
  enabled: true
  plugins: []
  scanDirectories: []
  enableHotReload: false
database:
  enabled: true
  provider: Sqlite
  connectionString: "Data Source=notes.db"
caching:
  enabled: false
messaging:
  enabled: false
job:
  enabled: false
logging:
  minimumLevel: Information
  console:
    enabled: true
  file:
    enabled: false
```

`Program.cs`:

```csharp
using Asgard.PluginSdk;

await PluginWebAppDefaults.RunAsync<NotesPlugin>();
```

`NotesPlugin.cs`:

```csharp
using Asgard.Abstractions.Plugin;
using Asgard.Core.Plugin;

/// <summary>装配本地便笺示例；自动建表仅用于可丢弃的开发数据库。</summary>
public sealed class NotesPlugin : PluginBase
{
    /// <inheritdoc />
    public override string Id => "notes";
    /// <inheritdoc />
    public override string Name => "Notes";
    /// <inheritdoc />
    public override Version Version => new(1, 0, 0);

    /// <summary>在容器构建前显式注册本例的仓储和服务。</summary>
    protected override Task OnConfigureServicesAsync(
        IPluginServiceConfigurationContext context, CancellationToken cancellationToken)
    {
        context.Services.AddScoped<NoteRepository>();
        context.Services.AddScoped<NoteService>();
        return Task.CompletedTask;
    }

    /// <summary>在容器已构建后创建本地示例表，生产环境应替换为受控迁移。</summary>
    protected override Task OnInitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GetService<IFreeSql>().CodeFirst.SyncStructure<Note>();
        return Task.CompletedTask;
    }
}
```

Do not resolve `IFreeSql` during service registration. The container is available during initialization, when the example creates its table. `SyncStructure` is only for this disposable local database. Production databases require reviewed migrations and execution records.

## 3. Define the entity, input and output

`Models/Entities/Note.cs`:

```csharp
using Asgard.Abstractions.Data.Entities;
using FreeSql.DataAnnotations;

/// <summary>不含租户归属的本地便笺，继承主键、审计字段和乐观锁。</summary>
[Table(Name = "note")]
public sealed class Note : AbsAsgardBaseEntity
{
    /// <summary>便笺标题；只允许服务层按业务规则修改。</summary>
    [Column(Name = "name", StringLength = 128, IsNullable = false)]
    public string Name { get; set; } = string.Empty;
}
```

The base class supplies a string Guid key, creation/update timestamps and actors, `Deleted` and optimistic-lock `Version`. This example adds only the `name` column. Clients do not supply audit fields; an anonymous environment cannot invent a trusted creator identity.

`Models/DTO/NoteInput.cs`:

```csharp
using System.ComponentModel.DataAnnotations;

/// <summary>仅接受可编辑字段，不接受主键、版本、审计或租户字段。</summary>
public sealed record NoteInput(
    [Required, StringLength(128, MinimumLength = 1)] string Name);
```

Place validation attributes on the record's **constructor parameter**. Empty titles and titles longer than 128 characters trigger MVC validation before the business method runs. Do not use `[property: Required]`: MVC rejects that record validation metadata.

`Models/DTO/NoteDto.cs`:

```csharp
/// <summary>服务层结果，避免把持久化实体直接暴露给 API。</summary>
public sealed record NoteDto(string Id, string Name);
```

`Models/VO/NoteVo.cs`:

```csharp
/// <summary>对外 API 的稳定输出模型。</summary>
public sealed record NoteVo(string Id, string Name);
```

The DTO and VO have identical fields in this small example, but retain the boundary. Later internal entity fields and API format changes do not require exposing the entire persistence model.

## 4. Implement the repository and service

`Domains/Repositories/NoteRepository.cs`:

```csharp
using Asgard.Abstractions.Caching;
using Asgard.Abstractions.Data;

/// <summary>通过框架仓储访问便笺，保留缓存及仓储上下文的完整接线。</summary>
public sealed class NoteRepository(
    IFreeSql fsql, IAsgardCache cache, ILogger<NoteRepository> logger,
    IAsgardRepositoryContext repositoryContext)
    : AbsAsgardRepositoryBase<Note, string>(fsql, cache, logger, repositoryContext);
```

Wire all four constructor dependencies. The standard Yggdrasil host registers a no-op `IAsgardCache` when caching is disabled, so retain the cache parameter. `IAsgardRepositoryContext` provides identity, tenant and shared repository capabilities.

`Services/NoteService.cs`:

```csharp
/// <summary>编排便笺业务；仅返回 DTO，不生成 HTTP 响应。</summary>
public sealed class NoteService(NoteRepository repository)
{
    /// <summary>创建实体，主键和审计字段由服务端及实体基类管理。</summary>
    public async Task<NoteDto> CreateAsync(NoteInput input, CancellationToken cancellationToken)
    {
        var note = await repository.InsertAsync(new Note { Name = input.Name }, cancellationToken);
        return new NoteDto(note.Id, note.Name);
    }

    /// <summary>读取单个便笺；不存在时返回空值。</summary>
    public async Task<NoteDto?> GetAsync(string id, CancellationToken cancellationToken)
    {
        var note = await repository.GetAsync(id, cancellationToken);
        return note is null ? null : new NoteDto(note.Id, note.Name);
    }

    /// <summary>先从数据库查询，再修改允许字段，保留可信乐观锁版本。</summary>
    public async Task<NoteDto?> UpdateAsync(
        string id, NoteInput input, CancellationToken cancellationToken)
    {
        var note = await repository.Select.Where(n => n.Id == id).FirstAsync(cancellationToken);
        if (note is null) return null;
        note.Name = input.Name;
        note.MarkAsUpdated();
        _ = await repository.UpdateAsync(note, cancellationToken);
        return new NoteDto(note.Id, note.Name);
    }

    /// <summary>显式物理删除，不把基类 Deleted 字段当成自动软删除能力。</summary>
    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        var note = await repository.Select.Where(n => n.Id == id).FirstAsync(cancellationToken);
        return note is not null && await repository.DeleteAsync(note, cancellationToken) > 0;
    }
}
```

Reads use `GetAsync(id, cancellationToken)`. Updates and deletes query the current database entity through `repository.Select...FirstAsync`, then modify only permitted fields. Updates retain the database `Version` rather than rebuilding an entity from a DTO and overwriting audit information.

An optimistic-lock conflict in `UpdateAsync` may throw. This minimal application delegates exceptions to the host; it does not promise automatic retry or HTTP 409 mapping. Real applications should map verified concurrency failures deliberately and ask users to reload before deciding whether to submit again.

`DeleteAsync` here performs a **physical delete**. A `Deleted` property does not enable automatic soft deletion or filtering. For deletion audit, explicitly select the appropriate entity and repository base classes, migrate the table and define query filtering and restore authorization.

## 5. Expose the Controller

`Controllers/NotesController.cs`:

```csharp
using Asgard.Abstractions;
using Asgard.Abstractions.AspNetCore.Controller;
using Asgard.Abstractions.AspNetCore.Model;
using Microsoft.AspNetCore.Mvc;

/// <summary>处理 HTTP 输入和 DTO → VO 映射，始终返回统一响应。</summary>
[Route("api/notes")]
public sealed class NotesController(AbsAsgardContext context, NoteService service)
    : BaseController(context)
{
    /// <summary>新增便笺；本地教学示例使用统一成功响应。</summary>
    [HttpPost]
    public async Task<ActionResult<Response<NoteVo>>> Create(
        NoteInput input, CancellationToken cancellationToken)
    {
        var dto = await service.CreateAsync(input, cancellationToken);
        return Success(new NoteVo(dto.Id, dto.Name));
    }

    /// <summary>查询便笺，不存在时返回统一 404。</summary>
    [HttpGet("{id}")]
    public async Task<ActionResult<Response<NoteVo>>> Get(string id, CancellationToken cancellationToken)
    {
        var dto = await service.GetAsync(id, cancellationToken);
        return dto is null ? NotFound<NoteVo>() : Success(new NoteVo(dto.Id, dto.Name));
    }

    /// <summary>更新标题，不允许请求重建数据库实体。</summary>
    [HttpPut("{id}")]
    public async Task<ActionResult<Response<NoteVo>>> Update(
        string id, NoteInput input, CancellationToken cancellationToken)
    {
        var dto = await service.UpdateAsync(id, input, cancellationToken);
        return dto is null ? NotFound<NoteVo>() : Success(new NoteVo(dto.Id, dto.Name));
    }

    /// <summary>物理删除便笺，结果仍使用统一响应。</summary>
    [HttpDelete("{id}")]
    public async Task<ActionResult<Response<object>>> Delete(string id, CancellationToken cancellationToken)
        => await service.DeleteAsync(id, cancellationToken) ? Success() : NotFound<object>();
}
```

`BaseController` carries `[ApiController]`; business routes start with `/api`. Successful operations return `Response<NoteVo>`, deletion returns `Response<object>`, and missing records receive a wrapped 404. Creation returns HTTP 200 in this example, so do not make clients expect 201.

Automatic input-validation 400 responses use ASP.NET Core ValidationProblemDetails, including `errors`; they are not automatically converted to `Response<T>`. Distinguish validation failures from business responses by status. A completely uniform envelope requires an explicit application model-validation response factory and verification of its actual output.

## 6. Start and verify every operation

In the application directory, create temporary encryption material for this development process and start:

```powershell
$env:Asgard__Encryption__Key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Asgard__Encryption__Iv = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
dotnet run --no-launch-profile
```

Run the following in another PowerShell terminal:

```powershell
$baseUrl = 'http://127.0.0.1:5087'
$created = Invoke-RestMethod "$baseUrl/api/notes" -Method Post -ContentType application/json -Body '{"name":"First note"}'
$noteId = $created.data.id
Invoke-RestMethod "$baseUrl/api/notes/$noteId"
Invoke-RestMethod "$baseUrl/api/notes/$noteId" -Method Put -ContentType application/json -Body '{"name":"Updated note"}'
Invoke-RestMethod "$baseUrl/api/notes/$noteId" -Method Delete
Invoke-WebRequest "$baseUrl/api/notes/$noteId" -SkipHttpErrorCheck
Invoke-WebRequest "$baseUrl/api/notes" -Method Post -ContentType application/json -Body '{"name":""}' -SkipHttpErrorCheck
```

A create response has this shape:

```json
{"data":{"id":"<server-generated-guid>","name":"First note"},"code":200,"message":"操作成功"}
```

| Operation | Expected result |
| --- | --- |
| Create and read | HTTP 200, same `data.id`, `data.name` is `First note` |
| Update | HTTP 200, title becomes `Updated note`, ID unchanged |
| Delete | HTTP 200, `data` is `null` |
| Read after deletion | HTTP 404, `code` is 404 |
| Empty title | HTTP 400, `errors.Name` contains validation failures |
| Read a retained record after restart | Still available, proving file persistence rather than process memory |

These operations were exercised against the local SQLite example. This site's `examples/api-notes` directory contains the same files. Other providers, authentication, tenant boundaries and Redis require their own verification.

## Troubleshoot by symptom

| Symptom | Check and action |
| --- | --- |
| Cannot resolve `IFreeSql` | Confirm this YAML was loaded and `database.enabled` is true |
| SQLite provider missing | Install the driver above and rebuild; changing YAML is insufficient |
| Table missing | Check plugin initialization, table creation and the database file path |
| API 404 | Confirm the Controller is compiled and the URL is `/api/notes/{id}` |
| API 405 | Check GET/POST/PUT/DELETE; an empty ID becomes the collection path |
| Validation returns 500 | Move record validation attributes from property targets to constructor parameters |
| Update concurrency failure | Reload the entity and permitted fields; do not force an input Version back into it |
| Tenant entity access denied | Replacing the ordinary entity requires a validated explicit tenant scope |

## Extend the application and use Agent workflows

1. Protect routes with authentication and business authorization. Establish tenant scope from trusted identity rather than arbitrary browser TenantId input.
2. For pagination, have the service return items and a total; map to VOs in the Controller and call `SuccessPage(items, totalCount, page, size)`. Large collections require explicit stable ordering and cursor semantics.
3. Define units of work, commit, rollback and post-commit cache invalidation for multi-table changes. See [data and asynchronous work](/en/asgard/docs/infrastructure/) and [practical caching](/en/asgard/docs/cache/) for custom caches.
4. Agents load `asgard-api-development`, `asgard-database`, `asgard-repository-service-registration` and `asgard-dotnet-10-csharp-14`, then use `asgard-backend-guard` to review layers, envelopes, protected fields and optimistic locking. Start at the [Skills catalog](/en/skills/docs/catalog/).

## Source evidence

These links support implementation checks; following the application above does not require reading each source file.

- [Controller response helpers](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions.AspNetCore/Controller/BaseController.cs)
- [Entity fields and versions](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Data/Entities/AbsAsgardBaseEntity.cs)
- [Repository constructor dependencies](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Data/AbsAsgardRepositoryBase.cs)
- [Repository CRUD methods](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Data/AbsAsgardRepositoryBase.Crud.cs)
- [Database wiring](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Data/DatabaseServiceCollectionExtensions.cs)
- [Plugin initialization](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Plugin/PluginBase.cs)
