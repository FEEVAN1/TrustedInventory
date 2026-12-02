# TrustedInventory

Multi-tenant warehouse and inventory management for general goods and pharmaceutical operations.
Built to `TrustedInventory_Implementation_Specification_updated.pdf` (v3.0 SaaS, 7 November 2026); v2.0 is
kept for traceability of DEC-001 to DEC-031.

**Status: M3 (outbound) gate met; M4 (general operations) gate met.** Sign-in with OIDC and MFA, tenants and memberships,
roles and permissions, row-level tenant isolation, warehouses/zones/bins, the product catalog, configuration
versions, the hash-chained audit trail, idempotency and the outbox worker (M1); self-service signup with a
resumable provisioning job, invitations and ownership transfer, the access-mode pipeline, entitlement and quota
gates, abuse limits and the setup checklist API (S1); and purchase orders, GS1 receiving into quarantine or
staging, the append-only stock ledger with eligibility and scheduled reconciliation, and scan-confirmed
putaway (M2); and outbound orders, FEFO/FIFO/LIFO allocation into reservations, scan-confirmed picking with
unpick, dispatch with in-transaction rechecks and rework tasks, and the reservation-expiry worker (M3); and
independent approvals with re-authentication, adjustments, bin and warehouse transfers, blind counts with bin
locks, customer returns, evidence attachments and signed asynchronous exports (M4) are implemented. Object
storage and malware scanning are labelled simulators. Recall, excursion and telemetry holds arrived with M5.
**M5 (medical) code complete; gate not yet assessed** (DEC-075 to DEC-078): QA quality hold, release and disposition with MED-001 eligibility checks, recalls that block stock at once and close only with QA approval, telemetry devices with rotating credentials, excursions with automatic holds, stale-telemetry blocking, late-reading shipment flags, tenant alerts, and lot traceability. Devices are simulated (D07); medical policies (D04) need QA validation.
**M6 (release readiness) in progress** (DEC-079 to DEC-101): structured JSON logs and Prometheus metrics, a backup restore drill
with deletion replay, ledger reconciliation and audit verification, an opt-in section 18 benchmark, and the web app for
receive-to-dispatch, the QA inbox and alerts, plus the rest of the screen inventory: catalog, locations, transfers, counts,
adjustments, returns, tasks, recalls, traceability, temperature devices, team, settings, audit, exports, billing and the workspace
checklist, ownership transfer and closure (DEC-085). Its browser tests pass at handheld and desktop widths against the Compose
stack: AT-UI-01 receive-to-dispatch with a lost-answer retry, AT-UI-02 every screen, AT-UI-03 automated WCAG A and AA rule checks
(axe-core), AT-UI-04 an adjustment approved by a second person after re-authentication, AT-UI-05 team, settings and device
administration (DEC-086), AT-UI-06 transfers and blind counts, AT-UI-07 returns, tasks and bin moves, AT-UI-08 lot putaway, recalls
and traceability, and AT-UI-09 billing and ownership (DEC-087), AT-UI-10 public pages and signup (DEC-088), AT-UI-11 platform
operations and billing consoles (DEC-089), AT-UI-12 lot expiry correction (DEC-090) and AT-UI-13 complimentary access (DEC-094).
Carry-overs closed in M6: medical return release through the return workflow (DEC-091), invoice PDF documents (DEC-092), audit
reordering and external checkpoint verification (AT-AUD-01, DEC-093). The deployment checklist and release evidence pack are in `docs/deployment-checklist.md` and `docs/release-evidence.md`.
Staging and production evidence and the owner's approval of production policies are still needed.
**S3 (lifecycle and service) code complete; its gate waits for the owner to approve the commercial defaults** (DEC-069 to
DEC-074): workspace closure with re-authentication and safety blockers, retention holds and withdrawal, the owner-only tenant
archive export, approved deletion through a database-checked purge role with retained audit evidence, the deletion register and
its replay after a backup restore, tenant-aware rate limits, export concurrency and fair export scheduling, persisted platform
alerts and health signals, the public service status, and per-recipient billing notices.
**S2 (commercial control) stays open:** complete on the labelled simulator, and the Paystack adapter (owner decision D09: Paystack, NGN, prices set in the platform catalog) works in test mode against a labelled Paystack API simulator. The owner's Paystack test-mode run (`docs/paystack-sandbox.md`) is set aside for now (DEC-069). Against the labelled provider simulator: the platform plan catalog; subscription and invoice reads; consented hosted checkout and the billing portal; signed webhooks into an encrypted inbox and the worker that applies them (activation, renewal, past-due grace, disputes and refunds, with security suspension and deletion taking precedence); plan changes at the next billing cycle with downgrade blockers for usage and medical stock; cancellation at period end and resume; daily reconciliation, retained access during a provider outage, payment reminders and the platform billing consoles. Nothing can charge: startup refuses live Paystack keys and live checkout. Passing builds and tests are not evidence that product requirements are met; see
`docs/requirement-test-matrix.csv`.

## Layout

| Path | Contents |
|------|----------|
| `src/TrustedInventory.Domain` | Entities and invariants (no infrastructure dependency) |
| `src/TrustedInventory.Application` | Application services (one per module, called directly by endpoints; DEC-015), validators, access checks |
| `src/TrustedInventory.Infrastructure` | EF Core mapping, tenant unit of work (RLS context), audit chain, idempotency, jobs |
| `src/TrustedInventory.Api` | HTTP API (`/api/v1`), authentication, tenant context, health checks |
| `src/TrustedInventory.Worker` | Outbox delivery, idempotency cleanup, daily audit checkpoints |
| `src/TrustedInventory.Migrator` | Applies `db/migrations` (`migrate`), dev cluster setup (`bootstrap`), synthetic seed (`seed`), deletion register export and replay after a restore (`export-deletion-register`, `replay-deletions`) |
| `db/bootstrap`, `db/migrations` | Cluster bootstrap (superuser, once) and versioned SQL migrations (DEC-025) |
| `db/design/` | M0 draft schema and RLS smoke test (design artefacts, superseded by migrations) |
| `deploy/` | Dockerfiles, web server configuration, stack verification script |
| `web/` | React + TypeScript web app (Vite): the section 17 screen inventory and section 29 tenant surfaces; Playwright tests in `web/e2e` |
| `tests/` | Unit tests and integration tests on real PostgreSQL 16 (Testcontainers) |
| `docs/openapi.yaml` | API contract (OpenAPI 3.1, contract-first) |
| `docs/` | Data dictionary, ER model, migration design, enums, permissions, test matrix, operations |
| `DECISIONS.md` | Engineering decisions and open owner decisions |
| `AGENTS.md` | Conventions, milestone gates, rules for contributors and coding agents |

## Prerequisites

- .NET SDK 10.0.201 or a later 10.0.2xx patch (pinned in `global.json`)
- Node.js 24 with npm
- Docker (integration tests start a PostgreSQL 16 container; the dev stack runs in Compose)

## Build and test

All commands run from the repository root. Each was run successfully during M1.

```powershell
dotnet build TrustedInventory.slnx          # warnings are errors
dotnet test TrustedInventory.slnx           # unit + integration; Docker must be running

npx --yes @redocly/cli@2.0.8 lint docs/openapi.yaml

cd web; npm ci; npm run build; cd ..
```

Build into the repository's own `bin`/`obj` folders. On this machine, `--artifacts-path` pointing under the
user profile fails (the profile path contains non-breaking spaces and becomes too long), and tests that
locate the repository root fail when built outside it.

**Continuous integration** (`.github/workflows/ci.yml`, DEC-107) runs the same commands on GitHub for pushes to `main` and the
milestone branches and for pull requests into `main`: locked restore, build with warnings as errors, unit tests, integration tests
on PostgreSQL 16 (Testcontainers), the contract lint and the web build. Test results are kept as a run artifact for 14 days. The
browser tests and the opt-in benchmark are not run there; they need the Compose stack and a `.env`.

## Development stack (Docker Compose)

Starts PostgreSQL 16, cluster bootstrap, migrator, a synthetic seed, the API (which is also the sign-in issuer and seeds the
OTP-required synthetic users in Development, DEC-114), the worker, the web app and the Mailpit mail simulator.

```powershell
# 1. Create .env from the template and replace every placeholder with a random value
#    (keys: [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)))
Copy-Item .env.example .env

# 2. Start everything
docker compose up -d --build

# 3. Verify: sign-in with password + TOTP through the API's issuer, token claims, /me, tenant isolation
powershell -NoProfile -ExecutionPolicy Bypass -File deploy/verify-stack.ps1 -EnvFile .env -User alice

# 4. Browser tests (AT-UI-01 to AT-UI-19) at handheld and desktop widths, about an hour. The API must be on Mailpit. On a machine short of memory run
#    one file at a time: npx playwright test e2e/<file>.spec.ts --project=desktop
#    Confirm first with `docker compose ps` that api and worker are running.
cd web; npx playwright install chromium; npm run test:e2e; cd ..

# A development volume created before DEC-086 is owned by root and refuses uploads and exports; remove it once with step 5.

# 5. Stop and remove data
docker compose down -v
```

Building the images is memory-heavy. If Docker stops the build for low memory, close other programs and run it again.

| Service | URL |
|---------|-----|
| API | http://localhost:8081 (`/health/ready`, `/api/v1/...`) |
| API contract (Swagger UI, Development only, DEC-103) | http://localhost:8081/swagger (Authorize signs in with a development user) |
| Sign-in (in-house issuer, DEC-114) | http://localhost:5173/login and the other account pages; issuer and discovery at http://localhost:8081/.well-known/openid-configuration. **Create account** registers a new user; accounts survive restarts (they are in the database) |
| Mail simulator (Mailpit, development only) | http://localhost:8025 (confirmation and password reset links; nothing is sent out) |
| Real email (Resend, opt-in, DEC-111) | `docker compose -f docker-compose.yml -f docker-compose.resend.yml up -d --no-deps --force-recreate api` sends the identity emails through Resend; `RESEND_*` in `.env`, sender on a Resend-verified domain. Browser tests need Mailpit. |
| Web | http://localhost:5173 (light-blue theme, DEC-104) |
| PostgreSQL | localhost:55432 |

Synthetic users: `platform-admin` (platform operations), `billing-operator` (platform billing), `super-admin` (platform Super Admin: operations and billing, DEC-119), `alice`, `quinn`, `bob`, sharing the password and TOTP seed from `.env`.
No hosts-file entry is needed: tokens name `http://localhost:8081/` as issuer (DEC-114). All data is
synthetic; the outbox sink and checkpoint retention store are simulations.

## Database checks

```powershell
# Apply the M0 draft schema to a throwaway PostgreSQL 16 container and run the RLS smoke checks
powershell -NoProfile -ExecutionPolicy Bypass -File db/design/run-smoke.ps1
```
