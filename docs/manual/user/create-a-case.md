# Creating a case

> **Draft.** Lines marked `TODO (Kurt)` are open questions.

You create a case with the **case wizard**. It has a few short pages. You can leave at any time and come back later. The case stays a **draft**, and only you see it, until you press **Publish**.

You may start a case only in a group where you are a member. If you do not see the **New case** button, you are not a member of this group.

## Before you start

- Do not write the name of a patient. Use a short title and your own reference.
- Have your images ready. You can add them in the wizard (see [Uploading images](upload-images.md)).
- For a **whole slide image** from a scanner, see [Slide Converter](../slide-converter.md). The converter link is made on the case page, not in the wizard (see below).

## Open the wizard

1. Open the group (see [Finding your way](finding-your-way.md)).
2. Press **New case**.

The wizard shows the name of the group at the top and a row of steps. At the top right you see **Not saved yet**. This changes to **Draft saved** after the first page.

<!-- SCREENSHOT: the wizard on page 1 "Case" with the step row and the buttons at the bottom -->

The buttons at the bottom are always the same:

- **Back**: the page before.
- **Finish later**: saves this page and leaves the wizard. The draft stays.
- **Next: …** (the name of the next step). On the last page this button is **Publish**.

No page blocks **Next**. You can skip anything and fill it in later.

## The steps

Most groups have these steps:

1. **Case**
2. **Body site**
3. **Questionnaire** (only when a questionnaire exists for your body site)
4. **Images & publish**

Some groups use the AI assistant (see "AI suggestions" below). Their steps are **Case**, **Images**, **Body site & questionnaire**. Publish is on the last page.

### 1. Case

| Field | What to write |
|---|---|
| **Accession no.** (optional) | Your own reference number. |
| **Title** | A short title, for example "Cervical lymph node, 34 y, m". The title and accession number are for you and the group to find the case. They are not medical data. |
| **Subtitle** (optional) | One line, for example "Colon, biopsy 2024". |
| **Case type** | Choose one: **Biopsy**, **Cytology**, **Resection** or **Second opinion**. A group can have its own list. |
| **Clinical information and your question** (optional) | Free text, in any language. If the group has a template, press **Insert the group's template**. |
| **Blind opinions (consensus)** | Tick this if members should see the opinions of others only after they locked their own. You see this box only if the group offers it. |

The title can be at most 200 characters.

When you press **Next**, iPath creates the draft. This is also when uploads can start.

### 2. Body site

The body site is the place in the body the case comes from. iPath uses the ICD-O topography list.

You have two ways:

- **Search.** Type in **Search for a body site**, for example "neck node", "thyroid" or a code like "C77". Press a result to select it.
- **Browse.** Choose a region on the left, then go step by step to the finer sites. **All regions** shows the full list.

The line **Selected:** shows your choice. **Clear** removes it. Press **Accept this site and continue** to go on. If you do not know the site, press **Skip** (continue without a body site).

<!-- SCREENSHOT: the body site page with the search box, the regions on the left and the "Selected:" line -->

Under the list, iPath tells you whether a questionnaire exists: "no form for this site", "form …" or "n forms to choose from".

If the list of body sites is not available, the page asks for the code (like C77 or C77.2). You can also skip the step.

> TODO (Kurt): Morphology (a code like 9901/3) appears in comments, not in the wizard. Is that right for the manual?

### 3. Questionnaire

This page only appears when a questionnaire matches your body site. If more than one matches, use **Select form** to choose.

Answer what you know. Answers are stored as codes, so every reader sees them in their own language. Some questionnaires ask for the case type. Their answer then replaces the type from page 1.

iPath saves the answers when you leave the page.

### 4. Images & publish

At the top, the page shows the title. If you have not written one, iPath suggests one from the body site. It says "Please check the suggested title". Press the pencil to change it, then **Use this title**.

Below, you add the images. See [Uploading images](upload-images.md). Uploads start at once and go on in the background. You can continue meanwhile.

The box **How the case will read** shows the case as the group will see it.

When you are ready, press **Publish**. This shows the case to the members of the group. Images that are still uploading are added when they finish.

A case needs a **title** to be published. If the title is empty, iPath asks for it. The wizard says that nothing else is required.

> TODO (Kurt): The server's own message says "Give the case a title, some text of your own or answer a questionnaire before it is published". The wizard always asks for a title first. Is "title only" the rule you want to document?

## AI suggestions

> TODO (Kurt): Please confirm this section. I describe only what the wizard shows. I did not check whether any real server has the assistant switched on. The wizard texts mention both a "local" and a "cloud" AI. Is a cloud AI really offered?

If your group uses the assistant, the wizard reads the clinical text after page 1 and suggests a body site, a questionnaire and some answers. A line at the top says what it is doing: "AI is reading the case… you can go on."

- Suggestions are marked **suggested by AI**. Please check them. You can remove one answer, or press **Remove all**.
- Tick **Don't use AI for this case** on page 1 if you do not want it.
- If your text seems to contain a name, an email address, a phone number or a birth date, the assistant does not run. The line then says "AI not used".
- The line also tells you where the text was read: on the iPath server's own AI, or by a cloud AI.

## Saving, leaving and coming back

- **Draft saved** at the top means the draft exists on the server. The wizard saves a page when you press **Next**, **Back** or **Finish later**. It does not save every keystroke.
- **Finish later** and the **✕** button ("Close (the draft stays)") save the page and leave. The group's case list then says "Draft saved" with a link to continue.
- If a page cannot be saved (for example because the network is down), the wizard shows the reason. Press **Finish later** again to leave anyway. The draft keeps what was saved before.
- Open your drafts under **My drafts & unpublished** in the menu. Open a draft and press **Continue in the wizard**.
- **Discard** (the bin at the top) deletes the draft. iPath first asks "Discard this draft?" and says what will be deleted.

> TODO (Kurt): The discard dialog says "It cannot be undone". The system settings page says users can restore a deleted draft from **My drafts** for some days ("Keep deleted drafts"). I found no restore button on the **My drafts & unpublished** page. Which is right?

If someone else changed the case at the same time, the wizard says so. Press **Reload the case**. What you typed is kept.

## After publishing

A published case appears in the case list of the group. Members who asked to be told about new cases get a notification (see [Notifications](notifications.md)).

As the owner, you can still:

- **Edit** the title, text, body site and questionnaire answers.
- **Add images** (this also gives you the link for the Slide Converter).
- **Unpublish** the case, so that members no longer see it. You can **Publish** it again.

Next: [Uploading images](upload-images.md).
