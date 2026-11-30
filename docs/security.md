# Security configuration and smoke checks

This is a checklist, not a policy framework. The API fails closed on unsafe
production configuration; the deployment invariants live in `../server-config`.

## Expected production invariants

- `Auth:Authority` and `Auth:Audience` are set; `Auth:RequireHttpsMetadata` and
  `Auth:Dpop:Required` are true.
- `AllowedHosts` names the API host exactly plus `127.0.0.1` for the
  in-container health probe; `Cors:AllowedOrigins` contains only
  the SPA origin. Neither list contains `*`.
- `ForwardedHeaders:TrustAll` is false and `ForwardedHeaders:KnownNetworks`
  contains the Docker `proxy` network CIDR. Traefik keeps the public `Host` and
  sanitizes client-supplied `X-Forwarded-*`.
- `UploadSettings:StorageQuotaMb` is set below the space available to RustFS.
- `BlobStorage:S3:CreateBucket` is false; the private `shareit-content` bucket
  and its bucket-scoped policy are created out of band.
- DPoP proofs are public ES256 JWTs with bounded `iat`/`jti`. The process-local
  replay cache is capped at 10,000 entries and sweeps expired entries. The cap
  is a deliberate availability/memory tradeoff: a self-registered attacker can
  temporarily force rejection of new proofs, but replayed keys are always
  rejected.

## Response headers

Traefik owns the edge headers: HSTS, `X-Content-Type-Options`, frame denial,
`Permissions-Policy`, `X-Robots-Tag` and the SPA CSP. The SPA router additionally
sends `Referrer-Policy: no-referrer`. Every `/api` response defaults to
`Cache-Control: no-store`; token-bearing responses set it explicitly as well.

## Smoke checks

```sh
# Production startup must fail when auth, hosts or proxy trust are incomplete.
ASPNETCORE_ENVIRONMENT=Production dotnet run --project backend/kroet.ShareIt.Api

# Forwarded headers must not let a direct caller choose a limiter partition.
curl -i -H 'X-Forwarded-For: 198.51.100.10' \
  -H 'Content-Type: application/json' \
  -d '{"Code":"ABC"}' \
  https://api.shareit.kroet.de/api/v1/content/package/code/resolve

# Public health probes should be blocked at the edge; container probes use
# http://127.0.0.1:8080/health/ready directly.
curl -i https://api.shareit.kroet.de/health/ready

# The SPA must send no referrer on tracker requests and no /s/ pageviews.
# In browser devtools, open a share link and inspect the network panel.
```

DPoP login still requires the reconstructed `https` scheme and host: after any
proxy or network change, verify a login and one authenticated request.
