# Tasks

> **Draft.** Lines marked `TODO (Kurt)` are open questions.

A **task** asks one person to do something on one case. There are two kinds:

- **Review**: look at the case and give an opinion.
- **Follow-up**: add the follow-up of the case (for example, what happened to the patient).

Tasks exist only for published cases. A group can switch tasks off.

## When someone asks you

You get a notification: "A review of … was proposed to you" or "… assigned … to you". If you switched on **Email me about tasks**, you also get an email without case details. In the menu, **My tasks** shows a number for tasks that wait for you.

<!-- SCREENSHOT: the case page with the task banner "You are asked to review this case." and the buttons Accept and Decline -->

Open the case. A banner at the top says "You are asked to review this case." (or "…add a follow-up to this case."). If there is a deadline, the banner shows it ("due …"). You have these buttons:

| Button | What it does |
|---|---|
| **Accept** | You take the task. It is now "In progress". |
| **Decline** | You say no. You may give a reason (optional). The task goes on to someone else, or back to the moderators. |
| **Return** | After accepting, you give the case back. You must write a reason. |
| **Done** | You finished the task. |

A proposal has a time limit that the group sets. If you do not answer in time, the task expires: "The proposal for … ran out unanswered".

> TODO (Kurt): Does **Done** ask the person to write a comment first (a final assessment or a follow-up)? I found no such rule in the UI. I did not check the server.

## My tasks

**My tasks** in the menu lists your tasks in three tabs:

- **Waiting for me**: proposed to you, no answer yet.
- **In progress**: you accepted them.
- **Done**: you finished them.

Press a task to open the case. The buttons are there.

## Moderators: asking someone

Moderators of a group (and system administrators) see the button **Tasks** on a case page, and **Tasks** in the group. In the case, press **Assign…**.

1. Choose the **Kind of task**.
2. Choose a **Person**. The list shows the best match first: people whose specialisation matches the body site, then people with the fewest open tasks. People who cannot be asked (for example the owner of the case) are hidden. You can show them with **Also show people who cannot be proposed**.
3. Choose **How**: **Propose** (the person can accept or decline) or **Assign directly** (the person has the task at once).
4. Add a **Deadline** and a **Note for the person** if you like. Both are optional.
5. Press **Propose** or **Assign**.

You can **Cancel task** while it is open. The group's page **Tasks** shows the open tasks, the cases without a reviewer, and the history.

A group chooses its **Task strategy** in its settings: **No tasks**, **Self-service**, **Automatic**, **Moderator**, or **Self-service or moderator**. With **Automatic**, iPath proposes each published case to the best consultant, then to the next one after a decline or a time-out. Only people who switched on **Consultant** in their profile can be asked.

> TODO (Kurt): The buttons **Take this case** (for consultants) and **Ask for a follow-up** (for owners) are switched off in the UI at the moment ("moderators only for now", says a comment in the code). The strategy texts still say that a consultant can take a case. Should the manual mention self-service, or leave it out until the buttons are back?
