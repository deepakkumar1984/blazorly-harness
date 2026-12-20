# Blazorly website

Static HTML for [blazorly.dev](https://blazorly.dev/), deployed as a Cloudflare Worker with [Workers Static Assets](https://developers.cloudflare.com/workers/static-assets/).

## Layout

- `content/` — page bodies
- `templates/layout.html` — shared chrome, meta, JSON-LD slots
- `static/` — CSS, JS, self-hosted fonts, images, video, `llms.txt`
- `build.py` — writes `public/`
- `src/index.ts` — Worker: security headers, noindex on `*.workers.dev`, long cache on `/assets/`
- `mockups/` + `scripts/capture.py` — product UI mockups → screenshots and demo video

The home, features, install, and compare pages use the **Inspection Docket** visual system:
paper-white grounds, ink-black type, fluorescent chartreuse for verified/primary action,
stamp vermilion for stale proof, and self-hosted Saira Condensed / Atkinson Hyperlegible
Next / Spline Sans Mono. Fonts are copied into `/assets/fonts/` by the build; no external
font or script host is needed at runtime. Social images are rendered from `mockups/og.html`
by the same capture setup.

Canonical origin is set in `build.py` (`ORIGIN = "https://blazorly.dev"`). Change that string before the first production deploy if the domain is different, then rebuild.

## Commands

```bash
cd website
npm install                   # installs the pinned Wrangler version locally
python3 scripts/capture.py    # optional; needs Chrome + ffmpeg + playwright
python3 build.py
npm run dev                   # http://127.0.0.1:8787
npm run dry-run               # build + validate the Worker bundle
npm run deploy                # account login required
```

Run the commands through npm so Wrangler resolves from this project's pinned
`devDependencies` rather than a globally installed release. Use `npm ci` on a clean checkout.

Attach a custom domain in the Cloudflare dashboard (Workers → blazorly-harness → Settings → Domains). Preview `*.workers.dev` URLs send `X-Robots-Tag: noindex`.

## SEO / AEO

Every page is server-rendered HTML. `robots.txt` allows Google and the main AI search crawlers. `sitemap.xml`, `llms.txt`, and `llms-full.txt` are emitted at the site root. JSON-LD covers Organization, SoftwareApplication, WebSite, Article, VideoObject, and BreadcrumbList.
