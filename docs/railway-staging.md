# Staging on Railway (DEC-124)

Staging is a separate environment: its own database, buckets, secrets and identity keys. Nothing is shared with local development or
production, and nothing in this file is a secret. Staging uses Paystack **test mode only** and real email through Resend.

## Services

| Service | Source | Notes |
|---------|--------|-------|
| `Postgres` | Railway PostgreSQL **16** | Superuser `postgres` is used only by the migrator's `bootstrap` step |
| `migrator` | `deploy/railway/migrator.Dockerfile` | Runs `bootstrap` (idempotent), `migrate`, `seed-catalog`, then exits; restart policy **Never** |
| `api` | `deploy/railway/api.Dockerfile` | Public domain; listens on `PORT`; health check `/health/ready` |
| `worker` | `deploy/railway/worker.Dockerfile` | No public domain, no volume |
| `web` | `deploy/web.Dockerfile` | Public domain; `VITE_API_URL` is a build argument |
| Buckets | S3-compatible (two buckets) | `objects` (attachments, exports, invoices) and `retention` (audit checkpoint copies) |

Each service sets `RAILWAY_DOCKERFILE_PATH` to its Dockerfile; the build context is the repository root.

## Settings

Generated secrets are created on the operator's machine and sent straight to Railway with the Railway CLI, never printed or committed.
The owner enters the third-party keys (Resend, Paystack `sk_test_`) in the Railway dashboard.

| Setting | Service | Value |
|---------|---------|-------|
| `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` | api / worker | `Staging` |
| `Proxy__TrustForwardedHeaders` | api | `true` (the API is reachable only through Railway's proxy) |
| `ConnectionStrings__App`, `__Platform`, `__Control` | api, worker | `Host=postgres.railway.internal;Database=railway;Username=ti_app` (etc.) with generated passwords |
| `ConnectionStrings__Identity` | api | role `ti_identity` |
| `TI_SUPERUSER_CONNECTION`, `TI_MIGRATOR_CONNECTION`, `TI_CONTROL_CONNECTION`, `TI_*_PASSWORD` | migrator | same generated passwords |
| `Paging__CursorKey`, `Storage__LinkKey`, `Billing__InboxKey`, `Invitations__TokenKey`, `Billing__Simulator__SigningSecret` | api, worker | generated |
| `Audit__CheckpointKey` (+ `Audit__CheckpointKeyId=staging-checkpoint-key`) | worker | generated |
| `Identity__SigningKey`, `Identity__EncryptionKey` | api | generated (RSA PKCS#8, 32 random bytes) |
| `Storage__Provider=s3`, `Storage__S3__ServiceUrl`, `__Bucket`, `__AccessKey`, `__SecretKey`, `__Region`, `__PathStyle=false` | api, worker | from the objects bucket (virtual-host addressing) |
| `Audit__RetentionS3__Bucket`, `__AccessKey`, `__SecretKey` | worker | the retention bucket and its own credentials (Railway issues keys per bucket) |
| `Identity__Issuer` | api | `https://<api domain>/` |
| `Identity__LoginUrl`, `Identity__WebAppUrl`, `Cors__AllowedOrigins__0`, `Billing__ReturnUrl` | api (+ worker for billing) | the web domain |
| `Identity__Clients__0__*` | api | client `trustedinventory-pwa`, redirect `https://<web>/callback` and `https://<web>/reauth.html`, post-logout `https://<web>/` |
| `Identity__Mail__Transport=resend-api`, `__ApiKey`, `__FromAddress`, `__FromName`, `__ReplyTo` | api | Resend (owner enters the key) |
| `Billing__Provider=paystack`, `Billing__Paystack__SecretKey` | api, worker | Paystack **test** key (owner enters it) |
| `Platform__SuperAdministratorSubjects__0` | api, worker | the owner's account id, after the owner registers |
| `Auth__Audience`, `Auth__ReauthAudiences__0/1` | api | `trustedinventory-api`, `trustedinventory-pwa` |
| `VITE_API_URL` | web | `https://<api domain>` |

Rate limits, sign-up limits, export window and backup retention keep their production defaults on staging (no development overrides).

## First deployment

1. Deploy `Postgres`, then `migrator`: its log ends with `schema at <latest migration>` and the fixture plans.
2. Deploy `api`, `worker`, `web`. `GET https://<api>/health/ready` returns 200.
3. The owner creates an account on the web app (email confirmation through Resend, then an authenticator).
4. Set `Platform__SuperAdministratorSubjects__0` to that account's id on `api` and `worker`; redeploy both.
5. In the platform console, give each plan an NGN price (the fixture prices are in the test currency XTS and are never offered).
6. Paystack (test mode) webhook URL: `https://<api>/api/v1/webhooks/billing/paystack`.

## Every later deployment

Railway rebuilds the services from `main`. Redeploy `migrator` first when a change adds a migration; the API's readiness check reports
not ready until the required migration is applied.
