# UI Principles

Collected in Step 0 (taste). Living document, extended with every worked example.

## 1. Overall look

- **Sleek, modern, close to Fluent / Material.** Not the classic iPath look.
- **The content is the hero, the UI recedes.** The pathology images are what matters; the chrome must not compete with them:
  - neutral, quiet colours for the frame; colour reserved for meaning (state, unread, warnings);
  - no heavy headers or coloured bars around images;
  - generous space around images, little decoration.
- Gemini's mockup layout was acceptable; its classic colouring is not the direction.
- **No table look** (the maintainer, 2026-10-31): lists such as news are plain text with thin dividers, not a box per item. Frames only
  where something stands apart on purpose (a status card, the terms boxes). Public pages: big wordmark, links in a grey tab
  top right, as in the PHP ce theme (mockup `mockups/08-landing-home.html`).
- **Community branding: themes as data, not code** (decided 2026-10-31). One design for all; a community sets a logo or
  emblem, an accent colour from a palette tested for contrast in light and dark (applied as a CSS-variable override), up to
  3 header links and a footer text (Markdown, sanitised). It shows on the community's own pages (`/c/{slug}`, its
  registration, later its groups); the iPath landing stays neutral. No admin-written HTML or CSS (XSS, fake sign-in forms,
  breaks with every UI change, as the PHP themes drifted). A full site theme, if ever needed, is a reviewed CSS file in the
  repo, installed by the super-admin only.

## 2. Toolbars

- Toolbar buttons are **all the same size and square**: icon, with an optional short label below.
- Consistent order and position across screens (to be defined in the first example).
- **Phone: no toolbar** (decided 2026-10-30). The toolbar's content is split by purpose:
  - **☰ (slide-in drawer) = navigation**: home, my cases, notifications, my groups with unread counts. It replaces the desktop rail.
  - **⋮ (bottom action sheet) = the actions of this screen**: everything the toolbar held except the primary action.
    **Only when there are 2+ secondary actions.** With a single one, it sits as an icon in the header instead.
  - **Actions depend on the role; hide what the user can't do** (no disabled buttons). Case list example:
    - member: New case (FAB) + their own notification settings for the group (bell in the header);
    - moderator / community admin: additionally Members, Export, Group settings (behind ⋮).
  - **Floating action button = the one primary action** (e.g. "New case"), bottom right within thumb reach.
    The case view has no FAB; its primary action (comment) is the sticky composer.
- **Lists: quick filters live in the list header** (chips next to the search) when wide; on the phone they move behind a Filter button.
  Columns are sortable from the header; on the phone sorting is a "Sort" button. Applies to all lists.

## 3. One view or several?

- **One responsive view** when the content and the task are the same and only the arrangement differs.
  The DOM is written once, CSS rearranges it, and the layout follows the **container width** (container queries), not the window width.
- **A separate view only when the task itself differs** (e.g. a full-screen image viewer on the phone, if one view gets awkward).
- Behaviour (data, state, actions) always exists once. Only the controls change form (filter chips ↔ filter button).

## 4. Lists

### What iPath.NET does (and why it hurts)
`ServiceRequestListView` switches between two separate components by breakpoint (`MudHidden`):
`ServiceRequestListTable` (MudTable) for desktop and `ServiceRequestCompactList` (MudList) for phones.
- Each has **its own loading, paging and icon logic**, so the two drift: the phone list has no search
  ("no input box for search"), its own pager, its own page size.
- The table *also* hides cells per breakpoint inside rows, so responsiveness is solved twice.
- The breakpoint depends on the **window width**, not the space the list actually has. A list in a narrow side panel
  on a wide screen still renders as a table.

### Proposed principle: one list, one row definition, layout adapts to its container (draft)
- **Data and state once:** one list component owns the query, `ListState` (filter, sort, page) and loading/empty/error states.
  The layout never changes behaviour.
- **Rows, not table cells:** each row places its fields in **named slots**:
  `lead` (thumbnail / state icon) · `primary` (title) · `secondary` (subtitle, body site) · `meta` (sender, date, group) · `status` (unread, workflow badge) · `actions`.
- **The row reflows with CSS grid + container queries:**
  - wide container: the slots line up as aligned columns, with a column header for sorting (looks like a table);
  - narrow container: the same row becomes a 2–3 line card (primary on top, meta below, status on the right);
    sorting moves into a "Sort" menu in the toolbar.
- **Field priority:** each field is marked *always* or *wide only*, so narrow layouts drop fields deliberately.
  - **Phone = 2 lines, condensed to the most important information** (your rule).
  - **Desktop = more columns for overview.**
  - Mockup: `mockups/01-case-list.html`.
- **Filters:** visible as a bar or chips when wide; behind a filter button (sheet) when narrow. The same filter state applies to both.
- **Paging (decided 2026-10-30): pages when wide, infinite scroll on the phone, one backend.**
  - API: `?filter…&sort…&skip=&take=` returns `{ items, total }`.
    Desktop: `skip = (page-1)*take`, **replaces** the rows, `total` drives the page buttons, `?page=` is in the URL.
    Phone: `skip = rows loaded`, **appends** the rows, shows "60 of 1 480".
  - Infinite scroll drops rows whose id it already has (new cases shift the offsets while the user scrolls).
    A cursor ("after case X") is the cleaner alternative but can't jump to page 59; `skip` covers both.
  - **Required on the phone:** coming back from a case reloads as many rows as were loaded and scrolls back to that case.
    The list state stores the loaded count instead of the page.
- Admin lists (users, groups, questionnaires) use the same component. On a phone they show primary + secondary only.

## 5. Case view and viewers (draft)

Mockup: `mockups/02-case-view.html`. Two desktop variants to compare: **B** (viewer left, side panel with Case | Discussion)
and **A** (classic stacked). Desktop and tablet approved.

**Decided 2026-10-31 (the maintainer): the default is the "case page"**, one column on every width: header (title, sender) →
description or form as readable text → gallery (all images small) → comments; an image opens the big viewer. Like a
pathologist's slide folder: read the paper, look at all slides in small, pick one for details, then comment. The variants
below are kept as a later per-user "viewer mode".

**Image view (the maintainer, 2026-10-31): like looking into a microscope.** The image gets the most space, on every width:
- dark background, the image as large as fits, almost no chrome; a thin top line with "3 / 12 · file name", Previous / Up /
  Next, and two small toggles;
- **slide-in panels on demand**, closed by default, over or beside the image (never shrinking it on the phone):
  - **Case** (the description or form, read-only, as a reference while looking);
  - **This image**: comments on this image, its tags, later points and shapes placed on it;
- keyboard on the desktop: ← / → images, Escape or "u" up, "i" toggles Case, "c" toggles This image; swipe on the phone;
- zoom and pan inside the viewer (WSI later through the same slot, doc 31 §3).

Earlier: **Decided: the user chooses A or B.** A layout toggle in the case header (wide layouts only) switches between them,
and the choice is a **per-user preference saved in the profile**, not in the browser. Default: B (open question).
This is cheap because both variants are the same DOM with different CSS; it must stay that way.
General rule: a layout preference is only offered when it costs CSS, never a second component.

**Phone (your direction, 2026-10-30): focus on the images, two views instead of one.**
- **Case landing page:** no embedded viewer, no filmstrip, no toolbar. A **gallery grid** (3 columns, pin counts on thumbnails)
  comes first, then question / facts / form, then the discussion, and a composer at the bottom with a camera/upload button.
  Other actions (edit, move, case room…) move into a `⋮` menu in the header.
- **Image view:** tapping a thumbnail opens a **full-screen, image-only view**: swipe between documents, position as `3 / 6` + dots,
  **no thumbnails**, a caption, "Comment on this image" and "place a point". Back returns to the landing page.
- This is the case named in §3: the task differs (looking vs. reading), so the phone gets a separate view.
  The gallery grid exists on the phone landing page only; wide layouts keep the filmstrip under the viewer.

**The viewer area is a slot, not a fixed image component.** In reality it hosts different viewers:
- Each document type has a **viewer plugin**: plain image, WSI (OpenSeadragon / DZI), later DICOM (e.g. OHIF / Cornerstone), PDF, video.
- The case view knows only the **slot contract**:
  - show document X;
  - report the current position (viewport / zoom / slice);
  - display annotation markers;
  - emit "user placed a point/shape".
  Point annotations, the case room sync and the filmstrip work the same way for every viewer.
- Viewer-specific tools (zoom, slice scroll, window/level for DICOM) live **inside** the viewer as an overlay,
  not in the case toolbar.
- Full screen means the same viewer in a full-screen slot, not a separate page.
- Ties into the spec's "Flexible content" (extensibility). iPath.NET only has an empty `IDocumentView` stub.

## 6. Admin detail and inherited settings (draft)

Mockup: `mockups/03-groups-admin.html` (groups list → group detail with Settings | Members | Communities, member picker).

- **Decided: the admin area is desktop only** (2026-12-05, replaces "desktop-first"). System and community administration pages may use
  the full width (tables, side-by-side panels); they get no phone layout and no phone-width checks. Phone effort goes to the case list
  and the case view. Group and moderator settings that ordinary users reach on a phone are not "admin" in this sense and stay responsive.
- **List → detail page** with tabs.
- **Inherited field** (new pattern, follows from "community = blueprint, group = delta"):
  - every inheritable setting shows its **source** under the value: "↳ Inherited from {community}" in grey;
  - a value changed on the group gets a **blue bar** and "Changed here · community: {value} · Reset to community";
  - changing an inherited value turns it into an override; "Reset" removes the override.
  - **Lists** (forms, annotation types) show each item with its source: *Community*, *Added here*, *Removed here* (struck through, "Restore").
- **Members tab:** the membership mode is a segmented control (Inherit / Inherit + changes / Own list) with a one-line explanation
  and a count formula. Each member row shows its **source** (Community / Added here / Excluded here) and **role**
  (Moderator; Community admin is shown dashed because it is implicit, not assigned). In *Inherit* there is no "Add".
- **Member picker:** a side sheet when wide, a bottom sheet on the phone. *Suggested* = members of the secondary communities
  (plus people excluded here, to restore); *All users* shows a warning "Not in any of this group's communities".
- Join requests appear as a banner on the Members tab and as "● n waiting" in the groups list.

## 7. Sign-in and registration (draft)

- **Sign in with email or user name** (the maintainer, 2026-10-31; that is what legacy users know). One field "Email or user name";
  the backend matches the email first, then the user name (both case-insensitive); the answer to a failure stays the same
  uniform error, with the same lockout and rate limit. In the legacy data no user name is duplicated, a few contain "@"
  (an email used as name) and none equals another user's email, so the lookup is unambiguous. **New user names
  may not contain "@"**, so it stays unambiguous.

**UI stack decided 2026-10-31: Vue 3 + TypeScript + Vite**, no component library; the mockups' CSS tokens are the design system.

Mockup: `mockups/05-login.html`. Built on the backend's A3/A4 API (repo `iPath`, `/api/account/*`).

- **Landing and sign-in (the maintainer, 2026-10-30): like the old front page, text + news instead of an image.**
  - Left column: logo, a **front page text edited by admins in the app** (per language), the **latest news** (pinned first,
    "All news", admins add news in place), optional key figures.
  - **Desktop and tablet: landing and sign-in are one page** (landing left, form right).
  - **Phone: two pages.** The landing page with sticky "Sign in" / "Create an account" buttons; the form is its own page with a back arrow.
    The form page has inputs 48 px high and the primary button at the bottom, within thumb reach.
  - When registering through a community link, the community is shown on the landing side.
- **New password: one field with "Show", no second "repeat password" box** (proposal). The live rules and the show toggle catch typos;
  a mistyped password is fixed with "forgot password".
- **External providers:** Google now, possibly Microsoft later, no more than that (the maintainer, 2026-10-30).
  Each is a full-width button **above** the email form ("or with email"); there is no provider grid.
- **Screens:**
  - sign in;
  - register for a community;
  - check your mail;
  - Google, new person: choose a user name;
  - old password was right but too weak: set a new one;
  - forgot / reactivate;
  - waiting for approval (A6).
- **Security wording follows the backend's uniform answers:**
  - one error for every refused login ("Email or password is wrong");
  - "check your email" after registering, whether the address is new or known;
  - "if an account exists…" after forgot password.
  - User names are public, so "taken" is said openly.
- **Legacy users are told up front**, in a notice on the sign-in page:
  - during the takeover window: "Coming from the old iPath? Sign in once with your old email and password, or with Google";
  - after the window: "Not signed in since the old iPath? Reactivate it."
  - The notice is required: after the window a paused account has no password, so its owner only gets the uniform "wrong" answer.
- **Logo:** the old iPath wordmark is kept and redrawn as a small SVG: italic blue "iPath" (#4A82EA) with a thin red orbit (#EA4A51).
  The text uses the current colour (white on the image, blue on the form). It is a mockup approximation; the final mark is drawn from the original artwork.
- The live password rules (10+ characters, upper and lower case, a digit, a symbol) appear under every new-password field.
- **Backend needs found by the mockup** (for the backend-review session):
  - a public "is this user name free?" check (today it is only known on submit);
  - a user name suggested from Google's email;
  - the terms checkbox (A6);
  - the community shown when registering through a community link.

## 8. App shell and navigation (decided 2026-10-30: collapsible sidebar, only after sign-in)

Mockup: `mockups/06-shell.html` (switch: Sidebar / Top app bar only, signed in / out, member / admin).

- **Top app bar everywhere:** logo, global search, notifications bell, avatar menu (profile, settings, language, sign out).
- **Navigation: a collapsible sidebar** (the maintainer, 2026-10-30; chosen over "top app bar only"):
  - Content: Home, New for me, My cases; groups (below); Administration (admins only); Help & news.
  - *Idea (the maintainer, 2026-10-30, not decided):* **drafts are part of My cases**, not their own entry. A draft is just a case
    not yet published. My cases shows drafts on top (marked "Draft", "Continue ›" opens the wizard where it was left),
    with a filter chip "Drafts · n"; the sidebar shows "✎ n" next to My cases; the home tile "draft to finish" opens that filter.
  - **Groups in the sidebar (the maintainer, 2026-10-30: users pin their favourite groups):**
    - **Pinned:** the user's favourites, in their own order (drag to reorder). Pin with ☆ on hover in the sidebar, or the "☆ Pin" button in the group's header
      (the way on touch devices). Empty state: "Pin your favourite groups to keep them here."
    - **Recent:** up to 3 groups visited lately that are not pinned, filled automatically.
    - **All my groups (n)** opens the full list. Unread cases of groups shown in neither section still count in "New for me".
    - Backend: the pin and its order are per user and group, i.e. the planned `UserGroupPreference` (slice B).
  - Why a sidebar: the groups list with unread counts is the main way around. In a top bar it hides behind a "Groups ▾" menu,
    one click further away and without the counts in view.
  - **Collapsible:** ☰ next to the logo folds it to a 60 px icon rail (group initials with unread dots), so the case viewer gets the width.
    The choice is remembered per user.
- **Per width, one element:** desktop = sidebar (collapsible) · tablet = icon rail by default · phone = the same content as a ☰ drawer.
  Phone keeps the FAB for "New case" in lists (not on Home).
- **Signed out: no sidebar**, only the top bar (News, About, language, Sign in) and the landing page (§7).
- **Home after sign-in:** counts (new in my groups, waiting for my answer, drafts), "New in your groups" list, news.

## Not decided yet

- Light / dark: is a dark mode needed for image viewing (common in pathology and radiology viewers)?

## 9. One settings panel per thing, reused in context and in admin (the maintainer, 2026-11-01)

Community settings, group settings and the user profile are each **one panel component** (fields only, no frame):
shown in context as a dialog (group toolbar ⚙ Settings, community page, avatar menu → Profile) and embedded on the
admin page. One endpoint and one permission behind each ("may change group settings": group moderators, community
and system admins). Never a second form for the same settings: that is how the admin and in-context versions drift
apart. Proven in iPath.NET (`GroupSettingsForm` used by the group dialog and the admin pages).

## 10. Moderator and admin actions have a discreet amber tint (the maintainer, 2026-11-01)

Buttons and actions only moderators or admins see (group ⚙ Settings, 👥 Members, editing someone else's case, "Show
hidden opinions", …) use the same discreet amber tint (warn-soft background, soft amber border, amber text), on every
page. Members never see them (hidden, not greyed, §2); for moderators the tint says "this is a moderator action".

## 11. Every setting explains itself (the maintainer, 2026-11-01)

Each setting in a settings panel has a one-line plain explanation of what it does for users, and each option of a
choice explains its effect when selected (e.g. Blind opinions: "Others see the opinions only after yours is final.", §15).
No setting without a sentence.

## 12. Toolbars on the phone: icons only (the maintainer, 2026-11-01)

Below the phone width, every toolbar button shows its icon only, the primary one included; the full name stays
available as tooltip / long press and as `aria-label` for screen readers. Desktop keeps icon + short teaser word.
**Overflow (the maintainer, 2026-11-06, replaces "into ⋮ by priority"):** a toolbar shows **one line**; its buttons keep their
order and wrap. If they don't fit, a toggle **⌄ +n** at the right end of line 1 opens the other lines below it
(line 1 doesn't move) and becomes **⌃ Less**. The order is the priority: the most used actions come first. Mockup 09.
**Built as (Case list P2, the maintainer 2026-11-01):** one generic, data-driven **SettingsPanel**: a list of setting descriptors
(label, one-line explanation §11, control, options, value, refusal message, editable), with a reserved slot for a later
"inherited from community / overridden here" state. `GroupSettingsPanel` is only the group's descriptor list; the
community panel will be another list for the same component. `MembersPanel` takes a scope (group now, community later).
No community-defaults backend or UI yet (doc 27: later).

## Reference: Gmail (the maintainer, 2026-11-01), for the next mockup discussion

The maintainer sees Gmail as a good example of a minimalistic yet functional design. Points worth discussing for iPath: a dense
list where unread = bold (no labels); icon-only toolbars that appear with context (list vs. open item); hover actions
on rows; a quiet colour palette with colour reserved for state; one primary action ("Compose" ≈ "New case"); the
reading view in place of the list; keyboard shortcuts for power users.

## 13. Admin pages are desktop only (the maintainer, 2026-11-01)

The administration area targets desktop screens: standard desktop patterns (tables, side-by-side groups, the grid
library's standard behaviour), no phone layout. Below ~760 px a plain "best viewed on a desktop" note is enough. All
pages for doctors (cases, images, groups, profile) stay phone-first.


## 14. Admin section anatomy (the maintainer, 2026-11-02), mockup 15: accepted ("the global layout for an admin section is what I want")

Every admin section (users, groups, communities, questionnaires, …) has the same anatomy:
1. **A link** in the sidebar's Administration section (amber, §10).
2. **A breadcrumb:** Administration › Section (› Item).
3. **List page:** one header card with title and count on the left, search / filter / amber "＋ New" on the right,
   status chips below, then the sortable, paginated table (AdminGrid); a row opens the detail page.
4. **Detail page:** the same header card for one item (name, id line, status badge, amber actions on the right), tabs
   below it; each tab is one card with its own Save.
5. **States:** loading; empty (with "＋ New"); and **"Preview · not yet available"** for parts whose API is not built
   (dashed, greyed, visible to admins and developers only, never to doctors).
Desktop only (§13).

## 15. Blind opinions (the maintainer, 2026-11-08)

A blind case collects independent opinions: nobody is steered by the others before giving their own.
1. **Write once.** An opinion becomes **final** when its author locks it, or when the grace time ends. A final opinion can't
   be changed or deleted by its author. The grace time is only for fixing typos, before the author sees the others.
   Write once is for participants: **moderators and admins may always edit or delete any comment**, also after the lock;
   every such edit or delete is logged in the audit.
2. **The bonus for giving an opinion.** As soon as your own opinion is final, you see the others' final opinions.
3. **The moderator reveals to everyone, per case.** The moderator knows the participants and decides case by case when the
   time has come, by switching "Blind opinions" off on that case. The case sender may do so too. Switching off shows all
   opinions to everyone at once. **Show hidden opinions stays:** moderators and admins may look at the hidden opinions
   themselves, without revealing them to anyone (audited). The maintainer: "That's why they are moderators."
4. **Online only.** Comments on a blind case cause no notifications and no emails, and neither does the reveal (the email
   import concept: replies to a blind case are never imported). **Why:** it must never pay to just wait silently. Whoever
   wants to see the others' opinions gives their own first.
The settings text (§11) says it the same way: "Others see the opinions only after yours is final."

## 16. Comment types (the maintainer, 2026-11-08, draft: no mockup yet)

**On an image:** only a **Note**: text only, no type, no form, no code. Everyone who sees the case may write one.
**On the case:** the comment types the community configures (a group overrides as usual, §6):

| Type | Who may write it | Form (calculated) |
|---|---|---|
| **Comment** | everyone | questionnaires with usage "Annotation" |
| **Final assessment** | moderators and consultants | usage "Final assessment" |
| **Follow-up** | the case sender only | usage "Follow-up" |

Admins (community and system) may write every type.
- **Per type, two settings:** **active**, and the **morphology field** (inherit / on / off: whether a comment of that type carries an ICD-O
  morphology code). The codes are never typed into a setting: they come from the **ICD-O value sets** (K1c), which the server loads from a folder
  outside the repo (WHO licence). A community chooses one morphology and one topography value set (default ICD-O-3), a group may override both
  (every group setting can override the community's). One value set holds codes with a title per language; morphology is a flat search list,
  topography a tree (site, sub-site; search finds any level). Only the code is stored.
- **The form is not configured per type.** It is calculated as in the wizard (mockup 17): the questionnaires with that usage,
  filtered by the case's body site, nearest ICD-O level wins, the admin's order picks the default; none fits = free text.
- **Blind opinions stay separate** (§15): a group and case setting, not tied to comment types.
- **Coded values for export (proposed):** one extraction for every coded value of a case,
  whatever its source: the **body site** (wizard page 1), the answers of the case description form, the answers of comment
  forms, and a comment's **morphology code**. Each value is the same record: code, system, display, case, source (case
  description or comment type), author, time. Several final assessments: all are exported; an edited comment: the current
  value (the audit keeps the history).
- **Later:** "Further request" (iPath.NET's request to the sender for more information).
- Open for the mockups: choosing the type and the morphology code in the comment area (09); the setting in group settings
  (12, today "Comment types · planned" and "Coding · planned"); the image view (10) says "Note" instead of "Comment".

## Superseded (2026-11-01, after a design walkthrough)

Later decisions replace these earlier statements; read the sections above with these corrections:
- **§8 sidebar with pinned/recent groups and an icon rail, mockup 06's sidebar** → superseded by mockup 13: the sidebar is
  a menu of places (Home · Me · Administration · Developers), no groups. Per-group unread counts live on "My groups".
- **§2 "Phone: no toolbar", ⋮ bottom sheet** → superseded by §12: the case and group toolbars stay on the phone,
  icon-only.
- **§5 "dark background" for the image view** → superseded by mockup 10: the image view follows the app theme; only the
  focus view (mockup 11) is black.
- **§4 paging "skip/take, the phone appends"** → as built: numbered pages on desktop, a keyset cursor (endless scroll) on
  the phone. Same user-facing behaviour.
- **§1 "No table look"** → applies to the pages for doctors; admin pages use standard tables (§13).
- **Case page back button**: The maintainer's review note 11 (named back button first in the toolbar) is binding and added to
  mockup 09's rules.
**§6 membership modes: three, as decided in doc 40** (Inherit · Inherit + delta · Own; delta = added + excluded,
exclusion audited with reason). The built two (Inherit / Own) are incomplete: Inherit + delta is to be added. Not decided: §2 FAB for "New case" on the phone; §8 global search in the top bar. Decided (the maintainer 6 Nov 2026): §8 notifications bell in the top bar, one list of messages and case events, live when signed in (mockup 09).
