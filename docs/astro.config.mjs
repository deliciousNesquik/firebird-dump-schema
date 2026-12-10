// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

// A GitHub Pages project site: https://deliciousnesquik.github.io/firebird-dump-schema/
// site + base are required so built links carry the repository prefix — Starlight's
// sidebar, hero and header links are built on the same base.
export default defineConfig({
  site: 'https://deliciousnesquik.github.io',
  base: '/firebird-dump-schema',
  output: 'static',
  integrations: [
    starlight({
      title: 'firebird-dump-schema',
      description:
        'fb-dump reads a live Firebird 3/4/5 catalog and writes the schema out as SQL — one ordered apply script, or one .sql file per object.',
      // Root-locale i18n: the default locale is keyed `root` (not `en`) so English
      // content stays at the content root with no `/en/` prefix, and Russian is
      // served under `/ru/`.
      locales: {
        root: { label: 'English', lang: 'en' },
        ru: { label: 'Русский', lang: 'ru' },
      },
      defaultLocale: 'root',
      social: [
        {
          icon: 'github',
          label: 'GitHub',
          href: 'https://github.com/deliciousNesquik/firebird-dump-schema',
        },
      ],
      sidebar: [
        {
          label: 'Getting started',
          items: [
            { label: 'Overview', link: '/' },
            { label: 'The command reference', slug: 'cli' },
            { label: 'What fb-dump writes', slug: 'output' },
          ],
        },
        {
          label: 'Design',
          items: [{ label: 'Why it works this way', slug: 'design' }],
        },
        {
          label: 'Applying & limits',
          items: [
            { label: 'Applying the script', slug: 'applying-the-script' },
            { label: 'Known limits', slug: 'limits' },
          ],
        },
      ],
    }),
  ],
});
