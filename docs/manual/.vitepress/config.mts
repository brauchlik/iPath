import { defineConfig } from 'vitepress'

// Two settings, both from the environment (see PUBLISHING.md):
//   DOCS_BASE    path prefix of the site. "/" on the docs domain (default), "/ipath-manual/" for a preview under a folder.
//   DOCS_DOMAIN  public host name of the docs site, no default (the repository names no real host). Used for the sitemap and, in build.sh, for the CNAME file.
const base = process.env.DOCS_BASE || '/'
const domain = process.env.DOCS_DOMAIN || ''
const repo = 'https://github.com/brauchlik/iPath'
// DOCS_PUBLISH=1 builds the clean copy made by scripts/prepare-publish.mjs (no TODO lines, no review pages).
const publish = process.env.DOCS_PUBLISH === '1'

export default defineConfig({
  title: 'manual',
  description: 'How to use iPath: cases, images, whole slide images, comments and the Slide Converter.',
  lang: 'en',
  base,
  srcDir: publish ? '.publish-src' : '.',
  srcExclude: ['**/node_modules/**', 'PUBLISHING.md', 'scripts/**', '.publish-src/**'],
  cleanUrls: false,
  lastUpdated: false,
  sitemap: domain ? { hostname: `https://${domain}/` } : undefined,
  head: [['link', { rel: 'icon', type: 'image/png', href: `${base}logo.png` }]],
  themeConfig: {
    logo: '/logo.png',
    nav: [
      { text: 'Manual', link: '/' },
      { text: 'Releases', link: `${repo}/releases` },
      { text: 'Discussions', link: `${repo}/discussions` },
      { text: 'GitHub', link: repo },
    ],
    socialLinks: [{ icon: 'github', link: repo }],
    sidebar: [
      {
        text: 'Start',
        items: [
          { text: 'About this manual', link: '/' },
          { text: 'A short history of iPath', link: '/history' },
          { text: 'Tell us what you think', link: `${repo}/discussions` },
        ],
      },
      {
        text: 'For users',
        items: [
          { text: 'Getting started', link: '/user/getting-started' },
          { text: 'Finding your way', link: '/user/finding-your-way' },
          { text: 'Creating a case', link: '/user/create-a-case' },
          { text: 'Uploading images', link: '/user/upload-images' },
          { text: 'The Slide Converter', link: '/slide-converter' },
          { text: 'Notifications', link: '/user/notifications' },
          { text: 'Tasks', link: '/user/tasks' },
          { text: 'The mobile app', link: '/user/mobile-app' },
        ],
      },
      { text: 'For administrators', items: [{ text: "Administrator's guide", link: '/admin/' }] },
      ...(publish ? [] : [{ text: 'Review', items: [{ text: 'Open points (draft only)', link: '/open-points' }] }]),
    ],
    search: { provider: 'local' },
    outline: { level: [2, 3] },
    footer: { message: publish ? 'English only.' : 'Draft. English only.' },
  },
})
