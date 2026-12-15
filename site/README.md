# AgenStart public site

Static, dependency-free landing page for AgenStart.

## Local preview

Prepare the web copies of the canonical desktop logo assets, then run any static file server:

```bash
node site/build-assets.mjs
python -m http.server 4173 --directory site
```

Then open `http://localhost:4173`.

`site/assets/generated-logos/` and `site/assets/generated-brand/` are build output. Application artwork stays sourced from `src/AgenStart.Desktop/Assets/AppLogos/`, while the favicon reuses the canonical desktop app icon from `src/AgenStart.Desktop/Assets/agenstart-app-icon.*`; the landing does not maintain duplicate brand assets.

The `#profiles` cards and the flow-step profile chips are generated from `docs/product/profiles.json` into marked regions in `site/index.html`. Rerunning `node site/build-assets.mjs` must not change the file when the registry is unchanged.

## Release download

The primary CTA resolves the latest published GitHub release at runtime and prefers the standalone `win-x64.exe` asset. It falls back to the ZIP asset, then to the stable `/releases/latest` page if release metadata is unavailable.

## Deployment

Production is served by **Cloudflare Pages** (project `agenstart`, `https://agenstart.pages.dev/`) through Cloudflare's native GitHub integration, with `https://agenstart.trigenys.com/` as the canonical public URL. See [ADR-0008](../docs/adr/0008-landing-cloudflare-pages-git-integration.md).

Cloudflare builds every push: production branch `main`, build command `node site/build-assets.mjs`, output directory `site`. Other branches get preview deployments. No deployment secret or workflow lives in this repository; the settings live in the Cloudflare project.

The existing `.github/workflows/landing-pages.yml` workflow can remain as a GitHub Pages mirror/fallback, but all canonical metadata points to the Trigenys domain.
