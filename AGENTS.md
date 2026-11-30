# AGENTS.md

## Scope

- Repo has two major areas: `backend/` (.NET 11, minimal APIs) and `frontend/` (SolidJS + Vite + TypeScript). The root `apphost.cs` is the Aspire orchestration entry point.

### Project constraints

- This is a **personal hobby project**: one running instance, one maintainer, no paying users. It will
  never need horizontal scaling, replication, multi-region failover, sharding, or a service-level SLO.
  Do not add machinery for those — no read replicas, distributed caches or locks, queues, leader
  election, HA topologies, or "might be multi-tenant one day" indirection. Keep it correct under
  normal single-instance concurrency and stop there.
- **No backwards compatibility.** The only client of `/api/v1/*` is the frontend in this repo, and the
  client is regenerated from the OpenAPI document. Breaking changes are the default: replace the
  behaviour and update every caller in the same change. Skip deprecation cycles, versioned endpoints,
  compatibility branches, and feature flags for gradual rollout.
- **State has no migration history.** The schema lives in `backend/kroet.ShareIt.Api/Resources/SqlSchema.sql`
  and is applied as-is; change it in place and reset local databases instead of writing migration code.
  The line that still holds: existing user content must not be silently corrupted or deleted — that is
  data loss, not compatibility.
- **Optimise for the next reader, which is future you.** Understandable a year later beats clever;
  correctness, security, and the crypto/upload invariants below still apply at full strength.

### Run everything with Aspire

- `dotnet run apphost.cs` from the repo root starts the AuthTwin, API, frontend
  (`pnpm dev`), PostgreSQL 19, and RustFS together. It requires the Aspire CLI
  (`dotnet tool install -g Aspire.Cli`), a running Docker daemon, and `pnpm`.
  `aspire run` also works with Aspire CLI 17 or later.
- The AppHost is the file-based `apphost.cs`; it registers the API and AuthTwin by path with
  `AddDotnetProject`, so there is no AppHost project or `ProjectReference` to keep in sync.
- Ports are pinned to 8190 (AuthTwin), 5155 (API), and 3001 (frontend) to match
  `frontend/public/env.js`; change them in both places if you move a service.

### Auth twin

- `backend/kroet.ShareIt.AuthTwin` is a local Keycloak stand-in for development. Start it with
  `dotnet run --project backend/kroet.ShareIt.AuthTwin`; it listens on `http://localhost:8190/realms/shareit`.
- The API's `http` launch profile and `frontend/public/env.js` point at it by default. Use the API's
  `keycloak` launch profile to talk to the real Keycloak again.
- It models only the OIDC endpoints this app uses (discovery, JWKS, authorization code + PKCE + DPoP,
  token, refresh, logout) plus a loopback-only `/control` API. See its README before changing auth
  configuration.

### Frontend (SolidJS + Vite)

- Tailwind CSS is the primary styling system; prefer utility classes over custom CSS when possible.
- Prefer native browser elements for UI primitives where possible; use the Lucide icon set
  (`~icons/lucide/*`) instead of text glyphs as icons.
- Routes: `/` composer, `/links` owner links list (authenticated), `/imprint` and `/privacy`
  legal pages, `/s/:packageId` share gate + document, `*` not found. Route wiring lives in
  `src/shared/routes/route-tree.tsx`.
- `/s/:packageId` is UUID-only. Access codes are a composer mode, not a link: the server generates,
  stores and resolves only the three-character locator, while the three-character client secret is
  generated in the browser and never sent. Code-mode packages are single-use, expire after ten
  minutes, require an unlock proof at creation, and are burned after five failed proofs.
- Guests can create links, but only authenticated users can list or delete them.
- A successful open returns a short-lived, package-wide `X-Access-Session` bearer token (15 minutes)
  used for re-fetches and downloads; it is stored in `sessionStorage`, never in a URL, and is cleared on
  a download 401 or package-gone response. See `frontend/AGENTS.md`.
- Client-side encryption is on by default: one generated passphrase per package, a salt derived from the package id,
  the `SIE3` frame container (4 MiB frames, deterministic per-item sealing) and per-item framed `meta`;
  the API only ever sees opaque bytes and a hash of the `X-Unlock-Proof` verifier. Custom
  passphrases require 16 characters. See `frontend/AGENTS.md`, `docs/crypto.md` and
  `docs/upload-download.md`.
- Security headers, including the `Content-Security-Policy`, are set by Traefik
  not by the image's nginx. Keep inline `<script>`/`<style>` out of `index.html` — anything that must run
  before first paint goes in `public/` (see `public/theme.js`) — so the policy stays a static string.
  See `frontend/AGENTS.md`.

### Backend (.NET)

- NuGet versions for backend projects are centralized in `backend/Directory.Packages.props` (Central Package Management). Project files list packages without a `Version`; add or bump versions only there. Check for updates with `dotnet list kroet.ShareIt.slnx package --outdated` from `backend/`.
- Short-code locator resolution is limited per remote IP (IPv6 by /64); there is no process-wide
  lookup budget. Lookup and allocation outcomes are emitted as bounded metrics. Keep those labels
  free of locators and package IDs. The server stores only the three-character locator; the client
  secret of the six-character user code never reaches the API.
- Package reads, upload-limit reads, owner list/delete, short-code lookups, uploads and downloads
  are all partitioned on the remote IP only. Package ids must never become limiter labels/keys.
  JSON create/resolve bodies are capped at 16 KiB/1 KiB before model binding; every `/api` response
  defaults to `Cache-Control: no-store`.
- Production startup validates auth, exact hosts/origins and forwarded-header trust, and rejects
  unsafe configuration. `UploadSettings:StorageQuotaMb` is a best-effort logical quota checked
  before streaming an upload; concurrent overshoot is accepted and covered by disk headroom.
- Stored unlock verifiers are `sha256:<64-lowercase-hex>`; raw proofs are accepted only at the API
  boundary and for the code-mode creation pre-check. DPoP accepts public ES256 proofs only.
- The AppHost's Aspire package versions live in the `#:package` directives at the top of `apphost.cs`; keep them in lockstep and check them with `dotnet list apphost.cs package --outdated` from the repo root.
- `kroet.ShareIt.Api/Dockerfile` copies `Directory.Packages.props` before `dotnet restore`; add any new central build file to that restore layer too.
- Endpoint integration tests boot the real API with `WebApplicationFactory<Program>` (`kroet.ShareIt.Api.IntegrationTest/Endpoints/`) against the real PostgreSQL and RustFS containers. They share those containers, reset the database per test, and use a unique S3 bucket per test; authentication is provided by the `X-Test-User` header (see `Infrastructure/ShareItApiTestBase.cs`).
- The endpoint, Postgres, and S3 integration tests require a running Docker daemon (Testcontainers). The S3 tests use a RustFS container.
- Test clocks use `FakeTimeProvider` from `Microsoft.Extensions.TimeProvider.Testing` (version in `Directory.Packages.props`); advance it with `SetUtcNow`/`Advance` rather than writing a custom `TimeProvider`.
- When an OTLP endpoint is configured, the API pushes OpenTelemetry metrics, traces and logs via `OTEL_EXPORTER_OTLP_ENDPOINT` (see `docs/observability.md`). It exposes no metrics endpoint. Database-derived gauges come from the SQL store only and refresh only when metrics export is enabled. Metric labels are aggregate-only: never add package, user or content identifiers as labels. Traces and logs may contain opaque package/content IDs from request URLs, but never tokens, unlock proofs, user IDs, filenames or content.

## Pull requests

- The `main` ruleset requires a linear history and the `Test backend`/`Test frontend` checks.
  Only repository admins can bypass it.
- PRs do not need a backwards-compatibility story for the API, the schema, or the storage format:
  state the new behaviour plainly and change it in place.
- Head branches are deleted automatically after merge.

## Code Style Guidelines

### General

- Follow existing patterns in each area (backend vs frontend).
- Keep changes scoped and consistent with the surrounding file.
- Prefer small, well-named helper methods over large methods when logic grows.

### Data and API boundaries

- The backend exposes REST endpoints under `/api/v1/content`.
- The frontend can generate an api client by calling `pnpm generate:open-api`

## What to do when uncertain

- Read a nearby file and follow its patterns instead of inventing new ones.
- Keep changes minimal and focused; avoid large refactors without request.
- If new tooling is needed, add it explicitly and document it here.
