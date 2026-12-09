# Publishing the manual

The manual is a static website made with [VitePress](https://vitepress.dev/). The source is the Markdown in this folder (`docs/manual/`). The built site is served by GitHub Pages from the `gh-pages` branch ("deploy from a branch"). There is no GitHub Action: you build on your own machine and push the result.

Nothing here is automatic. Do the steps in order the first time. Later you only need steps 1 and 2.

## 1. Build

You need Node.js 22 or newer.

```bash
cd docs/manual
DOCS_DOMAIN=docs.example.org ./build.sh
```

Use the real host name instead of `docs.example.org`. The repository does not store the real name; you give it at build time.

The site is in `docs/manual/.vitepress/dist/`. The script runs `npm ci` the first time.

Settings (environment variables):

| Variable | Default | Meaning |
|---|---|---|
| `DOCS_DOMAIN` | none (required) | Public host name. It goes into the `CNAME` file and the sitemap. This is the one place where you choose `doc.` or `docs.`. |
| `DOCS_PUBLISH` | `1` when `DOCS_BASE` is `/`, else `0` | `1` builds the clean copy: no `TODO` lines, no draft banners, no Open-points page. The build stops with an error if review text is left. `0` is the review version. |
| `DOCS_BASE` | `/` | Path prefix. Keep `/` for the custom domain. For a preview in a folder, set it to the folder (no `DOCS_DOMAIN` and no `CNAME` then). |

Examples for a preview in a folder:

- Review version (with the `TODO` lines): `DOCS_BASE=/manual/ ./build.sh`
- What will be published: `DOCS_BASE=/manual-final/ DOCS_PUBLISH=1 ./build.sh`

The clean copy is made by `scripts/prepare-publish.mjs` in `.publish-src/` (not tracked). If a page changes so that one of its page-specific replacements no longer matches, the script stops and names the page.

To look at the site on your machine: `npm run dev` (live) or `npm run preview` (after a build).

## 2. Push the output to `gh-pages`

The built folder becomes the whole content of the `gh-pages` branch. It has no history to keep, so a fresh commit each time is fine.

```bash
cd docs/manual/.vitepress/dist
git init -b gh-pages
git add -A
git commit -m "Publish manual"
git push --force https://github.com/brauchlik/iPath.git gh-pages
```

Check three things before you push:

- `dist/CNAME` holds the right host name.
- `dist/.nojekyll` exists (the build creates it). It tells GitHub Pages not to run Jekyll on the files.
- Run `tools/check-private-strings.sh` in the repository first.

## 3. Switch on GitHub Pages (once)

In the repository on GitHub: **Settings, Pages**.

1. Source: **Deploy from a branch**.
2. Branch: `gh-pages`, folder `/ (root)`. Save.
3. Custom domain: the name from `DOCS_DOMAIN`. Save. GitHub checks the DNS record from step 4.
4. When the check is green, tick **Enforce HTTPS**. The certificate can take a few minutes to appear.

The custom domain is stored by the `CNAME` file in the branch. Each push of `gh-pages` brings it back, so keep step 2 as it is.

## 4. DNS record (once)

At the DNS provider of the domain, add one record:

| Type | Name | Value |
|---|---|---|
| `CNAME` | `docs` (or `doc`) | `brauchlik.github.io` |

Do not add an `A` record for this name. The record can take from a few minutes to a day to spread.

## 5. Check

- Open `https://<DOCS_DOMAIN>/`.
- The top bar shows the logo, **Releases** and **GitHub**.
- Try the search box and the light and dark switch.
- On the Slide Converter page, the download link goes to the GitHub Releases page.

## Before the first real publication

- Go through every `TODO (Kurt):` line and the page **Open points**. The clean build only removes the lines. It does not answer the questions, so the text under them must be right.
- Answer the two `TODO` lines in `history.md` (the years after 2006, why the new version).
- Replace the logo (`public/logo.png`) if you want another. The browser tab icon uses the same file. The size in the top bar is set in `.vitepress/theme/custom.css`.
- The screenshots are placeholders (`<!-- SCREENSHOT: ... -->`). They are not visible on the site.
- Run `tools/check-private-strings.sh` (with the private patterns) and `tools/check-doc-links.sh`.
