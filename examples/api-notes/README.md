# Notes API example

The bilingual CRUD guide embeds these files. The optional `NoteSnapshotCache` file is used by the caching guide; register it and switch GET/PUT/DELETE as described there. It is not enabled by the default plugin.

Requires .NET 10 SDK and access to NuGet. `ApiNotes.csproj` uses the public `Asgard.PluginSdk` 6.0.2 package by default. Framework maintainers can instead pass `-p:AsgardSourceRoot=<absolute-source-directory>` when building or running to select the source project reference.

```powershell
$env:Asgard__Encryption__Key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Asgard__Encryption__Iv = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
dotnet run --project examples/api-notes/ApiNotes.csproj --no-launch-profile
```

The application listens only at `http://127.0.0.1:5087`, has no authentication and creates its local SQLite table during plugin initialization. Do not expose this teaching setup publicly or reuse automatic table synchronization for production migrations.

Verified on 2026-10-09 against Asgard 6.0.2, commit `7fff18e7f2517aa03d416f70cb452cc616e6c386` (clean source checkout):

- Build: zero warnings and errors.
- Public NuGet package: restored, built and exercised the same CRUD operations successfully. The quick-start's exact C# files also built against the package; status API, Swagger route and all three health endpoints passed (isolated test port 5090).
- Create, read, update and physical delete: HTTP 200 with the documented envelope.
- Read after deletion: HTTP 404 with a wrapped response.
- Empty input: HTTP 400 with MVC ValidationProblemDetails rather than an Asgard envelope.
- Retained record: readable after process restart.
- Optional snapshot wrapper: compiled and exercised with disabled/no-op caching, including read, update and delete.

The Heimdall integration guide's Controller was compiled in an isolated copy of this example. With its documented `host.auth` enabled, missing and malformed credentials returned HTTP 401. Its TypeScript client examples were type-checked against the inspected `oidc-client-ts` 3.5.0 API. Actual Heimdall login/client grants, Redis hits/expiry/disconnection, tenant isolation, database concurrency and other providers remain separate integration acceptance scenarios.

Identity source: Heimdall 5.4.25, commit `cb11218a50710c2c5aa74f58c928146513d93d25`. The checkout contained unrelated design/frontend edits; the inspected metadata, PKCE, Scope and OIDC client files matched that commit. Skills source: commit `4fb2e901b351b0f07cd23f6fa42092c7a9667d61`, with local cache Skill edits. Runtime source and execution evidence take precedence over older Skill wording, particularly tenant access without explicit scope and Redis-only caching.
