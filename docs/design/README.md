# Design

The design lives in the repo, in code. Mockups and the app load the same values (`ui/src/styles/tokens.css`), and the living
catalog at `/dev/design` (Development, Developer role) shows every shared component with fake data.

- `principles.md`: the UI principles, with the Superseded section at the end.
- `mockups/`: the binding mockups. Open the HTML files directly; they link `../../../ui/src/styles/tokens.css`.

## Which mockup governs what

| Part | Mockup |
|---|---|
| App frame: sidebar | 13; util tab and top bar: 08 |
| Group page and case list | 01 (its sidebar is superseded by 13) |
| Case page; comment box with kept draft, person business card, notifications bell (top bar) | 09 |
| Image in place | 10 |
| Focus view | 11 |
| Group settings and members | 12 |
| Admin users | 13 |
| Membership grid | 14 |
| Landing / home | 08 |
| Admin section anatomy (all admin sections) | 15 |
| Questionnaire detail (admin) | 16 |
| Case wizard: 1 Simple (built), 3 Forms (body site first, questionnaire per site; drafted 7 Nov), 2 AI later | 17 |
| Admin sidebar, System (settings, languages, event log, server), community and user additions | 18 |
| Admin Email: Import, Sending, Settings | 19 |
| Admin Content: news (also in place on 08), front page, pages, terms of use | 20 |
| Feedback: "Give feedback…" in the avatar menu, Admin › Feedback | 21 |
| Gallery in edit mode: drag-and-drop sorting with an opening slot, ✕ delete with Undo, Upload (file icon) and ＋ Folder in the title line | 22 |
| Icons: one action, one icon (Lucide), action → icon dictionary; **draft, review later on the real app** | 23 |
| Case list rows (R47): desktop 4 columns Case (title / subtitle) · Sender / Type · Accession / Body site · Date / counts; tablet 3, phone title + sender/date; accepted 21 Nov | 24 |
| Slide converter (portable desktop app, plan the slide converter plan (project archive)): first run, drop and list, options, converting, problems, done, preview, send to iPath, settings, messages | `mockups/slide-converter/` (own README with the click flow) |

## Mockup tokens

The `:root` token blocks of the mockups were removed; the mockups use `tokens.css`. Mockup 11 never had any (hard-coded colours).

## Icons (MOBILE-UI2)

Every icon that stands in for a word is `ui/src/components/Icon.vue` (`<Icon name="edit" />`): Material icons, outlined, one style, 24x24, `currentColor`, `aria-hidden`; the button around it carries the `aria-label`. Path data is copied unmodified from `@material-design-icons/svg` (`outlined/<name>.svg`) into the map in that file; no emoji, no text glyphs, no second set, nothing loaded at run time. Add an icon by copying its `d` attribute, and the count in `THIRD-PARTY-NOTICES.md` changes with it. Not icons: avatar initials, the notification count, the new-case dot, the brand wordmark, project logos, generated placeholders, the slide viewer's pointer, the QR code.
