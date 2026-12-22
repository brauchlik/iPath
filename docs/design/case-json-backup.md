# case.json: the backup of a case, next to its files (STORE3)

A storage profile with a **readable layout** (Google Drive) keeps one file named `case.json` in the folder of every case, beside the case's files:
`root / community / group / yyyy-MM-dd - case title / case.json`. It is a plain, complete copy of what the database holds **about that case**, so that the case can be read,
backed up and processed outside iPath (external algorithms can run on these files on purpose).
Stores without a readable layout (a folder on the server, S3 later) write none: for them the database is the backup context.

> **The backup is complete, including hidden comments (blind opinions). Only restricted administrators may have access to the Drive folder.**
> iPath's access rules do not apply inside Drive: whoever may open the folder may read everything below it, drafts, unpublished cases and the hidden opinions included.

## When it is written

- **Per profile switch** `writeCaseJson` (field of the profile, default on for a Google Drive profile; the profile editor shows it as "Write case.json"). A profile saved before the switch existed counts as on.
- **A change queues a write.** Every save that touches a case (the case, its documents and files, comments, comment forms, questionnaire responses, task assignments) adds one row to `CaseJsonChange` in the same save.
  Nothing is queued while no profile keeps a case.json. The write is done by the same restart-safe pass that renames folders (`DriveFolderSync`, once a minute): it waits **one minute** after the change,
  so a burst of changes is one write, builds the document from the database as it is then, and deletes exactly the queue rows it saw (a change that commits meanwhile stays queued).
- **Backlog.** A case of a community on the profile that has never been written (a profile assigned later, the switch turned on, a new case) is found from the database, up to 200 cases per pass.
- **Unchanged content is not sent again** (SHA-256 of the last write, kept in `ExternalCaseJson`).
- **Failures** are counted on the case's `ExternalCaseJson` row (attempts, time, a reason code), retried with a growing pause (1 minute doubling to 1 hour) and shown in the profile's status line
  (`pending` counts folder renames and removals **and** case.json writes, `failed`, `lastError`).
- A re-import (the old system wins) changes case content through the normal save, so it queues exactly the cases whose rows it changed; an unchanged re-import queues nothing.
- Changes to the **names** of the community, group or an author do not queue the cases' files; the new name appears with the case's next change (the folder names themselves follow within a minute).
- The case folder is created by the first write if no file has been stored yet. A trashed case keeps its file (the state says `TrashedOn`); a deleted case loses its folder, and the file with it (see "What an erasure must touch").

## The file

UTF-8 without a byte order mark, indented by two spaces, `\n` line ends, a final newline. **Stable order:** the keys appear in the order below, every key is always written (`null` when empty), lists are sorted
as stated. Times are ISO-8601 UTC with milliseconds (`2026-03-09T14:00:00.000Z`), ids are strings (GUIDs, lower-case with dashes), enums are written by name. The file is rewritten as a whole.
`schemaVersion` changes only when a key is removed or its meaning changes; new keys may be added in a later version (readers ignore keys they do not know).

```
schemaVersion      1
caseId             "…"
community          { id, name }
group              { id, name }
owner              person | null
case               { state: Draft|Published|Unpublished|Removed, title, subtitle, accessionNo, description, descriptionFormat: Plain|LegacyHtml,
                     legacyDescriptionHtml, caseType, legacyType, bodySite: { code, title, qualifiers: [{ axis, code, system, title }] } | null, blindOpinions, legacyAllowAdd, legacyId,
                     enteredOn, publishedOn, trashedOn, removalReason, importedOn, createdOn, createdBy, modifiedOn, modifiedBy, version }
files              [ { id, parentId, kind: Image|Folder|ExternalSlide|Wsi|File, sortOrder, fileName, contentType, size, sha256, storageProfile, importStatus,
                       driveName, title, description, stain, magnification, url, host, legacyId, createdOn, modifiedOn } ]     by parent, sortOrder, id
comments           [ { id, fileId, author: person, type: Note|Comment|FinalAssessment|FollowUp, text, postedOn, editableUntil, lockedOn, removedOn, removedBy,
                       morphologyCode, view, hidden, hiddenReason, legacyType, legacyStatus, legacyId, importedOn, createdOn, modifiedOn,
                       forms: [ response ] } ]                                                                              by postedOn, id
forms              [ response ]                                       the case's questionnaire answers, by questionnaire id
tasks              [ { id, type, mode, state, assignee, assigner, note, deadlineOn, attempt, createdOn, acceptedOn, closedOn, closedBy, reason } ]     by createdOn, id
history            [ { occurredOn, action, actorId, payload } ]       the audit entries about the case (ids and field names, as the audit table keeps them), by time

person             { id, userName, displayName }   userName as iPath shows it; for an account whose user name is an e-mail address the person's name, never the address; null when unknown
response           { questionnaireId, questionnaireName, versionId, versionNumber, createdOn, modifiedOn, response: <the stored FHIR QuestionnaireResponse as JSON>, raw }
                   (raw only when the stored text is not valid JSON)
```

**Hidden comments.** `hidden` is true for a comment iPath keeps from ordinary readers at this moment: in a blind-opinions case every comment except an imported image's own comment.
`hiddenReason`: `BlindOpinionNotLocked` (its author has not locked it and the grace time is not over: nobody else sees it) or `BlindOpinionUntilReaderLocks` (locked: others see it only after they have locked their own opinion).
The text of a hidden comment **is in the file**. A removed comment is a tombstone as the database keeps it (empty text, `removedOn`, `removedBy`). The files list carries the **Drive-relative name** (`driveName`) for files that are in this profile.

## What is in the file and what is left out, per table

| Table | In the file | Left out on purpose |
|---|---|---|
| `Cases` | all columns of the case (content, state, times, versions, legacy fields, the audit stamps) | nothing |
| `Communities`, `Groups` | id and name of the case's community and group | all settings, rules, texts, members |
| `Users`, `UserProfiles` | id, the shown user name, the person's name (author, owner, task people, closer) | **e-mail address, password hash, security stamp, 2FA data, tokens, devices, phone, address, institute, every other profile field, account settings** |
| `CaseDocuments`, `CaseImages` | tree, kind, order, file name, type, size, SHA-256, profile, import status, caption, stain, magnification, link, legacy ids, times | the bytes, the blob key, thumbnails |
| `Comments`, `CommentResponses` | every comment with its author, type, text, times, lock, removal, region (view), morphology code, legacy fields, hidden flag and reason, the form answers | nothing |
| `QuestionnaireResponses`, `Questionnaires`, `QuestionnaireVersions` | the stored response JSON as is, the questionnaire id and name, the version id and number | the questionnaire definitions |
| `TaskAssignments` | every task of the case | nothing |
| `AuditLog` | the entries whose object is this case | entries about other objects; the hidden-opinion reveals of managers appear here as stored |
| `CaseVisits`, `CaseDocumentVisits` | – | who looked when (not case data) |
| `Notifications`, mail, messages | – | notification and message data |
| `ErrorLogEntries` | – | the developers' error log (ERRLOG1); never exported, it is a diagnostic aid and not case data |
| every other table | – | other cases, settings, accounts, sessions, import runs |

Widening the file later is a new key (and a note here); narrowing needs a `schemaVersion` change.

## What an erasure must touch

The titles of groups and cases are personal data once cases are real, and they are copied into the Drive mapping. An erasure of a case, a group, a user's cases or the final erasure of the old system's content must reach **all** of:

1. the **database rows** of the case (the normal delete: case, documents, images, comments, responses, tasks; the audit entries follow the audit retention);
2. the **mapping rows** that hold copies of names: `ExternalFolder` (`Name`, `SourceName` of the community, group and case folder), `ExternalBlob` (`Name`), `ExternalCaseJson` and `CaseJsonChange` (ids only);
3. the **Drive objects**: the case folder with its files and `case.json`, deleted for good (`files.delete`, never the trash), and the group and community folders once nothing is left below them;
4. the **local copies**: the whole-file cache of the profile (the cached originals and the cached `case.json`) and the thumbnails.

Where it stands today: a discarded draft, a purged trashed draft and the daily draft purge delete the case rows and their image rows (the blobs go through the store, cache included); the folder pass then finds the case gone and removes
the Drive folder, the file rows, the case.json state and its queued changes, **and deletes the case.json through the store in front of Drive so its cache copy goes too** (tested: `CaseJsonTests.Erasure_…`). The rows that hold the names go with the folder; a removal that
fails is retried and stays visible in the profile status until it works. There is **no delete of a group, a community or a user's cases** in the application yet, and the import abandon (`abandon-legacy-run`) only ends a run and writes nothing to Drive.
Whoever adds such a delete must delete the rows as in 1 and let the folder pass do 2 and 3 (it works from the database), and must check 4. A profile that cannot be used (its key unreadable) does no removal until it works again: the mapping rows stay and are the work list.
Mapping names longer than their column are cut before the insert (`ExternalFolder.SourceName` at 300, folder and file names at 200 characters), never a failed insert.
