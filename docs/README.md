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

- `src/pages/` — the six pages (`index`, `cli`, `output`, `design`, `applying-the-script`, `limits`): plain Markdown, each applying the shared shell in `src/layouts/Base.astro` through its `layout` frontmatter.
- `astro.config.mjs` — `site` and `base` hardcode the GitHub Pages project-site URL; nothing else is configured.
- `applying-the-script.md` and `adr/` (this directory) — the repository documents the pages link to and summarize; the pages are overviews, the documents are the source of truth.

## Future work

A Russian-language port of the site.
