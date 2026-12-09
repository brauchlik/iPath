# Open points for the maintainer (draft 1)

This file is for the review of the draft. Delete it before the manual is published.

Every point below also has a `TODO (Kurt)` line in the page that it belongs to.

## Things that differ from the brief or from other documents

1. **Converter output.** The brief said "pyramid BigTIFF". Since converter version 0.4.0 the output is a `.dzi.zip` (Deep Zoom tiles in a stored zip). The code and the converter's README agree. [slide-converter.md](slide-converter.md) says `.dzi.zip`.
2. **Platforms.** The release notes say "Windows only". The release checklist (`RELEASING.md`) also uploads a Linux AppImage. The manual says Windows.
3. **Button label.** The iPath page says **Upload with Slide Converter**. The converter's own help text says "Upload with slide converter" (small letters). The manual uses the iPath label.
4. **Setup button.** The converter's button says "Only standard scanners (SVS)". The first part it downloads also reads .ndpi and .mrxs. The label may confuse people.
5. **Discard a draft.** The wizard says "It cannot be undone". The system settings say a deleted draft can be restored from **My drafts** for some days. I found no restore button.
6. **"Profile page is coming soon".** Two texts on the start page still say this. The profile page exists.
7. **Self-service tasks.** **Take this case** and **Ask for a follow-up** are switched off in the UI, but the strategy texts still describe them.
8. **Desktop only.** The brief says the admin area is desktop only. The UI says "best on a desktop".

## Questions for you

- Privacy wording: no patient names, no patient data in file names, a warning that a label is **not** anonymisation. Is the wording right? Should the wizard show a similar warning?
- A direct browser upload of an **.svs** keeps the label and overview pictures in the stored file. Do you want this warning in the manual? Recommend the converter for every slide?
- Should the manual give numbers (4 GB per file, 500 files per case, 24-hour links) or say "ask your administrator"? They are server settings and the user cannot see them in the web UI.
- Is **"title only"** the publish rule to document? The server message also mentions text or a questionnaire answer.
- The AI assistant in the wizard: confirm the section. Is a cloud AI really offered?
- Does **Done** on a task need a comment first (final assessment or follow-up)?
- How do users get the Android app (store, download, test build)? The repository has no release key.
- Which emails does iPath send besides the daily summary and the task emails (for example an unread digest)?
- Is the grace time for comments shown to users anywhere with a fixed number?
- Support channel for the converter: GitHub issues? And the real link of the GitHub Releases page.
- Should the manual describe the case room (**Start a room**)? It is not covered in this draft.
- Admin skeleton: explain "own members" and "members from the community" for groups, and say where the upload limits are changed.

## What I could not verify in the code

- **Nothing was run.** I read the code, the texts and the documents. I did not start iPath, the converter or the app. All screens are described from the source.
- **The converter on Windows.** The reports for the last converter sprints say that nothing was run on Windows yet. JPEG tiles made by the Windows build of libvips may fail the converter's check. Ask for a real Windows test before you publish the converter page.
- **The first-start download** (sizes, button names) is taken from `engines.json` and the window's HTML and script, not from a run.
- **SVS with JPEG 2000** is expected not to display (inferred in the design notes, not tested).
- **Real slides.** The converter was tested with public sample slides only. No real VSI or JPEG 2000 SVS was converted.
- **Who sees which buttons** (for example **Add images**, **Tasks**, **Settings**) comes from the rules in the code. I did not try every role.
- **The mobile app**: the feature list is from its README and its screens. The wipe and lock rules are from `policy.ts`.
- **Mail**: I could not see which emails really go out in a live system.
- **Languages**: German and French texts exist in the code. I did not check how complete they are. The manual uses the English labels.
- **Screenshots** are placeholders. Nothing was captured.
