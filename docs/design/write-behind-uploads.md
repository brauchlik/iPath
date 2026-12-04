# Write-behind uploads: save locally first, upload in the background (STORE4)

Reason: after the first Google Drive uploads the thumbnails of a new picture took a while to appear. Today's cost: the upload handler wrote the original to the profile **before** the case page could show it, and
with Drive every first thumbnail read the original back from Drive. The answer: save the new original locally first, make everything the user sees from that copy, and upload in the background.

## What changes, what does not

- **Only the new upload of a profile with a remote store** changes: the store sits behind `CachingBlobStore` (Google Drive; the same rule will hold for S3). `IBlobStorage.WriteDeferredAsync` is called by the upload handler **only**;
  every other writer (the legacy import, `move-legacy-images`, `move-blobs`, seeds, the profile check) keeps `WriteAsync` and writes straight to the profile. A profile whose store is local (the `local` profile, a folder profile) and a
  spool without room also use `WriteAsync`.
- **Thumbnails** were already local (`Files:Root/thumbnails`, written by `MagickThumbnails`; no profile type stores them). Nothing is moved; existing files are untouched. What changed is where the **original** comes from for a pending
  image: `CachingBlobStore.OpenReadAsync` looks in the cache, then in the **spool**, then asks the store. The thumbnail code, the classifier, the inspector and the viewer all read through `IBlobStorage`, so none of them needed a change.
- **The case page** is unchanged: no new state in any DTO. Only the admin's Storage tab shows the queue.

## Parts

| Part | Where | Job |
|---|---|---|
| `UploadSpool` | `Infrastructure/Files/UploadSpool.cs` | one `LocalFolderBlobStore` per profile under `Files:Spool:Folder` (the cache's own file writer: temporary file, move, hash while writing, key check). Cap (`MaxBytes`) and free-space guard (`MinFreeBytes`). `Promote` moves a confirmed file into the cache. **No eviction.** |
| `PendingUpload` | table, one row per image (`ImageId` key) | `StorageProfileId`, `BlobKey`, `Size`, `Sha256` as received, `Attempts`, `NextAttemptOn`, `FailedOn` (flag), `LastError` (a code). Inserted in **the same save** as the image row, so both commit or neither; if the save fails the spool file is deleted like any uncommitted blob. |
| `CachingBlobStore` | `Files/BlobCache.cs` | `WriteDeferredAsync`, `UploadFromSpoolAsync` (presence check, upload, SHA-256 check, promote), reads from the spool, deletes everywhere. |
| `IBlobPresence` | `Application/Files/StoragePorts.cs` | "does the store hold this key, with this hash?" without reading it; Drive answers from its index (`ExternalBlob`). |
| `WriteBehindUploads` | `Files/WriteBehindUploads.cs` | the hosted service: a pass every 10 s (same pattern as `DriveFolderSync`: restart-safe, derived from the database, one pass at a time). |

## Never lose a file

1. The spool file is the only copy until the profile confirmed. It is deleted by nothing but the job (after confirming, by moving it into the cache) or by the image's deletion.
2. "Confirmed" means the adapter returned from `WriteAsync` **and** the size and SHA-256 it reports equal those the spool received. For Drive the adapter has by then stored the file id in `ExternalBlob` (an index row that cannot be saved deletes
   the file again), so the id is stored before the spool copy moves.
3. A crash between "confirmed" and "row cleared" leaves the row and (usually) no spool file: the next run finds the key in `ExternalBlob` with the same hash and only clears the row (**no second upload**). A crash before the profile
   confirmed leaves row and file: the next run uploads. Overwriting an existing key in Drive is itself safe (new file, repoint, delete old), so even the unlucky case never makes two files.
4. An upload that cannot succeed is retried (1, 2, 4 ... 30 minutes), then **flagged** after 8 tries (`FailedOn`; shown to the admin, one error log line) and retried every 6 hours. Its file stays in the spool. A row whose spool file is gone and
   whose bytes Drive does not have is flagged at once (`SpoolFileMissing`).
5. The row is dropped, with its spool file, only when the image row is gone or names another profile or key (deleted, or moved by `move-blobs`, which reads the bytes from the spool and writes them to the target itself). If the image was
   deleted while its upload ran, the file the job just put into the profile is deleted again.

## case.json (STORE3)

The case.json lists a file's **Drive name** (`driveName`) from the `ExternalBlob` index, which has a row only after the upload. While the upload is pending `driveName` is `null`, so the backup never says a file is in Drive before it is
(verified by a test that builds the document while the file is in the spool, then after the upload). The job adds one `CaseJsonChange` for the case when it clears a row, so the case.json is rewritten with the name within the usual minute.
The `sha256`/`size` in the backup are those of the image row and are true either way (the spool received exactly those bytes).

## Shutdown

`WriteBehindUploads.StopAsync` stops taking new rows at once and lets the running upload continue until the host's shutdown token fires (the host's shutdown time), then cancels it; a cancelled upload is not a failure (no attempt is
counted) and the row is resumed at the next start.

## Limits

- One process (ADR 0001). Two processes would both claim the same rows; the presence check would catch most double uploads, the rest is the overwrite rule above.
- A very large queue is processed 20 rows per pass, oldest first, one at a time.
- Resumable browser uploads, uploads straight from the browser to Drive and moving thumbnails already stored in a profile are not part of this.
