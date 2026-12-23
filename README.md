# CaratFlow

ERP, inventory and bookkeeping for Indian jewellery retailers, wholesalers and manufacturers.
Backend: ASP.NET Core Web API (`Api/`). Frontend: Angular (`Ui/`).

## Tests and CI

GitHub Actions (`.github/workflows/ci.yml`) runs on every push to any branch, and by hand from the
Actions tab ("Run workflow"). It has two independent jobs:

- **API**: restore, build and `dotnet test` of `Api/CaratFlow.Api.slnx`. The tests start their own
  PostgreSQL in Docker (Testcontainers), so they need no database or settings.
- **UI**: `npm ci`, the icon check, the app and `cf-ui` unit tests, lint, and both builds.

Each run's summary page shows the test counts. If a job fails, its test results are attached to the
run as an artifact for 7 days.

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
