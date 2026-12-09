# Uploading images

> **Draft.** Lines marked `TODO (Kurt)` are open questions.

iPath handles two kinds of pictures:

- **Normal images**: photographs from a camera or microscope, screenshots, scans. You upload them in the browser.
- **Whole slide images (WSI)**: very large scans from a slide scanner. iPath calls them **Slide Scans**. You can upload them in the browser or, better, with the [Slide Converter](../slide-converter.md).

## Where you add images

- In the case wizard, on the page **Images & publish** (or **Images** in groups that use the AI assistant).
- On the case page, with the button **Add images**. The owner of the case and the moderators of the group see this button. It is not shown for a removed case.

<!-- SCREENSHOT: the wizard's image page with the two tiles "Camera" and "Choose files" and a few uploaded images -->

## Normal images

### How to upload

1. Press **Choose files** (in the wizard) or **Upload** (on the case page). On a phone you can also press **Camera** to take a picture.
2. Select one or more files. You can also drop files from your computer onto the page ("Drop files here").
3. Each file shows a progress bar ("Uploading 40 %"). Uploads go one after the other. You can go on with other work, and you can sort the images while others are still uploading.
4. On the case page, press **Done** when you have finished.

iPath checks the **content** of a file, not its name. These picture types are shown in the viewer: JPEG, PNG, GIF, BMP, TIFF and WebP.

Other files, for example a PDF, are stored as plain files. People can download them, but iPath shows no preview.

> TODO (Kurt): Please confirm that the manual should mention plain files at all (PDF and similar). The wizard hint talks only about images.

### Order, cover, folders and removing

- **Order.** Drag an image to a new place. With the keyboard: press Space to pick it up, use the arrow keys to move it, press Space to put it down, press Esc to cancel.
- **Cover.** The first image is the **Cover** of the case. Drag another image to the first place to change it.
- **Folders.** On the case page, press **Folder** and give it a name. Open a folder after **Done** to upload into it.
- **Remove.** Press the ✕ on an image. For a few seconds you can press **Undo**.

### Limits

The limits are set by the iPath server, so they can differ between installations. Typical values:

- a single file up to **4 GB**,
- up to **500 files** in one case,
- for a normal picture, a maximum number of pixels.

A person may also have a storage limit and a daily upload limit. If you reach one, iPath says so: "You have reached the storage limit for your files" or "You have reached today's upload limit".

> TODO (Kurt): These numbers are defaults in the server configuration. Should the manual state numbers at all, or say "ask your administrator"? The user cannot see the limits anywhere in the web UI.

If a browser upload breaks off, it starts again from the beginning. Do not close the page before the upload is finished. For very large files, use the Slide Converter: it can continue where it stopped.

## Whole slide images (WSI)

### When can I upload Slide Scans?

Slide Scan upload is **switched off by default**. An administrator switches it on **for a community**. A group can switch it off for itself, and a community administrator can switch it on for a single group.

If it is off:

- the browser refuses a Slide Scan with the message "Slide Scan upload is not switched on for this community or group. Ask your administrator.",
- on the case page, the button **Upload with Slide Converter** is greyed out and shows the same message.

Slide Scans that are already in a case stay there, and everyone can still look at them.

### Which files can I upload in the browser?

iPath recognizes a Slide Scan by what is inside the file:

| File | What iPath does with it |
|---|---|
| **.svs** (Aperio) and other pyramid TIFF or BigTIFF files | Stored as a Slide Scan and shown in the viewer. |
| **.dzi.zip** (a "Deep Zoom" tile set in a zip, as written by the Slide Converter) | Stored as a Slide Scan and shown in the viewer. |
| **.ndpi**, **.mrxs**, **.vsi** and other scanner formats | Stored as a plain file. People can download it, but there is **no viewer**. Convert these files with the Slide Converter. |

> **Privacy.** A scanner file often holds a photo of the slide label and an overview photo. These can show a patient's name. An **.svs file uploaded as it is keeps these pictures** inside the stored file. The viewer does not show them, but they are there. The Slide Converter removes them before the file leaves your computer.
>
> TODO (Kurt): This comes from the design notes (the server accepts an SVS as it is). Please confirm that you want this warning in the manual, and whether you want to recommend the converter for every slide.

An SVS file that uses JPEG 2000 compression will most likely not display in the viewer. This was inferred from the code and not tested.

### The better way: the Slide Converter

The [Slide Converter](../slide-converter.md) is a small Windows program. It converts scanner files, removes the label and overview pictures, and sends the result to your case in small pieces that can be resumed. Use it for all Slide Scans, and always for large ones.

### Size

- The same file limit applies as for normal files (default 4 GB per file).
- The Slide Converter accepts scans up to one million pixels on each side. A converted Slide Scan is never bigger than the scanner file.

### After the upload

The Slide Scan appears in the **Images** of the case with a small preview. Press it to open the viewer. You can zoom in to the full resolution and use **Full screen**. When you write a comment, **Save view with comment** keeps the place you were looking at.

<!-- SCREENSHOT: a case page with one Slide Scan open in the viewer -->

Slide Scans made with the Slide Converter have no scale bar. The converter does not keep the pixel size.

Next: [The Slide Converter](../slide-converter.md).
