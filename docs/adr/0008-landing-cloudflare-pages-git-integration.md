# ADR-0008: Landing deployed by Cloudflare Pages native Git integration

- Status: Accepted
- Date: 2026-12-15
- Decision owners: AgenStudio / AgenStart
- Related: `site/README.md`, `vercel.json`, AppFactory `docs/reusable-pages-deploy.md`, AppFactory `docs/brownfield-pages.md`

## Context

The public landing (`site/`, static, built by `node site/build-assets.mjs`) was served by Vercel at
`https://agenstart.trigenys.com/`. The Vercel account is blocked: the domain answers
`402 DEPLOYMENT_DISABLED`, so the site is offline.

Three ways to move it to Cloudflare Pages were weighed:

1. **AppFactory infrastructure API** (`POST /infrastructure/pages`, OIDC). It refuses repositories
   outside the `Trigenys/` owner. That restriction is a deliberate security boundary and stays.
2. **AppFactory `reusable-pages-deploy.yml`** (Direct Upload). It needs `CLOUDFLARE_API_TOKEN` and
   `CLOUDFLARE_ACCOUNT_ID` as secrets in the consumer repository, which is exactly what the platform
   wants to avoid multiplying; its own docs classify it as an exception requiring an ADR.
3. **Cloudflare Pages native Git integration** (Cloudflare GitHub App). Cloudflare builds on push;
   no secret in this repository, no new service, no change to AppFactory authentication.

Transferring the repository to `Trigenys` only to satisfy hosting was rejected: AgenStart stays under
`EagleFox31`.

## Decision

Use option 3.

- Pages project `agenstart` (`https://agenstart.pages.dev/`) connected to `EagleFox31/AgenStart`,
  production branch `main`.
- Build command `node site/build-assets.mjs`, output directory `site`, root `/`.
- Custom domain `agenstart.trigenys.com` (DNS at the `trigenys.com` registrar: CNAME to the
  project's `*.pages.dev` host).
- The Cloudflare GitHub App is granted access to this repository only (selected repositories).
- The older `agenstart-landing` project (Git source `Trigenys/agenstart-landing`, AppFactory/OpenPage
  output, no custom domain) is not reused: a Pages project cannot change its Git source. It is left
  untouched; retiring it is a separate decision.
- AppFactory stays in charge of CI, releases, impact routing, issue reconciliation and Project
  Automation. Only hosting moves.

## Consequences

- Zero secrets and zero deployment workflow in this repository; preview deployments come per branch
  for free.
- FinOps: Cloudflare Pages free tier (500 builds/month, unlimited static bandwidth) covers a static
  landing; no paid plan.
- The deployment path is outside AppFactory's audit trail; Cloudflare build logs and the GitHub check
  run are the record.
- Vercel files (`vercel.json`, `api/og.js` and the `package.json` that only carried `@vercel/og`) are
  removed once `agenstart.pages.dev` was qualified: page, generated assets, `robots.txt`,
  `sitemap.xml`, download links resolved to the latest `win-x64.exe`, canonical, Open Graph and
  Twitter metadata. The Open Graph image is the static `site/assets/agenstart-og.jpg`; the dynamic
  `api/og.js` endpoint was never referenced.
- Long term, AppFactory could accept explicitly allowlisted external repositories with permissions
  scoped per repository, workflow and resource; tracked in the AppFactory backlog, not implemented
  here: https://github.com/Trigenys/appfactory/issues/308.
