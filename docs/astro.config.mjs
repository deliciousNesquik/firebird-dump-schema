// @ts-check
import { defineConfig } from 'astro/config';

// A GitHub Pages project site: https://deliciousnesquik.github.io/firebird-dump-schema/
// site + base are required so built links carry the repository prefix.
export default defineConfig({
  site: 'https://deliciousnesquik.github.io',
  base: '/firebird-dump-schema',
  output: 'static',
});
