# CaratFlow

ERP, inventory and bookkeeping for Indian jewellery retailers, wholesalers and manufacturers.
Backend: ASP.NET Core Web API (`Api/`). Frontend: Angular (`Ui/`).

## Tests and CI

GitHub Actions (`.github/workflows/ci.yml`) runs on every push to any branch, and by hand from the
Actions tab ("Run workflow"). It has three independent jobs:

- **API**: restore, build and `dotnet test` of `Api/CaratFlow.Api.slnx`. The tests start their own
  PostgreSQL in Docker (Testcontainers), so they need no database or settings.
- **UI**: `npm ci`, the icon check, the app and `cf-ui` unit tests, lint, and both builds.
- **Images**: the production smoke test, `ops/ci/smoke.sh` (below), after the tests of the CI
  scripts themselves (`ops/ci/test-ci-scripts.sh`).

Each run's summary page shows the test counts (and the smoke test's phase durations). If a test job
fails, its test results are attached to the run as an artifact for 7 days.

A second workflow, **Packages** (`.github/workflows/packages.yml`), runs every Monday on `main` and by
hand. It looks for known vulnerabilities (`ops/ci/packages-check.sh`):

- npm: packages in `Ui/package.json` `dependencies` (they reach the shop's browser) fail from
  **high**; build and lint tools (`devDependencies`) are only listed.
- NuGet: `CaratFlow.Api` fails from **High**, direct or transitive; `CaratFlow.Api.Tests` is only listed.
- If a check cannot run (no network, unreadable output), the run fails: that never counts as clean.

It only reads: it changes no package and opens no pull request. When it goes red, read the run
summary and update the package by hand in a normal commit.

To run the same checks locally:

```bash
# API: needs the .NET 11 SDK and a running Docker
dotnet test Api/CaratFlow.Api.slnx

# UI: needs Node 26
cd Ui
npm ci
npm test -- --watch=false   # icon check, then app and cf-ui tests, once
npm run lint
npm run build
npx ng build cf-ui
```

### Production smoke test

`ops/ci/smoke.sh` builds both images from the Dockerfiles and starts `db`, `migrate`, `api` and `ui`
from `docker-compose.prod.yml` with the override `ops/ci/compose.ci.yml`. Everything is named
`cfci2` (compose project, containers, volume, network, images), the ports are bound to 127.0.0.1 only,
and the env file (random secrets, made from every name in `.env.example`) and a self-signed
certificate live in a temp folder outside the repo. It then:

1. creates a client with `client create … --owner-password-stdin` (the documented command);
2. checks through NGINX on HTTPS: the served certificate, the page and its main script, an app route,
   HTTP → HTTPS redirect, the security headers, missing scripts/styles → 404 (not the page), no gzip on
   `/api`, sign-in (with the refresh cookie's flags), a signed-in read, a wrong password → 401;
3. starts the API image with the owner login and expects it to refuse (D17);
4. runs `migrate` a second time and expects exit 0 with schema, grants and journal unchanged.

Before it creates anything it checks that none of its names exist, its ports are free and its subnet
overlaps no Docker network; if one is taken it stops (exit 3) without touching anything. It always
cleans up only its own containers, volume, network and two images (also on a failure or Ctrl+C), and
prints the containers' logs with secrets hidden when it fails. It never pushes an image.

Locally (Docker, bash, curl, openssl and node; on Windows in Git Bash):

```bash
bash ops/ci/smoke.sh             # exit 0 passed, 1 failed, 3 refused (a name, port or subnet is taken)
bash ops/ci/smoke.sh --cleanup   # removes what an interrupted run left (cfci2 objects only)
CFCI2_HTTP_PORT=28080 CFCI2_HTTPS_PORT=28443 CFCI2_SUBNET=172.31.232.0/24 bash ops/ci/smoke.sh
bash ops/ci/test-ci-scripts.sh   # the CI scripts on saved example outputs (no Docker, no network)
bash ops/ci/packages-check.sh    # the weekly package check
```
