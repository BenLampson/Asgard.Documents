---
title: "接入业务应用：登录到 API"
description: "注册租户 public client，配置 PKCE 回调、UserInfo、独立 API Audience 与退出"
order: 35
section: "接入与安全"
---

这一篇以 `catalog-web` 浏览器应用和 `catalog-api` 资源服务为例，把“登录成功”推进到“能正确调用自己的 API”。前端负责发起登录和展示结果，Heimdall 负责身份与令牌，API 负责验证令牌、操作资格和资源归属。

**核验基线：Heimdall 5.4.25、Asgard 6.0.2；日期：2026-10-09。** 下面的域名、租户和 Client ID 是示例，需要替换成你创建的值。若还没有本地身份服务，先完成[本地启动](/zh/heimdall/docs/quick-start/)。

## 1. 先对齐四组地址

| 用途 | 示例 | 在哪里使用 |
| --- | --- | --- |
| 租户 Authority | `https://idp.example.com/<tenant-id>` | OIDC 客户端与 Discovery；tenant-id 使用真实租户 ID |
| 业务前端 Origin | `https://catalog.example.com` | 回调、协议 CORS 和业务 API CORS |
| 业务 API | `https://api.example.com` | `fetch` 的目标，不是 OIDC Authority |
| Heimdall 管理前端 | 你的独立管理站点地址 | 配置应用、租户和客户端，不从 Authority 猜测 |

租户客户端不能使用无租户前缀的平台 Authority。回调登记完整 URL，CORS 登记 Origin，二者不是同一个字段。注意协议、主机、端口和路径的精确差别。

## 2. 注册应用、Scope 与客户端

在 Heimdall 中完成这些配置项，并保存后回读确认。界面入口取决于管理身份，先选择目标租户，不要在平台系统客户端中创建另一份“同名租户应用”。

1. 创建或选择目标 Application，并启用它与目标租户的绑定。
2. 在该租户创建自定义 Scope `catalog.read`，把 `Resources` 设置为 `catalog-api`，并启用 Scope。
3. 注册属于该应用的租户 OIDC client，Client ID 使用你实际保存的值；类型为 **public**，不设置 Client Secret。
4. 允许 `authorization_code`，响应类型为 `code`；public client 必须使用 S256 PKCE。
5. 允许 `openid profile email catalog.read`；本例暂不请求 Refresh Token。
6. 登记 Redirect URI `https://catalog.example.com/callback`，退出回调 `https://catalog.example.com/logout-complete`。
7. 在客户端 Allowed CORS Origins 中登记 `https://catalog.example.com`。
8. 若业务接口使用 `catalog.read` 权限规则，另外在应用权限体系中配置并授予该用户相应权限；OAuth Scope 与业务权限是两套资格，名称相同也不会自动相互授予。

`Resources` 决定资源 Audience；客户端 Allowed Scopes 决定可以请求什么；授权请求中的 `scope` 决定本次真正请求什么。漏掉任何一环，都不能保证 API 收到 `aud=catalog-api`。没有解析到资源时，签发逻辑会回退到 Client ID。

## 3. 检查 Discovery

从浏览器或可信终端访问你的租户 Discovery：

```powershell
$authority = 'https://idp.example.com/<tenant-id>'
$discovery = Invoke-RestMethod "$authority/.well-known/openid-configuration"
$discovery | Select-Object issuer, authorization_endpoint, token_endpoint, userinfo_endpoint, end_session_endpoint, jwks_uri
```

确认 `issuer` 与配置的租户 Authority 一致；Token、UserInfo、Logout 和 JWKS 地址都指向相同租户。客户端从 Discovery 读取这些端点，不自己拼 Token 或 UserInfo URL。

Discovery/JWKS 404 时先查 Authority、租户存在性及代理路由；不要通过把 Authority 换成平台根地址绕过租户问题。

## 4. 配置浏览器客户端

在已有 TypeScript 浏览器应用中安装 `oidc-client-ts@3.5.0`（与核验的 Heimdall 前端依赖一致）：

```bash
npm install oidc-client-ts@3.5.0
```

创建 `oidc.ts`。替换 Authority 与 Client ID，并确保当前站点 Origin 已登记：

```typescript
import { UserManager, WebStorageStateStore } from 'oidc-client-ts';

export const oidc = new UserManager({
  authority: 'https://idp.example.com/<tenant-id>',
  client_id: 'catalog-web', // 使用实际注册值
  redirect_uri: `${window.location.origin}/callback`,
  post_logout_redirect_uri: `${window.location.origin}/logout-complete`,
  response_type: 'code',
  scope: 'openid profile email catalog.read',
  automaticSilentRenew: false,
  stateStore: new WebStorageStateStore({ store: window.sessionStorage }),
  userStore: new WebStorageStateStore({ store: window.sessionStorage }),
});

export async function login() {
  await oidc.signinRedirect();
}

export async function handleCallback() {
  await oidc.signinRedirectCallback();
  window.location.replace('/');
}

export async function logout() {
  await oidc.signoutRedirect();
}

export async function handleLogoutCallback() {
  await oidc.signoutRedirectCallback();
  window.location.replace('/');
}
```

登录按钮调用 `login()`，退出按钮调用 `logout()`。前端 `/callback` 页面**只执行一次** `handleCallback()`，`/logout-complete` 页面执行 `handleLogoutCallback()`；路由处理在自动登录守卫之前，否则容易反复跳转。静态部署必须让这两个路径返回你的应用入口。

库负责生成 PKCE verifier/challenge、保存授权事务并校验回调状态。不要自己把 verifier 或令牌复制到地址栏、日志或服务器配置。`sessionStorage` 只是本例的每标签页存储选择，不能防御脚本注入；应用仍需控制第三方脚本和 XSS。

## 5. 读取资料与调用自己的 API

创建 `catalog-client.ts`：

```typescript
import { oidc } from './oidc';

async function requireAccessToken() {
  const user = await oidc.getUser();
  if (!user || user.expired) throw new Error('请重新登录');
  return user.access_token;
}

export async function loadUserInfo() {
  const accessToken = await requireAccessToken();
  const endpoint = await oidc.metadataService.getUserInfoEndpoint();
  if (!endpoint) throw new Error('Discovery 缺少 UserInfo Endpoint');
  const response = await fetch(endpoint, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!response.ok) throw new Error(`UserInfo HTTP ${response.status}`);
  return response.json();
}

export async function loadCatalog() {
  const accessToken = await requireAccessToken();
  const response = await fetch('https://api.example.com/api/catalog', {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (response.status === 401) throw new Error('令牌无效或已过期，请重新登录');
  if (response.status === 403) throw new Error('当前账号无权读取目录');
  if (!response.ok) throw new Error(`Catalog HTTP ${response.status}`);
  return response.json();
}
```

UserInfo 适合读取授权范围内的姓名、邮箱等资料；字段缺失时按所授予 Scope 和实际资料处理。不要把任意业务 SPA 的“当前用户资料”请求指向 Heimdall `/api/account/me` 管理账号接口。

对 API 发送 `access_token`，不发送 `id_token`。页面显示资料不能替代服务端授权，也不能通过浏览器解码 JWT 自行宣布用户拥有权限。

## 6. 接入 Asgard API 验证与 CORS

在资源服务的 `app.yaml` 合并以下 `host` 配置。Issuer 模板使用恰好一个 `{tenant}`，不是 `{tenantId}`；保留与实际签发完全一致的斜杠形式：

```yaml
host:
  auth:
    enabled: true
    jwt:
      issuerTemplate: "https://idp.example.com/{tenant}"
      audience: "catalog-api"
      requireHttpsMetadata: true
      discoveryCacheMinutes: 60
      jwksCacheMinutes: 15
  cors:
    enabled: true
    defaultPolicy:
      allowAnyOrigin: false
      allowedOrigins:
        - "https://catalog.example.com"
      allowAnyMethod: true
      allowAnyHeader: true
      allowCredentials: false
```

这是业务 API 的 CORS；它不能替代前面登记的 OIDC client CORS。此例通过 Authorization 头发送 Bearer，不依赖跨站 Cookie。

为了验收接线，在已有 Asgard 应用创建 `Controllers/CatalogController.cs`：

```csharp
using Asgard.Abstractions;
using Asgard.Abstractions.AspNetCore.Authorization;
using Asgard.Abstractions.AspNetCore.Controller;
using Asgard.Abstractions.AspNetCore.Model;
using Microsoft.AspNetCore.Mvc;

/// <summary>验证用户类型、Scope 与业务权限的教学资源接口。</summary>
[Route("api/catalog")]
[AsgardAuthMatch("token_type = 'UserLogin' and scope = 'catalog.read' and permission = 'catalog.read'")]
public sealed class CatalogController(AbsAsgardContext context) : BaseController(context)
{
    /// <summary>返回固定演示条目；真实数据查询还需校验租户和资源归属。</summary>
    [HttpGet]
    public ActionResult<Response<string[]>> Get() => Success(new[] { "Asgard", "Heimdall" });
}
```

无令牌应被拒绝；合法用户令牌仍需同时具有 Scope 和业务权限。生产数据从可信租户上下文查询，并在服务层校验资源归属。仅有这条特性不代表允许跨租户访问。

## 7. 再加入续期与完整退出

基本链路通过后再启用 Refresh Token：为客户端允许 `refresh_token`，授权请求增加 `offline_access`，重新发起登录获取新授权。本例关闭自动续期；需要时在应用中用 `oidc.signinSilent()` 串行续期，同一时刻共享同一个进行中的 Promise，避免多个 API 请求同时消耗刷新凭据。

刷新失败时结束本地登录状态并提示重新登录，不无限重试。不要把 Refresh Token 发给资源 API，也不要借刷新请求扩大原先 Scope。

完整退出通过库调用 Discovery 的 `end_session_endpoint`，处理注册退出回调。仅 `removeUser()` 会清本地状态，不能替代身份提供者退出。外部 API 若只离线校验 JWT，不会自动查询 Heimdall 会话撤销；应明确允许的撤销延迟，见[身份与安全契约](/zh/heimdall/docs/security/)。

## 按错误定位问题

| 现象 | 先检查 |
| --- | --- |
| 回调被拒绝 | Redirect URI 的协议、域名、端口和路径是否精确登记 |
| `invalid_client` | 使用实际 Client ID，客户端启用且属于当前租户和启用应用 |
| `invalid_scope` | Scope 已启用、允许该客户端请求，且属于当前租户 |
| PKCE/verifier 错误 | 回调是否执行两次、授权事务存储是否丢失、是否使用 S256 |
| Token/UserInfo 被 CORS 拦截 | 查 OIDC client Allowed CORS Origins，不先改 IDP 宿主 API CORS |
| 业务 API 被 CORS 拦截 | 查业务 API `host.cors` 与预检响应 |
| 登录成功但 API 401 | 查 Access Token 类型、issuer、aud、有效期、JWKS 可达性与 Asgard 必需声明 |
| API 403 | 查用户应用授权、业务权限、Scope 与主体类型；不要关闭验证 |
| 刷新未得到 Refresh Token | 重新请求 `offline_access` 并检查客户端刷新能力 |
| 退出后立即又自动登录 | 查是否只清本地存储、是否经过完整退出、回调是否被登录守卫拦截 |

## 验收与 Agent 工作流

- 登录请求有 `response_type=code` 和 S256 challenge；浏览器中没有 Client Secret。
- 回调成功后资料可显示，API 返回演示条目；拒绝错误 Audience、错误 Issuer、ID Token 和过期令牌。
- 未授予业务权限的用户得到拒绝，不能靠前端按钮改变结果。
- Token/UserInfo 和 API 的 CORS 分别通过；退出与续期失败都没有循环跳转。
- Agent 加载 `identity-integration`、`asgard-host-features`、`asgard-auth-authorization`，后端例子用 `asgard-api-development` 与 `asgard-backend-guard` 复查。

本次核验端点、配置和客户端库签名，并编译示例；你的实际身份服务、客户端注册及用户授权仍须按这份验收清单联调，不宣称示例域名已经部署。

## 源码依据

- [租户 Discovery 与 JWKS 路由](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Controllers/Identity/MetadataController.cs)
- [Discovery 发布的端点](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Services/Services/Identity/OidcMetadataService.cs)
- [public client 与 S256 校验](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Services/Services/Identity/Support/OidcPkceValidator.cs)
- [Scope 的资源映射](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Services/Services/Identity/OidcScopeService.cs)
- [核验的客户端配置](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/fe/src/services/oidcConfig.ts)
- [Asgard JWT 验证](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Host/Asgard.Yggdrasil.AspNetCore/YggdrasilHostBuilder.Authentication.cs)
