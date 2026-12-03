# The docs site

The user documentation for [firebird-dump-schema](https://github.com/deliciousNesquik/firebird-dump-schema): a small [Astro](https://astro.build) static site, deployed to GitHub Pages by [.github/workflows/docs.yml](../.github/workflows/docs.yml) on every push that touches `docs/` or the workflow. The live site: [deliciousnesquik.github.io/firebird-dump-schema](https://deliciousnesquik.github.io/firebird-dump-schema/).

## Build and preview

```bash
cd docs
npm ci            # install dependencies
npm run build     # build the static site to dist/
npm run preview   # serve the built site locally (http://localhost:4321)
```

`npm run dev` starts the dev server with live reload instead.

## Where things live

- `src/content/docs/` — the six pages (`index`, `cli`, `output`, `design`, `applying-the-script`, `limits`): Markdown with Starlight frontmatter (`title`, `description`; the landing adds a splash `hero`). The site shell — header, grouped sidebar, TOC, themes — is the [Starlight](https://starlight.astro.build) docs theme, configured in `astro.config.mjs`.
- `astro.config.mjs` — the Starlight integration (sidebar groups, social links) and the `site`/`base` pair hardcoding the GitHub Pages project-site URL.
- `src/content.config.ts` — the docs content collection (Starlight's loader and schema).
- `applying-the-script.md` and `adr/` (this directory) — the repository documents the pages link to and summarize; the pages are overviews, the documents are the source of truth.

## Future work

A Russian-language port of the site.
