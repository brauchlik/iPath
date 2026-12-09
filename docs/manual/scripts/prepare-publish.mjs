// Makes the publishable copy of the manual in .publish-src/ (used when DOCS_PUBLISH=1).
// It removes everything that is only for the review: TODO lines, draft banners, the open-points page.
// Then it checks that nothing of that is left, and stops with an error if something is.
import { readdirSync, readFileSync, writeFileSync, mkdirSync, rmSync, cpSync, statSync } from 'node:fs'
import { join, dirname, relative } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const out = join(root, '.publish-src')
const skipDirs = new Set(['node_modules', '.vitepress', '.publish-src', 'public', 'scripts'])
const skipFiles = new Set(['open-points.md', 'PUBLISHING.md'])

// Page specific texts. Each entry must match exactly once, otherwise the build stops (the source changed).
const replacements = {
  'index.md': [
    ['# iPath manual (draft 1)', '# iPath manual'],
    ['## About this draft', '## About this manual'],
    ['- The manual does not copy text from internal planning documents. The source for each page is the code of iPath and the converter.\n', ''],
    ["[Administrator's guide](admin/): a skeleton with one heading for each part of the admin area.", "[Administrator's guide](admin/): a short overview of the admin area."],
  ],
  'admin/index.md': [
    ['> **Skeleton only.** Each heading below has one or two sentences. The full text is still to be written. Lines marked `TODO (Kurt)` are open questions.',
     '> This guide is short for now. It names each part of the admin area and says what it is for.'],
  ],
}

const isBannerBlock = (block) => /^>\s*\*\*(Draft\.|This is a first draft\.)\*\*/.test(block[0])

function clean(text) {
  const lines = text.split('\n')
  const result = []
  for (let i = 0; i < lines.length; ) {
    if (!lines[i].startsWith('>')) {
      if (/^\s*TODO \(Kurt\)/.test(lines[i])) { i++; continue }
      result.push(lines[i]); i++; continue
    }
    const block = []
    while (i < lines.length && lines[i].startsWith('>')) block.push(lines[i++])
    if (isBannerBlock(block)) continue
    const kept = block.filter((l) => !/^>\s*TODO \(Kurt\)/.test(l))
    while (kept.length && /^>\s*$/.test(kept[kept.length - 1])) kept.pop()
    if (kept.every((l) => /^>\s*$/.test(l))) continue
    result.push(...kept)
  }
  return result.join('\n').replace(/\n{3,}/g, '\n\n')
}

function* walk(dir) {
  for (const name of readdirSync(dir)) {
    const p = join(dir, name)
    if (statSync(p).isDirectory()) { if (!skipDirs.has(name)) yield* walk(p) }
    else if (name.endsWith('.md') && !skipFiles.has(name)) yield p
  }
}

rmSync(out, { recursive: true, force: true })
mkdirSync(out, { recursive: true })
cpSync(join(root, 'public'), join(out, 'public'), { recursive: true })

const problems = []
for (const file of walk(root)) {
  const rel = relative(root, file)
  let text = readFileSync(file, 'utf8')
  for (const [from, to] of replacements[rel] ?? []) {
    if (text.split(from).length !== 2) problems.push(`${rel}: replacement does not match once: ${from.slice(0, 50)}`)
    text = text.replace(from, to)
  }
  text = clean(text)
  for (const bad of [/TODO/, /Kurt/, /first draft/i, /\bDraft\./, /\(draft/i, /open-points/, /skeleton/i, /still to be written/i]) {
    const m = text.match(bad)
    if (m) problems.push(`${rel}: still contains "${m[0]}"`)
  }
  const dest = join(out, rel)
  mkdirSync(dirname(dest), { recursive: true })
  writeFileSync(dest, text)
}
if (problems.length) {
  console.error('prepare-publish: STOP\n' + problems.map((p) => '  ' + p).join('\n'))
  process.exit(1)
}
console.log('prepare-publish: clean copy in .publish-src')
