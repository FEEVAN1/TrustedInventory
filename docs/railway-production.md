# Production on Railway (DEC-128)

Production was created on 10-11 December 2026, with the same layout as staging (`docs/railway-staging.md`, DEC-124). It is a separate
Railway project: its own database, buckets, secrets and identity keys. Nothing in this file is a secret.

**Free trials only.** No payment can be taken: billing uses Paystack in **test mode**, and the catalog holds only the seeded plans,
priced in the test currency XTS. Paystack charges only NGN, so checkout and plan changes refuse every price ("Price not found"). Every
new workspace gets the plan's 14-day trial. **Do not add NGN prices in production** until live payments are approved (D09, DEC-040,
DEC-068). Startup refuses a live key (`sk_live_`) and `Billing:LiveCheckoutEnabled` in any case.

| | |
|---|---|
| Web app | https://trustedinventory.com.ng |
| API | https://api.trustedinventory.com.ng |
| Railway project | `TrustedInventory Production` (environment `production`) |
| Source | `FEEVAN1/TrustedInventory`, branch `main`: every merge rebuilds staging **and** production |

## Services

The same services as staging, each with the same Dockerfile, restart policy and health check:

| Service | Source | Notes |
|---------|--------|-------|
| `Postgres` | Image `ghcr.io/railwayapp-templates/postgres-ssl:16` | Volume at `/var/lib/postgresql/data`, `PGDATA=/var/lib/postgresql/data/pgdata` |
| `migrator` | `deploy/railway/migrator.Dockerfile` | `bootstrap`, `migrate`, `seed-catalog`, then exits; restart policy **Never** |
| `api` | `deploy/railway/api.Dockerfile` | Health check `/health/ready` (timeout 300 s) |
| `worker` | `deploy/railway/worker.Dockerfile` | Restart on failure (10 retries) |
| `web` | `deploy/web.Dockerfile` | Health check `/` |
| Buckets | `ti-objects`, `ti-retention` (region `iad`, US East) | Separate credentials per bucket |

## Settings that differ from staging

All the other settings follow the staging table, with `staging.` removed from every address.

| Setting | Service | Production value |
|---------|---------|------------------|
| `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` | api / worker | `Production` |
| Every generated secret (role passwords, `Paging__CursorKey`, `Storage__LinkKey`, `Billing__InboxKey`, `Invitations__TokenKey`, `Billing__Simulator__SigningSecret`, `Audit__CheckpointKey`, `Identity__SigningKey`, `Identity__EncryptionKey`, `POSTGRES_PASSWORD`) | | Newly generated for production; none is shared with staging |
| `Audit__CheckpointKeyId` | worker | `production-checkpoint-key` |
| `Storage__S3__*`, `Audit__RetentionS3__*` | api, worker | Production buckets and their own credentials |
| `Identity__Issuer` | api | `https://api.trustedinventory.com.ng/` |
| `Identity__LoginUrl`, `Identity__WebAppUrl`, `Cors__AllowedOrigins__0`, `Billing__ReturnUrl`, `Identity__Clients__0__*` | api, worker | `https://trustedinventory.com.ng` (no `www`) |
| `Identity__Mail__FromName` | api | `TrustedInventory` |
| `Billing__Provider=paystack`, `Billing__Paystack__SecretKey` | api (worker references it) | The Paystack **test** key (the same Paystack account as staging) |
| `Identity__Mail__ApiKey` | api | The Resend key (the same Resend account and sending domain as staging) |
| `Support__Contact` | api | `hello@trusted.com.ng`. Staging also needs it (added 10 Dec 2026); without it the public service status says "Not configured" |
| `VITE_API_URL`, `API_ORIGIN` | web | `https://api.trustedinventory.com.ng` |
| `VITE_ENVIRONMENT_NOTICE` | web | `none` (no footer notice) |
| `Platform__SuperAdministratorSubjects__0` | api, worker | The owner's production account id, set after the owner signs up |

## Domains and DNS

DNS is in Cloudflare, in the same zone as staging (name servers `micah` and `monroe`). Each record is **DNS only**. Staging's records do not
cover production: every name needs its own record, and the targets and verification values belong to the production project.

| Type | Name | Value |
|---|---|---|
| CNAME | `@` | the web service's Railway target (Cloudflare flattens it at the root) |
| CNAME | `api` | the API service's Railway target |
| TXT | `_railway-verify` | the whole `railway-verify=…` value for the root domain |
| TXT | `_railway-verify.api` | the whole `railway-verify=…` value for `api` |

`railway domain <name> --service <svc> --port 8080 --json` prints the targets and values. Check the records on Cloudflare's own server
(`nslookup -type=TXT _railway-verify.trustedinventory.com.ng micah.ns.cloudflare.com`). If the zone's SOA serial does not change after
an edit, the change was not saved in this zone. `www` has no record: sign-in accepts only the root domain, so `www` should be a Cloudflare
redirect to `https://trustedinventory.com.ng`, not a second copy of the app.

## First deployment (done 10-11 Dec 2026)

1. Create `Postgres` from the image, set `POSTGRES_PASSWORD`, add the volume.
2. Create `migrator`, `api`, `worker` and `web` as **empty** services, so they do not build before their settings exist. Apply the
   settings and service settings, then connect each one to the repository (`serviceConnect`, branch `main`).
3. The migrator log ends with `schema at <latest migration>` and `seeded fixture plan …`. The `libgssapi_krb5.so.2` lines are a harmless
   PostgreSQL driver warning.
4. Add the DNS records; Railway issues the certificates within minutes.
5. Owner: create an account, then set `Platform__SuperAdministratorSubjects__0` on `api` and `worker` and start a new deployment of
   both (`serviceInstanceDeployV2`). Sign out and in.
6. Owner: rename the seeded plans in the platform console (DEC-117) to Personal, SMEs and Enterprise, so "fixture" is not shown. Add no
   NGN price.

Checks run on 11 Dec 2026:
- The About, FAQ, legal and Contact browser tests (`TI_WEB_URL`/`TI_API_URL` set to production), 10 of 10 passed.
- HTTP redirects to HTTPS; TLS 1.1 is refused.
- HSTS, CSP, nosniff and no-referrer headers are present.
- CORS allows the production origin only.
- Unauthenticated and forged-token requests are refused; unsigned Paystack and simulator webhooks are refused.
- Metrics are not public; the sign-in server offers only the authorization code flow with S256 PKCE; no footer notice is shown.

## Working with it

The Railway CLI notes in `docs/railway-staging.md` apply. The repository folder stays linked to **staging**. For production, link a
separate folder (`railway link`) or call `railway api` with the production project, environment and service ids, so a command meant for
staging never reaches production.

## Still open before paid customers

- Live payments: a Paystack test payment proven on staging, owner approval (D09), then a deliberate change to the live-key refusal.
- Backups beyond Railway's volume (DEC-080 drill, 35-day schedule, D06), monitoring of `/platform/v1/metrics`, and a second API instance
  (`docs/deployment-checklist.md`).
- Medical policies need QA validation before medical customers rely on them (M5).
