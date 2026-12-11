# Staging on Railway (DEC-124)

Staging is a separate environment: its own database, buckets, secrets and identity keys. Nothing is shared with local development or
production, and nothing in this file is a secret. Staging uses Paystack **test mode only** and real email through Resend.

| | |
|---|---|
| Web app | https://staging.trustedinventory.com.ng |
| API | https://api.staging.trustedinventory.com.ng |
| Railway project | `TrustedInventory Staging` (its one environment is named `production` by Railway; it is staging) |
| Source | `FEEVAN1/TrustedInventory`, branch `main`: every merge rebuilds the services |

`trustedinventory.com.ng` itself is not used by staging; it is production (`docs/railway-production.md`, DEC-128).

## Services

| Service | Source | Notes |
|---------|--------|-------|
| `Postgres` | Image `ghcr.io/railwayapp-templates/postgres-ssl:16` | Railway's database template defaults to a newer major version; the image is pinned to **16** (the version the project is built and tested on). Superuser `postgres` is used only by the migrator's `bootstrap` step |
| `migrator` | `deploy/railway/migrator.Dockerfile` | Runs `bootstrap` (idempotent), `migrate`, `seed-catalog`, then exits; restart policy **Never** |
| `api` | `deploy/railway/api.Dockerfile` | Custom domain; listens on `PORT` (8080); health check `/health/ready` (timeout 300 s) |
| `worker` | `deploy/railway/worker.Dockerfile` | No domain, no volume; restart on failure (10 retries) |
| `web` | `deploy/web.Dockerfile` | Custom domain; `VITE_API_URL` is a build argument; health check `/` |
| Buckets | Railway buckets `ti-objects`, `ti-retention` (S3-compatible, region `iad`) | Endpoint `https://t3.storageapi.dev`, virtual-host addressing, **separate credentials per bucket** |

Each service's Dockerfile path is set in its service settings (and in `RAILWAY_DOCKERFILE_PATH`); the build context is the repository
root.

## Settings

Generated secrets are created on the operator's machine and sent straight to Railway with the Railway CLI, never printed or committed.
The owner enters the third-party keys (Resend, Paystack `sk_test_`) in the Railway dashboard.

| Setting | Service | Value |
|---------|---------|-------|
| `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` | api / worker | `Staging` |
| `Proxy__TrustForwardedHeaders` | api | `true` (the API is reachable only through Railway's proxy) |
| `TI_MIGRATOR_PASSWORD`, `TI_APP_PASSWORD`, `TI_PLATFORM_PASSWORD`, `TI_CONTROL_PASSWORD`, `TI_IDENTITY_PASSWORD` | migrator | generated; the role passwords live here and the other services reference them |
| `TI_SUPERUSER_CONNECTION`, `TI_MIGRATOR_CONNECTION`, `TI_CONTROL_CONNECTION` | migrator | `Host=${{Postgres.RAILWAY_PRIVATE_DOMAIN}};Port=5432;Database=${{Postgres.POSTGRES_DB}};Username=…;Password=…` |
| `ConnectionStrings__App`, `__Platform`, `__Control` | api, worker | same host, `Password=${{migrator.TI_APP_PASSWORD}}` (etc.) |
| `ConnectionStrings__Identity` | api | role `ti_identity` |
| `Paging__CursorKey`, `Storage__LinkKey`, `Billing__InboxKey`, `Invitations__TokenKey`, `Billing__Simulator__SigningSecret` | api (worker references them, e.g. `${{api.Paging__CursorKey}}`) | generated |
| `Audit__CheckpointKey` (+ `Audit__CheckpointKeyId=staging-checkpoint-key`) | worker | generated |
| `Identity__SigningKey`, `Identity__EncryptionKey` | api | generated: an RSA key in **PKCS#8** DER, base64, and 32 random bytes, base64 (see below) |
| `Storage__Provider=s3`, `Storage__S3__ServiceUrl`, `__Bucket`, `__AccessKey`, `__SecretKey`, `__Region=auto`, `__PathStyle=false` | api, worker | the `ti-objects` bucket (`railway bucket credentials --bucket ti-objects --json`); worker references the api's keys |
| `Audit__RetentionS3__Bucket`, `__AccessKey`, `__SecretKey` | worker | the `ti-retention` bucket and its own credentials |
| `Identity__Issuer` | api | `https://api.staging.trustedinventory.com.ng/` |
| `Identity__LoginUrl`, `Identity__WebAppUrl`, `Cors__AllowedOrigins__0`, `Billing__ReturnUrl` | api (+ worker for billing) | `https://staging.trustedinventory.com.ng` (`/login`, `/billing/return`) |
| `Identity__Clients__0__*` | api | client `trustedinventory-pwa`, redirects `…/callback` and `…/reauth.html`, post-logout `…/` on the web domain |
| `Identity__Mail__Transport=resend-api`, `__ApiKey`, `__FromAddress`, `__FromName`, `__ReplyTo` | api | Resend; the owner enters the key and the sender (`no-reply@trusted.com.ng`, a domain verified in Resend) |
| `Billing__Provider=paystack`, `Billing__Paystack__SecretKey` | api (worker references the key) | Paystack **test** key, entered by the owner; startup refuses live keys |
| `Platform__SuperAdministratorSubjects__0` | api, worker | the owner's account id (see "Finding an account id") |
| `Auth__Audience`, `Auth__ReauthAudiences__0/1` | api | `trustedinventory-api`, `trustedinventory-pwa` |
| `Support__Contact` | api | `hello@trusted.com.ng`, the address the public service status gives (without it: "Not configured") |
| `VITE_API_URL`, `API_ORIGIN` | web | `https://api.staging.trustedinventory.com.ng` |
| `VITE_ENVIRONMENT_NOTICE` | web | Footer line (DEC-125): "Staging environment: payments run in Paystack test mode and no real charges are made."; `none` hides it (production) |

Rate limits, sign-up limits, export window and backup retention keep their production defaults on staging (no development overrides).

Generating the two identity keys (Git Bash; OpenSSL 3 writes PKCS#1 by default, which the API refuses, so convert with `pkcs8 -topk8`):

```bash
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 | openssl pkcs8 -topk8 -nocrypt -outform DER | base64 -w0 \
  | railway variable set Identity__SigningKey --stdin --service api --skip-deploys
openssl rand -base64 32 | tr -d '\n' | railway variable set Identity__EncryptionKey --stdin --service api --skip-deploys
```

Check a secret by its length or prefix only (for example a Paystack key must start with `sk_test_`), never by printing it.

## Domains and DNS

DNS for `trustedinventory.com.ng` is served by **Cloudflare** (name servers `micah` and `monroe.ns.cloudflare.com`); Whogohost is the
registrar only, so records added in its DNS panel have no effect. Railway gives each custom domain a CNAME target and a TXT ownership
record (`railway domain <name> --service <svc> --port 8080 --json` prints both):

| Type | Name | Notes |
|---|---|---|
| CNAME | `staging`, `api.staging` | **DNS only** (grey cloud). With Cloudflare's proxy on, Railway cannot verify the record or issue its certificate, and Cloudflare's free certificate does not cover two-level names such as `api.staging` |
| TXT | `_railway-verify.staging`, `_railway-verify.api.staging` | The whole `railway-verify=…` value; a value missing its last character fails verification |

Check the records against Cloudflare's own servers, not a public resolver that may still cache an earlier "not found". Railway issues the
certificates once both records are in place (a few minutes).

## First deployment

1. Deploy `Postgres`, then `migrator`: its log ends with `schema at <latest migration>` and the fixture plans.
2. Deploy `api`, `worker`, `web`. `GET https://api.staging.trustedinventory.com.ng/health/ready` returns 200.
3. The owner creates an account on the web app (email confirmation through Resend, then an authenticator).
4. Set `Platform__SuperAdministratorSubjects__0` to that account's id on `api` and `worker`; redeploy both. The owner signs out and in.
5. In the platform console, give each plan an NGN price (the fixture plans, named "… (fixture)", have prices in the test currency XTS
   and are never offered at checkout).
6. Paystack (test mode) webhook URL: `https://api.staging.trustedinventory.com.ng/api/v1/webhooks/billing/paystack`. A first payment
   completes without it (DEC-122); renewals, failures and cancellations need it.

## Every later deployment

Railway rebuilds the services from `main` on every merge, including the migrator, which re-applies nothing that is already applied. When
a change adds a migration the API reports not ready until the migrator has run, so its health check can fail while the migrator is still
building; redeploy the API after the migrator finishes if that happens.

## Working with the Railway CLI

Railway CLI 5.76.2 (`npm i -g @railway/cli@5.76.2 --allow-scripts=@railway/cli`), signed in with `railway login`, run from Git Bash in
the repository (the project is linked there).

- **Paths:** set `MSYS_NO_PATHCONV=1`, or Git Bash rewrites arguments such as `/var/lib/postgresql/data` into Windows paths.
- **Secrets:** `railway variable set KEY --stdin --service <svc> --skip-deploys`, value on standard input; never on the command line.
- **Service settings** (Dockerfile path, restart policy, health check): `railway environment edit --service-config` reports "No changes
  to apply" for these, so use the API:
  `railway api 'mutation($s:String!,$e:String!,$i:ServiceInstanceUpdateInput!){serviceInstanceUpdate(serviceId:$s,environmentId:$e,input:$i)}' --raw-var s=<service id> --raw-var e=<environment id> --var 'i={"restartPolicyType":"NEVER"}'`.
- **Deploying after a variable change:** `railway service redeploy` repeats the previous deployment **with its old variables**. Start a
  new deployment instead:
  `railway api 'mutation($s:String!,$e:String!){serviceInstanceDeployV2(serviceId:$s,environmentId:$e)}' --raw-var s=<service id> --raw-var e=<environment id>`.
- **Variables added in the dashboard** stay as staged changes until someone presses Deploy; the CLI does not see them. List them with
  `environmentStagedChanges(environmentId)` and apply them with `environmentPatchCommitStaged(environmentId, commitMessage, skipDeploys)`.
- **Database volume:** the Postgres data directory is created with the password in force on the first start. Change
  `POSTGRES_PASSWORD` only before that start, or with `ALTER ROLE` afterwards.

## Finding an account id

The id is the `subject` field of `GET /api/v1/me` (browser developer tools, Network tab, request `me`). To query the database instead,
register a dedicated SSH key, connect without changing the local SSH configuration, and remove the key afterwards:

```bash
ssh-keygen -q -t ed25519 -N "" -C ti-staging-lookup -f ~/.ssh/ti_staging_lookup
railway ssh keys add --key ti-staging-lookup --name ti-staging-lookup
railway ssh config --service Postgres -i ~/.ssh/ti_staging_lookup --dry-run   # prints the User for ssh.railway.com
ssh -i ~/.ssh/ti_staging_lookup -o StrictHostKeyChecking=accept-new -o UserKnownHostsFile=<temporary file> <user>@ssh.railway.com \
  'psql -U postgres -d railway -At -c "select id, user_name, email_confirmed from idp.\"user\" order by created_at"'
railway ssh keys remove <fingerprint>; rm ~/.ssh/ti_staging_lookup ~/.ssh/ti_staging_lookup.pub
```
