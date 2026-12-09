# Administrator's guide

> **Skeleton only.** Each heading below has one or two sentences. The full text is still to be written. Lines marked `TODO (Kurt)` are open questions.

The admin area is best used on a desktop computer. The pages are too wide for a phone. In the menu on the left, it appears under **Administration**.

What you see depends on your role:

| Role | Sees |
|---|---|
| **System administrator** | Everything: **Users**, **Groups**, **Communities**, **Questionnaires**, **Content**, **Email**, **System**, and the feedback list. |
| **Community administrator** | **Communities** and **Groups** of the communities they administer. |
| **Moderator** | The **Settings**, **Members** and **Tasks** buttons of their own group, on the group page. |

> TODO (Kurt): The brief says "desktop only". The UI itself says "The admin area is best on a desktop". I used the UI wording. Is a stricter statement wanted?

<!-- SCREENSHOT: the Administration block of the left menu, as a system administrator sees it -->

## System settings

**Administration › System › Settings.** Settings that apply to the whole of iPath: the default community for new users, the contact address shown in Help and in mails, how long deleted drafts and the event log are kept, the read-only mode with a message in the band at the top of every page, and a switch about the passwords of imported accounts. Other tabs show the event log, the server (read only) and the value sets that were loaded (read only).

## Communities and groups

**Communities** (**Administration › Communities**). Create a community and set its name, its slug, whether it accepts registrations, its portal text and its terms. Approve applications here (**Approve**). Further settings: the General form, the comment grace time, the storage profile, the tasks and **Slide Scan upload** (see below).

**Groups** (**Administration › Groups**). Create a group in a community and choose whether its members are its own or come from the community. Group settings are in sections: **Basics**, **Cases**, **Comments**, **Tasks** and **Other**. They cover blind opinions, the case template, the case types, the questionnaires and **Slide Scan upload**.

> TODO (Kurt): Explain "own members" and "members from the community" in plain words, with an example.

## Users and roles

**Administration › Users** (system administrators). Find a user with the filters (**Active**, **Locked**, **Banned**, **Not confirmed**, **Imported**, **Admin**). A user page has the tabs **Profile**, **Account**, **Communities**, **Groups** and **Notifications**. Roles in a community or group are **Member**, **Moderator**, **Admin** and **Banned**. A person can also be a **Consultant**, who can be asked to review cases. Moderators and community administrators manage memberships in a grid, and every change can be undone before saving.

## Languages

**Administration › System › Languages.** The administrators choose which languages iPath offers. English is always on. Texts that are not translated yet appear in English. Translating is done in Weblate, not in iPath.

## Storage and Slide Scan upload per community

**Administration › System › Storage** lists the **storage profiles**: named places where iPath keeps uploaded files (a folder on the server, or Google Drive). One profile is the server default. A community can use its own profile. Existing files stay where they are.

**Slide Scan upload** (whole slide images) is **off by default**. A system or community administrator switches it on for a community (**Communities › the community › Cases › Slide Scan upload**). A group can use **As the community**, **On** or **Off**. A moderator can only switch it off for the group. Slide Scans that already are in a case stay there.

> TODO (Kurt): Add the file size limit, the number of files per case and the lifetime of upload links. They are server settings (not editable in the admin pages). Where should the manual say they are changed?

## Mail

**Administration › Email.** The tab **Sending** shows the outgoing mail queue and lets you pause and resume sending, and send a test mail. The tab **Settings** sets the sender and the outgoing mail server.

**Mail import** (**Administration › System › Mail import**). A message sent to one of the listed mailboxes becomes a case. The sender must have an active, confirmed account that may start cases in the group.

## Push notifications

**Administration › System › Push.** Optional. With push on, a phone with the app can be woken when the app is closed. The notice never contains case content. You need a Firebase project id and a service-account key. Saving needs your authenticator code.

## Other pages

- **Sign-in** (System): Google and OpenID Connect providers. Saving needs your authenticator code.
- **API tokens** (System): tokens for scripts that act as a user.
- **Content**: news, the front page, further pages and the terms of use. A new version of the terms asks every user to accept it at the next sign-in.
- **Questionnaires**: the forms that groups offer in the case wizard.
- **Feedback**: what users sent with **Give feedback**.
- **Two-factor authentication.** System administrators set it up on their **Security** page. A code from an authenticator app is needed once per session for sensitive actions.

Back to the [manual](../).
