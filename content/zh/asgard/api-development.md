---
title: "从数据库到完整 CRUD API"
description: "逐文件构建 SQLite 便笺应用，完成新增、读取、更新、删除与 HTTP 验证"
order: 45
section: "开发指南"
---

这一篇把 Entity、Repository、Service、DTO、VO 和 Controller 串成一个能运行的应用。完成后，你可以通过 `/api/notes` 新增便笺、按 ID 读取、更新标题和删除，并在重启后读到未删除的数据。

**适用基线：Asgard 6.0.2、.NET 10；核验日期：2026-10-09。** 本例使用 SQLite 文件数据库，关闭 Redis、消息和作业。这是仅监听本机的匿名教学应用，普通实体不带租户隔离；对外开放前必须完成[身份与授权](/zh/asgard/docs/security/)。

## 1. 建立项目与文件结构

先按[运行第一个 API](/zh/asgard/docs/quick-start/)创建应用并安装 `Asgard.PluginSdk` 6.0.2，再添加 SQLite 驱动：

```bash
dotnet add package FreeSql.Provider.Sqlite --version 3.5.311
```

保留配置复制到运行和发布目录的 `Content` 项。以下文件替换快速开始的示例插件，旧的 Status 文件可以保留。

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

仓储负责数据，服务负责业务，Controller 负责 HTTP 和 DTO → VO 映射。示例采用显式 Scoped 注册，因此不需要额外添加扫描特性。大型插件可改用 `[Repository]`、`[Service]` 和 `AddPluginConventions<TPlugin, TConfig>()`，不要把两种注册路径重复叠加。

## 2. 打开数据库，装配插件

用以下内容替换 `config/app.yaml`。端口使用 `5087`；`notes.db` 位于应用工作目录。数据库驱动来自项目依赖，不能只改 provider 名称就认为所有驱动已经安装。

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

`Program.cs`：

```csharp
using Asgard.PluginSdk;

await PluginWebAppDefaults.RunAsync<NotesPlugin>();
```

`NotesPlugin.cs`：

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

服务注册阶段还不能解析 `IFreeSql`。初始化阶段容器已经可用，再执行建表。`SyncStructure` 仅用于这个可丢弃的本地数据库；生产数据库应使用审阅过的迁移和执行记录。

## 3. 定义实体和输入输出

`Models/Entities/Note.cs`：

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

基类提供字符串 Guid 主键、创建/更新时间、创建/更新人、`Deleted` 和乐观锁 `Version`。本例只增加 `name` 列，不把审计字段交给前端填写。匿名环境不会凭空产生可信创建人。

`Models/DTO/NoteInput.cs`：

```csharp
using System.ComponentModel.DataAnnotations;

/// <summary>仅接受可编辑字段，不接受主键、版本、审计或租户字段。</summary>
public sealed record NoteInput(
    [Required, StringLength(128, MinimumLength = 1)] string Name);
```

这里的校验特性放在 record 的**构造参数**上。空标题或超过 128 字符会在进入业务方法前触发 MVC 参数校验。不要写成 `[property: Required]`，MVC 会拒绝这类 record 校验元数据。

`Models/DTO/NoteDto.cs`：

```csharp
/// <summary>服务层结果，避免把持久化实体直接暴露给 API。</summary>
public sealed record NoteDto(string Id, string Name);
```

`Models/VO/NoteVo.cs`：

```csharp
/// <summary>对外 API 的稳定输出模型。</summary>
public sealed record NoteVo(string Id, string Name);
```

DTO 与 VO 在这个小例子里字段相同，仍保留边界。以后实体增加内部字段或 API 更换格式，不需要把整个数据库模型暴露给调用方。

## 4. 实现仓储与业务服务

`Domains/Repositories/NoteRepository.cs`：

```csharp
using Asgard.Abstractions.Caching;
using Asgard.Abstractions.Data;

/// <summary>通过框架仓储访问便笺，保留缓存及仓储上下文的完整接线。</summary>
public sealed class NoteRepository(
    IFreeSql fsql, IAsgardCache cache, ILogger<NoteRepository> logger,
    IAsgardRepositoryContext repositoryContext)
    : AbsAsgardRepositoryBase<Note, string>(fsql, cache, logger, repositoryContext);
```

四个构造依赖都必须接入。即使关闭缓存，标准 Yggdrasil 宿主仍注册空 `IAsgardCache`，因此不用删除仓储缓存参数。`IAsgardRepositoryContext` 承接身份、租户和仓储公共能力。

`Services/NoteService.cs`：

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

读取使用 `GetAsync(id, cancellationToken)`。更新与删除使用 `repository.Select...FirstAsync` 查询数据库中的当前实体，然后只修改允许字段。这样更新使用数据库当前 `Version`，不会用 DTO 重建实体覆盖审计信息。

`UpdateAsync` 有乐观锁冲突时可能抛出异常。这个最小应用让异常进入宿主处理，不承诺自动重试或 HTTP 409 映射；实际业务应针对确认过的并发冲突配置错误响应，并让用户重新读取后决定是否提交，避免盲目覆盖。

`DeleteAsync` 在本例中是**物理删除**。仅有 `Deleted` 字段不会自动软删除，也不会自动过滤删除记录。需要软删除审计时，显式选择对应实体和仓储基类，并设计表结构迁移、查询过滤与恢复权限。

## 5. 暴露 Controller

`Controllers/NotesController.cs`：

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

`BaseController` 带 `[ApiController]`；路由统一以 `/api` 开头。成功返回 `Response<NoteVo>`，删除返回 `Response<object>`，业务查无记录返回统一 404。新增在本例返回 HTTP 200，不要按 201 写客户端判断。

自动参数校验的 400 使用 ASP.NET Core 的 ValidationProblemDetails（包含 `errors`），不会自动转换成 `Response<T>`。调用方应按状态码区分校验问题与业务响应；若需要完全统一，须在应用中明确配置模型校验响应工厂并验证实际输出。

## 6. 启动并验证每个操作

在应用目录生成仅供本次开发进程使用的加密材料，然后运行：

```powershell
$env:Asgard__Encryption__Key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Asgard__Encryption__Iv = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
dotnet run --no-launch-profile
```

另开 PowerShell 终端执行：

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

新增结果形如：

```json
{"data":{"id":"<server-generated-guid>","name":"First note"},"code":200,"message":"操作成功"}
```

| 操作 | 预期结果 |
| --- | --- |
| 新增、读取 | HTTP 200，`data.id` 相同，`data.name` 为 `First note` |
| 更新 | HTTP 200，标题变为 `Updated note`，ID 不变 |
| 删除 | HTTP 200，`data` 为 `null` |
| 删除后读取 | HTTP 404，`code` 为 404 |
| 空标题 | HTTP 400，`errors.Name` 包含校验问题 |
| 重启后读取未删除记录 | 仍可读，证明使用文件数据库而非进程内存 |

这些操作已在本地 SQLite 示例实际执行。仓库的 `examples/api-notes` 保存同一套示例文件；跨提供程序、认证、租户和 Redis 场景需要各自验证。

## 出错时先检查这些位置

| 现象 | 检查与处理 |
| --- | --- |
| 无法解析 `IFreeSql` | 确认加载的是这份 YAML，`database.enabled` 为 true |
| 缺少 SQLite provider | 安装上面的驱动包并重新构建，不能只修改 YAML |
| 表不存在 | 确认插件已进入初始化，建表未失败，连接的数据库文件路径正确 |
| API 404 | 确认 Controller 文件被应用编译，URL 是 `/api/notes/{id}` |
| API 405 | 对照 GET/POST/PUT/DELETE；空 ID 会变成集合路径 |
| 校验时返回 500 | record 特性放到构造参数，而不是 property 目标 |
| 更新并发失败 | 重新读取当前实体和允许字段，不把输入 Version 强行写回 |
| 租户实体访问被拒绝 | 普通示例改为租户实体后，必须先建立经过验证的租户范围 |

## 扩展到真实业务与 Agent 工作流

1. 用认证和业务授权保护接口；租户实体从可信身份建立范围，不接收浏览器指定的任意 TenantId。
2. 增加分页时，服务返回数据与总量，Controller 映射 VO 后调用 `SuccessPage(items, totalCount, page, size)`；大列表采用明确的稳定排序和游标契约。
3. 多表操作明确工作单元、提交、回滚和提交后缓存失效，见[数据与异步任务](/zh/asgard/docs/infrastructure/)。自定义缓存按[缓存实战](/zh/asgard/docs/cache/)处理。
4. Agent 先加载 `asgard-api-development`、`asgard-database`、`asgard-repository-service-registration` 与 `asgard-dotnet-10-csharp-14`，写完用 `asgard-backend-guard` 检查分层、响应、字段覆盖和乐观锁。可通过[Skills 目录](/zh/skills/docs/catalog/)找到入口。

## 源码依据

这些链接用于查证实现，完成上面的应用不需要逐个阅读源码。

- [Controller 响应方法](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions.AspNetCore/Controller/BaseController.cs)
- [实体字段与版本](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Data/Entities/AbsAsgardBaseEntity.cs)
- [仓储构造依赖](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Data/AbsAsgardRepositoryBase.cs)
- [仓储 CRUD 方法](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Abstractions/Data/AbsAsgardRepositoryBase.Crud.cs)
- [数据库装配](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Data/DatabaseServiceCollectionExtensions.cs)
- [插件初始化阶段](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Common/Asgard.Core/Plugin/PluginBase.cs)
