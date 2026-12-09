# Finding your way

> **Draft.** Lines marked `TODO (Kurt)` are open questions.

## The start page

After you sign in, the start page says **Welcome, …**. It shows:

- the news and the front page text of iPath,
- your **Communities**, each with your role: **Waiting** (your application is not decided yet), **Member** or **Admin**.

<!-- SCREENSHOT: the start page of a signed-in member with the list of communities on the right -->

## The menu on the left

On a phone, press the **Navigation** button to open it.

| Menu item | What it shows |
|---|---|
| **Home** | The start page. |
| **My groups** | All your groups, your role in each, and the number of cases. Press **Show all groups** to see the groups of all your communities. |
| **New cases** | Cases you have not opened yet, in all your groups. |
| **New comments** | Cases with comments you have not read yet. |
| **My cases** | Cases you started. |
| **My tasks** | Cases you are asked to review (see [Tasks](tasks.md)). |
| **My drafts & unpublished** | Your own drafts and unpublished cases, in all groups. Only you see them. |
| **My profile** | Your name, organisation and specialisation. |
| **About** and **Help** | Information about iPath, news and help texts. |

The numbers next to some items count what is new.

Administrators also see an **Administration** block here. It is described in the [admin section](../admin/).

## A group and its case list

Open a group from **My groups**. On the start page, a click on one of your communities opens **My groups** for that community ("Your groups in …"). You see the **case list** of the group.

> TODO (Kurt): The menu on the left also shows a list of groups under **My groups** ("You are not in a group yet" when it is empty). Check on a live server how this list looks, then describe it here.

<!-- SCREENSHOT: a case list with the filter row, the sort menu and a few cases -->

Each case shows its title, the sender, the date, the number of images and comments, and whether it is new for you. You open a case with a click.

To find a case:

- Type in **Search title and description**.
- Press **My cases**, **Unread only** or **Drafts** to filter the list. **Clear filters** brings everything back.
- Use **Sort** to choose **Newest first**, **Oldest first**, **Last activity** or **Title A–Z**.
- Press **Mark all as read** to mark all unread cases in this group as read.

Long lists load more cases as you scroll.

At the top of the group page, you find these buttons:

- **New case**: starts the case wizard (see [Creating a case](create-a-case.md)). You see it only if you may start cases in this group.
- **Info**: the community, the moderators, the members, the blind-opinion setting and the description of the group.
- **Settings**, **Members** and **Tasks**: only for moderators and administrators.

## Reading a case

A case page shows, from top to bottom:

1. The **title**, the **Sender**, the **Date**, the **Group** and the **Accession no.** (the sender's own reference). A case that is not published also shows its **Status**.
2. The clinical information and the sender's question, the **Body site**, and the answers of the questionnaire (**Show form** opens all answers).
3. The **Images**. Press an image to open it in the viewer.
4. The **Discussion**.

<!-- SCREENSHOT: a published case with the gallery and the discussion -->

The buttons above the case depend on your role and on the state of the case. You may see **Comment**, **Edit**, **Add images**, **Fullscreen**, **Publish** or **Unpublish**, **Start a room** and **Tasks**.

> TODO (Kurt): The case room (**Start a room**) is not described in this draft. Do you want a page for it?

### The image viewer

Open an image to zoom in and out (**Zoom in**, **Zoom out**, **Fit to the window**). **Full screen** removes everything else from the page. **Download** and **Download original** give you the file.

Slide Scans open in the same viewer. You can move the slide and zoom in to the full resolution. Slide Scans made with the Slide Converter have no scale bar (see [Slide Converter](../slide-converter.md)).

Old cases can contain links to slides on other websites. They show as **WSI · …** tiles and open in a new tab.

### Comments

1. Press **Comment**, or click in the box **Add a comment…**. The key **c** also works.
2. Choose the **Type** if the group offers several: **Note**, **Comment**, **Final assessment** or **Follow-up**.
3. Write your text and press **Save**.

When you comment on an image, you can write a note for that image only. When the image is a Slide Scan, the box **Save view with comment** keeps the part of the slide you were looking at. A reader can later press **Go to the marked area**.

After you save, only you see the comment for a short time. You can still change or delete it. Then it is published for the group. The **grace time** is set by the community administrators.

> TODO (Kurt): Is the grace time visible to users in a fixed place? The UI says "Only you see it until 14:05, then it is published". The manual does not name a number.

**Blind opinions.** Some groups hide the opinions of others until you have given your own. The case then says "Opinions are hidden on this case". Write **Your opinion** and press **Lock my opinion**. After that, you see the others.

Next: [Creating a case](create-a-case.md).
