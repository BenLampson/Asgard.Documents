---
title: "Connect an application: login to API"
description: "Register a tenant public client and configure PKCE callbacks, UserInfo, resource Audience and logout"
order: 35
section: "Integration and security"
---

This guide connects a `catalog-web` browser application to a `catalog-api` resource server, taking a successful login through to a correctly authorized API call. The browser initiates login and presents results, Heimdall manages identity and tokens, and the API validates credentials, operation eligibility and resource ownership.

**Reviewed baseline: Heimdall 5.4.25 and Asgard 6.0.2; date: 2026-10-09.** Domains, tenant IDs and Client IDs below are examples: replace them with your registered values. If you have no local identity service, complete [local startup](/en/heimdall/docs/quick-start/) first.

## 1. Align four address boundaries

| Purpose | Example | Where it belongs |
| --- | --- | --- |
| Tenant Authority | `https://idp.example.com/<tenant-id>` | OIDC client and Discovery; use the actual tenant ID |
| Business frontend Origin | `https://catalog.example.com` | Callbacks, protocol CORS and business API CORS |
| Business API | `https://api.example.com` | Target of `fetch`, separate from OIDC Authority |
| Heimdall administration frontend | Your separately configured management site | Application, tenant and client management; do not infer it from Authority |

Tenant clients cannot use the platform Authority without a tenant prefix. Register complete callback URLs, but Origins for CORS. Scheme, hostname, port and path differences matter.

## 2. Register application, Scope and client

Save these settings in Heimdall and read them back. Management entry points depend on your administrator identity: select the target tenant first rather than creating a same-name tenant application among platform system clients.

1. Create or select the target Application and enable its binding to the target tenant.
2. Create an enabled custom tenant Scope `catalog.read` with `Resources` set to `catalog-api`.
3. Register a tenant OIDC client belonging to that application. Use the saved Client ID, type **public**, with no Client Secret.
4. Allow `authorization_code` and response type `code`. Public clients require S256 PKCE.
5. Allow `openid profile email catalog.read`. This example initially does not request Refresh Tokens.
6. Register Redirect URI `https://catalog.example.com/callback` and logout callback `https://catalog.example.com/logout-complete`.
7. Register `https://catalog.example.com` in the client's Allowed CORS Origins.
8. If the API checks the `catalog.read` business permission, separately define and grant that application permission to the user. OAuth Scopes and business permissions are separate qualifications even when named identically.

`Resources` determines resource Audience; client Allowed Scopes determines what may be requested; the authorization request's `scope` determines what this flow requests. Missing a link means the API is not guaranteed `aud=catalog-api`. If no resource resolves, issuance falls back to Client ID.

## 3. Inspect Discovery

Open tenant Discovery in a browser or trusted terminal:

```powershell
$authority = 'https://idp.example.com/<tenant-id>'
$discovery = Invoke-RestMethod "$authority/.well-known/openid-configuration"
$discovery | Select-Object issuer, authorization_endpoint, token_endpoint, userinfo_endpoint, end_session_endpoint, jwks_uri
```

Confirm `issuer` matches the configured tenant Authority and Token, UserInfo, Logout and JWKS addresses belong to that tenant. Read endpoints from Discovery rather than constructing Token or UserInfo URLs yourself.

For Discovery/JWKS 404, inspect Authority, tenant existence and proxy routing. Do not switch to the platform root Authority to bypass a tenant problem.

## 4. Configure the browser client

In an existing TypeScript browser application, install `oidc-client-ts@3.5.0`, matching the inspected Heimdall frontend dependency:

```bash
npm install oidc-client-ts@3.5.0
```

Create `oidc.ts`. Replace Authority and Client ID, and register the current site Origin:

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

The login button calls `login()` and the logout button calls `logout()`. Execute `handleCallback()` **once** at `/callback` and `handleLogoutCallback()` at `/logout-complete`. Handle these routes before automatic login guards to avoid redirect loops. Static deployments must return your application entry point at both paths.

The library generates the PKCE verifier/challenge, stores the authorization transaction and validates callback state. Do not copy verifiers or tokens into URLs, logs or server configuration. `sessionStorage` is this example's per-tab storage choice, not protection against script injection; control third-party scripts and XSS.

## 5. Read profile data and call your API

Create `catalog-client.ts`:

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

UserInfo provides profile data such as names and email within granted Scopes. Missing fields depend on authorization and actual user data. Do not send a generic business SPA's profile request to Heimdall's administrative `/api/account/me` endpoint.

Send `access_token` to the API, never `id_token`. Displayed profile data cannot replace backend authorization, and browser JWT decoding cannot establish trusted permissions.

## 6. Configure Asgard API validation and CORS

Merge this `host` configuration into the resource server's `app.yaml`. The Issuer template contains exactly one `{tenant}`, not `{tenantId}`; preserve the slash form of the actual issuer:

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

This is the business API's CORS policy and does not replace OIDC client CORS registration. The example sends Bearer credentials in Authorization headers and does not rely on cross-site cookies.

For wiring acceptance, create `Controllers/CatalogController.cs` in the existing Asgard application:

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

Requests without tokens must be rejected. Valid user tokens still require both Scope and business permission. Query production data using trusted tenant context and enforce ownership in the service. This attribute alone does not permit cross-tenant access.

## 7. Add renewal and complete logout

After the basic flow passes, enable Refresh Tokens: allow `refresh_token` for the client, add `offline_access` to the authorization request and log in again for a new grant. Automatic renewal is off in this example. When needed, serialize `oidc.signinSilent()` calls and share one in-flight Promise across concurrent API requests to avoid consuming refresh credentials simultaneously.

If refresh fails, clear local login state and prompt for login rather than retrying indefinitely. Never send a Refresh Token to resource APIs or expand the original Scopes through a refresh request.

Complete logout uses the library and Discovery's `end_session_endpoint`, then processes the registered callback. `removeUser()` only clears local state; it does not replace identity-provider logout. An external API that validates JWTs offline does not automatically query Heimdall session revocation. Define the permitted revocation delay; see [identity and security contracts](/en/heimdall/docs/security/).

## Diagnose by error

| Symptom | First check |
| --- | --- |
| Callback rejected | Exact registered Redirect URI scheme, hostname, port and path |
| `invalid_client` | Actual Client ID, enabled client, correct tenant and enabled application |
| `invalid_scope` | Enabled Scope in the current tenant and permission for the client to request it |
| PKCE/verifier error | Duplicate callback execution, lost transaction storage or missing S256 |
| Token/UserInfo blocked by CORS | OIDC client Allowed CORS Origins before IDP host API CORS |
| Business API blocked by CORS | Business API `host.cors` and preflight response |
| Login succeeds but API returns 401 | Access Token format, issuer, aud, expiry, JWKS reachability and required Asgard claims |
| API 403 | User application authorization, business permissions, Scope and subject type; retain validation |
| No Refresh Token | Request `offline_access` again and check client refresh capability |
| Immediate login after logout | Local-only clearing, incomplete provider logout or callback intercepted by a login guard |

## Acceptance and Agent workflow

- Login uses `response_type=code` and an S256 challenge with no browser Client Secret.
- After callback, profile data displays and the API returns demo entries; wrong Audience, wrong Issuer, ID Tokens and expired tokens are rejected.
- Users without the business permission remain denied regardless of frontend controls.
- Token/UserInfo and API CORS each pass; logout and renewal failures do not loop.
- Agents load `identity-integration`, `asgard-host-features` and `asgard-auth-authorization`; backend examples use `asgard-api-development` and review with `asgard-backend-guard`.

This change checked endpoints, configuration and client-library signatures, and compiled examples. Your identity service, client registration and user grants still need integration testing against this checklist; example domains are not claimed to be deployed.

## Source evidence

- [Tenant Discovery and JWKS routes](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Controllers/Identity/MetadataController.cs)
- [Discovery endpoints](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Services/Services/Identity/OidcMetadataService.cs)
- [Public clients and S256 validation](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Services/Services/Identity/Support/OidcPkceValidator.cs)
- [Scope resource mapping](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/be/Asgard.Heimdall/Services/Services/Identity/OidcScopeService.cs)
- [Inspected client configuration](https://github.com/BenLampson/Asgard.Heimdall/blob/cb11218a50710c2c5aa74f58c928146513d93d25/fe/src/services/oidcConfig.ts)
- [Asgard JWT validation](https://github.com/BenLampson/Asgard/blob/7fff18e7f2517aa03d416f70cb452cc616e6c386/src/Host/Asgard.Yggdrasil.AspNetCore/YggdrasilHostBuilder.Authentication.cs)
