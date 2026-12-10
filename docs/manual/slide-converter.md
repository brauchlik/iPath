<script setup>
// The download addresses of the converter: change ONLY the next line when a new converter version is released.
const version = '0.8.1'

const tag = `slide-converter-v${version}`
const releases = 'https://github.com/brauchlik/iPath/releases'
const releaseUrl = `${releases}/tag/${tag}`
const setupUrl = `${releases}/download/${tag}/iPathSlideConverter-win-Setup.exe`
const portableUrl = `${releases}/download/${tag}/iPathSlideConverter-win-Portable.zip`
</script>

# The Slide Converter

> **Draft.** This page describes the current version of the converter. Lines marked `TODO (Kurt)` are open questions.

## Download {#download}

Current version: **{{ version }}** · For **Windows** only, for now.

<div class="dl-buttons">
  <a class="dl-btn" :href="setupUrl">Download the installer<small>iPathSlideConverter-win-Setup.exe · version {{ version }}</small></a>
  <a class="dl-btn alt" :href="portableUrl">Download the portable version<small>iPathSlideConverter-win-Portable.zip · version {{ version }}</small></a>
</div>

- The **installer** installs the converter like any Windows program.
- The **portable version** needs no installation. Unzip it into a folder and start `iPath Slide Converter.exe`.
- The <a :href="releaseUrl">release page</a> has the release notes and the checksums (`SHA256SUMS`), if you want to check your download.

The program is **not signed yet**. Windows SmartScreen therefore shows "Windows protected your PC". This is expected. Press **More info**, then **Run anyway**.

The converter is a **test version**. It is still being developed and is not a medical product. At each start it tells you if a **newer version** exists, and it can update itself (see [New versions](#new-versions)). Versions before 0.7.0 do not do this: they need one manual download from this page.

## What it does

A slide scanner writes very large files in its own format. A web browser cannot show these files. The **Slide Converter** is a program for your own computer that fixes this:

1. It reads the scanner file. It supports **.svs** (Aperio), **.ndpi** (Hamamatsu), **.mrxs** (3DHISTECH) and **.vsi** (Olympus / Evident).
2. It writes a new file that iPath can show in the browser. We call it a **Slide Scan**. It is a `.dzi.zip` file: the slide cut into small picture tiles, packed in a zip.
3. It **removes the label picture and the overview picture** of the slide. It also leaves out the scanner's own data: barcode, slide name, scan date and operator.
4. It saves the new file on your computer, under a name you choose.
5. If you give it the **upload link** of a case, it also sends a copy to that case in iPath.

The work happens on your computer. The converter goes online only for these things:

- at the **first start**, to download its parts (see below),
- when **you send** a Slide Scan to a case: it goes only to the iPath server of that case,
- at **each start**, to ask GitHub if a newer version exists (you can switch this off, see [New versions](#new-versions)),
- when you press **Update and restart**, to download the new version.

The browser link and the slide preview need no internet. The only new thing on your PC is the registry entry for the browser link (see [Open the converter from the case page](#open-from-browser)). It is local and is not sent anywhere.

<!-- SCREENSHOT: the converter window with the Target and Settings boxes on the left and one Slide Scan converted and sent ("In iPath") -->

### What you should know about privacy

- Removing the label and overview picture helps a lot, but it is **not anonymisation**. The converter does not look at the picture itself. Writing or marks that are part of the tissue image stay in it.
- A **file name** can contain a patient's name or number. iPath stores the file name that you send. You can use neutral names (see below).
- If you switch on the **Preview of the slide**, the label sticker can be visible on your screen (see [Choose how to convert](#choose-how)). Do not take screenshots then.
- Please use only files that contain **no patient data**.

### What changes in the picture

- The converted slide has **no pixel size and no magnification**. iPath shows no scale bar for it.
- The scanner's **colour profile** is not kept. iPath treats the colours as standard sRGB.
- The converter never writes a better quality than the scanner file had, and the result is never bigger than the scanner file.
- The colour is stored at half the resolution of the brightness, as in most web pictures.

## Before you start

You need:

- A Windows PC. It needs the internet for the first start (or a USB stick with the parts, see below).
- A case in iPath, where you may add images. This means: you started the case, or you are a moderator or administrator of its group.
- For sending: **Slide Scan upload** must be switched on for the community or the group (see [Uploading images](user/upload-images.md)). If it is off, the converter can still convert and save files.

## First start: download the converter's parts

The converter uses free programs from other projects. They are not part of the installer. On the first start, the window **Set up the converter** appears. The parts are about **120 MB** together.

| Part | Needed for | Size (about) |
|---|---|---|
| libvips with OpenSlide | .svs, .ndpi, .mrxs and writing the Slide Scan | 20 MB |
| Bio-Formats | .vsi | 54 MB |
| Java runtime | .vsi (Bio-Formats needs it) | 49 MB |

Press **Download and install**. The converter downloads each part from the project's own website, checks it against a fixed checksum, and keeps it on your computer.

- **Only standard scanners (SVS)** downloads only the first part. Then .svs, .ndpi and .mrxs files work, but .vsi files do not. A .vsi row then says "VSI support is not installed yet. Open Setup to download it."
- **Install from a file…** takes the same files from a USB stick, for a computer without internet.
- If the PC already has **Java 17 or newer**, the converter uses it and does not download its own Java.

You do this once. The **Setup** button (the gear) at the top shows the parts later.

> TODO (Kurt): The button says "Only standard scanners (SVS)", but it also gives .ndpi and .mrxs (only .vsi is missing then). The converter team will ask you whether to rename it (for example "Without VSI"). The text above describes what it does today.

## Make the upload link in iPath

The link belongs to **one case**. You make it on the case page.

1. Open the case in iPath.
2. Press **Add images**.
3. Scroll to **Slide Converter**. There are two ways to get the link:
   - Press **Upload with Slide Converter**. In a Windows browser, this may start the converter directly (see [Open the converter from the case page](#open-from-browser)). Otherwise a window shows the **Link for the Slide Converter**. Press the copy button, then **Done**.
   - Or press the small **copy icon** next to it ("Make a link and copy it to the clipboard"). This makes the link and copies it in one step. The page says "Link copied. Paste it into the Slide Converter."
4. Next to them, **Download the Slide Converter** takes you to the download page, if you do not have the program yet.

On a **Windows** PC with the converter (version 0.8.0 or newer), the button **Upload with Slide Converter** can also start the converter for you. See [Open the converter from the case page](#open-from-browser).

![The Slide Converter part of the case page, with the button "Upload with Slide Converter" and, next to it, the small copy icon marked by a red arrow](/img/converter-upload-link.png)

<!-- SCREENSHOT: the "Link for the Slide Converter" window with the link and the copy button -->

Please note:

- **The link is shown only once.** If you lose it, make a new one.
- **The link is like a password.** Anyone who has it can see the title of the case and the name of the group. They can also add Slide Scans to this case until the link ends. Do not paste it into emails, chats or screenshots.
- The link works only for this case and only for Slide Scan uploads. It needs no login.
- A link works for a limited time, usually **24 hours**. The window says "The link works until …". The administrators can change this time.
- A case can have at most 10 active links.

The list under the button shows the active links of the case: when each was made and by whom, when it ends, and when it was last used. Press **Revoke** to stop a link at once. Slide Scans that were already sent stay in the case. Everyone who may add images to the case can revoke its links.

If **Slide Scan upload** is off for the group, the button is greyed out. Ask your administrator.

## Open the converter from the case page (Windows) {#open-from-browser}

From version 0.8.0, the converter can be started from the case page. This works only in a **Windows** browser.

1. Open the case in iPath and press **Add images**.
2. Press **Upload with Slide Converter**.
3. The browser starts the converter with this case. The converter shows the **server**, the **title of the case** and its **group**, and asks **Use this case?** Press the button to confirm.

If you use this server for the first time, the converter asks **Contact this server?** first.

- Such a link **never converts, never selects files and never sends anything by itself**. You still add the files and press **Convert**.
- Only **one converter** runs at a time. If it is already open, a second click brings its window to the front.
- To make this work, the converter writes **one entry in your own part of the Windows registry**, for the link type `ipath-wsi://`. This stays on your PC and is not sent anywhere. The installer writes the entry. The portable version writes it at its first start and tells you once.
- To switch it off, open **Settings** and set **Open links from the browser** to **Off**. This removes the entry. Uninstalling the converter removes it too. If you delete a portable folder by hand, its entry stays until you switch the setting off once.

When does the button start the converter? It does so in a **Windows browser**, with a **current iPath**, if your administrator has not switched this off. The page waits a few seconds for the converter to answer.

If the converter does not answer, the window **Link for the Slide Converter** opens. This happens when the converter is not installed, or when you still have to confirm something. The window explains what to do. It shows the link to paste into the converter and the link to the download page.

In a browser that is not on Windows, or when your administrator has switched this off, the button opens that window at once. The small **copy icon** next to the button copies the link without any window.

## Convert and send

The converter has three main steps. They are marked 1, 2 and 3 in the picture. Each one is explained below.

![The Slide Converter window. Red numbers mark three steps: 1 "Use the link" in the blue bar at the top, 2 "+ Add Slide Scans", 3 "Convert"](/img/converter-window.png)

1. **Use the link** that you copied in iPath (step 1 below).
2. **Add the Slide Scans**, the scanner files (step 2 below).
3. **Convert**. The converter makes the Slide Scans and sends them to the case (step 4 below).

### 1. Give the converter the link

Use one of these ways:

- On Windows, start the converter from the case page (see [Open the converter from the case page](#open-from-browser)). The case then appears by itself.
- Press **Paste case link…** in the **Target** box on the left. If the link is on the clipboard, the converter takes it when you press the button. Otherwise paste it into the field **Upload link** (or press **Paste from clipboard**) and press **Check the link**.
- Or just copy the link. When the converter window comes to the front, a blue bar says "A link to an iPath case is in the clipboard. Use it?" Press **Use the link**.

The converter reads the clipboard only at these two moments. It takes only a text that is an iPath upload link. After it accepts the link, it clears the clipboard (if the clipboard still holds exactly that link).

The case now appears in the **Target** box. The box shows the **title of the case**, its group, and the server. The box that is marked **New Slide Scans** gets the next files.

<!-- SCREENSHOT: the Target box with "This PC" and one case -->

**After every start of the converter, no case is active.** Paste the link again.

You may skip this step. Then the converter only converts and saves files on your PC.

### 2. Add the scanner files

Press **+ Add Slide Scans** (Ctrl+O) and choose the files. Press **Add a folder…** (Ctrl+Shift+O) to add all files of a folder.

- A **.mrxs** or **.vsi** file needs its **folder next to it**. The folder has the same name as the file. For .vsi the name has an underscore before and after. Copy the file and its folder together.
- Names with square brackets `[` `]` do not work.
- Dragging files from the file manager onto the window does **not** work yet. Use the buttons.

### 3. Choose how to convert (optional) {#choose-how}

Open the **Settings** box (press its gear). The defaults are fine for most people. Press **Done** when you have finished.

- **Quality**: **Same as the source** (default) is as good as the scanner file, never better. **Smaller** is a little lower and uploads faster.
- **Picture format**: **Automatic** (default) gives JPEG tiles for a JPEG scanner file, WebP for everything else. **JPEG** is fast to convert. **WebP** makes smaller files, but conversion is several times slower. On a slow internet line, choose WebP.
- **After it is in iPath**: **Keep the file** (default) or **Delete it from this PC**.
- **New versions**: **Tell me at start** (default) or **Do not check**. See [New versions](#new-versions).
- **Result**: **iPath file** (default) or **DICOM files (this PC only)**. See [DICOM files](#dicom).
- **Preview of the slide**: **Off** (default) or **Show a small picture**. See below.
- **Open links from the browser**: **On** or **Off**. See [Open the converter from the case page](#open-from-browser).
- **File names**: **Original names** or **Neutral names** (slide-001, slide-002, and so on). You can also type another name for each Slide Scan in the field **Name of the converted file**. A file name can identify a patient, so please think about this.

**Preview of the slide.** If you choose **Show a small picture**, each .ndpi, .svs and .mrxs row shows a small picture: the **overview picture** of the slide (the "macro" picture). It is not available for .vsi files.

> **Take care:** the overview picture often shows the **label sticker**. Names and barcodes can then be **visible on your screen**. Do not take screenshots of the converter window while the preview is on, and do not share them. The small picture is kept in the computer's memory only. It is never part of the converted Slide Scan.

### 4. Convert

Press **Convert** (the button shows the number of Slide Scans). The converter works through the list one file at a time. Each row shows the step and a progress bar. A large slide can take several minutes.

When a row says **Done**, the Slide Scan is saved:

- by default **next to the original file**,
- or in a folder you chose with **Choose a folder…** in the **Target** box (under **This PC**). **Next to the original** goes back to the default.

Press **Show in folder** to find it. By default the converted file **stays on your computer**, also after it was sent. In **Settings**, **After it is in iPath** lets you choose **Delete it from this PC** instead. Then **Show in folder** is not offered after the file is gone. The converter then removes the converted file once iPath has it.

If a row says **Not converted**, read the message. Common causes are a missing folder (.mrxs, .vsi), too little free space on the disk, or a damaged file. Press **Try again** after you fixed the problem. **Details** shows more text for the iPath team.

### 5. Sending to iPath

If a case box is active, sending starts by itself after each conversion. The row shows: **Waiting to send**, **Checking the file**, **Sending**, **Finishing**, and then **In iPath**.

- The converter sends **one Slide Scan at a time**, in the order you added them.
- It sends the file in pieces. iPath says how big they are (usually 8 MB). Each piece is checked. At the end, iPath checks the whole file again.
- Press **Open in iPath** on a finished row. The case page shows the Slide Scan in its **Images**. If the case page is already open, reload it or press **Done** in **Add images**.

You can also use several cases at once. Paste one link for each case. A box appears for each. To send a converted Slide Scan to another case, drag its grip onto a box, or press **Send to…**.

## DICOM files (optional) {#dicom}

Most people never need this. If you choose **DICOM files (this PC only)** in **Settings**, **Result**, the converter writes a DICOM whole-slide image instead of the iPath file. This is for programs that read DICOM slides, such as viewers and archives.

- The converter writes a **folder** next to the original file (or in the output folder you chose). It has the name of the slide with **-dicom** at the end. In it is **one .dcm file for each zoom level**. The tiles are JPEG.
- The files **stay on your PC**. They are **never sent to iPath**, because iPath does not take DICOM. A row that is set to DICOM has no case.
- It works for **.svs, .ndpi and .mrxs**. It does **not** work for .vsi yet. A scan **without a pixel size** is refused, and the converter says so.
- The **label and overview pictures are not written**. The **patient and study fields are empty**. The slide identifier in the file is neutral (**SLIDE**). If you change the file name of the Slide Scan, that name is written into the file. The hint in Settings says: "The file name is not written into the DICOM file unless you change the name." A file name can identify a patient, so please think about this.
- This is a **first version**. The converter team checked it against the tables of the DICOM standard and opened the files with OpenSlide and wsidicom, using public test slides.

## New versions {#new-versions}

At each start, the converter asks GitHub which converter versions exist. This is one small request. It sends no data about you or your files. GitHub sees your internet address, as with any download.

If a newer version exists, a bar says "Version X is available." You can press:

- **Update and restart**: the converter downloads the new version from its GitHub release and restarts. Open uploads continue. A conversion that is running must finish first. This button appears only for a converter that you installed with the installer or the portable folder.
- **Open the download page**: opens the release page of that version in your browser.
- **Not now**: the converter does not offer this version again.

**Nothing is installed unless you press the button.**

To switch the check off, open **Settings** and set **New versions** to **Do not check**. Versions before 0.7.0 have no update check. For them, download the new version once from the [download section](#download) of this page.

## When an upload breaks off

The converter is made for slow and unstable connections.

- If the connection is lost, the row says **Interrupted**. The converter tries again by itself and **continues with the piece where it stopped**. Press **Try now** to try at once.
- If you close the converter or restart the computer, the open uploads continue from the last piece when you start the converter again.
- An open upload stays in iPath for **48 hours**. After that, it is removed and the file must be sent again.
- **Pause sending** stops sending for one case. **Resume sending** goes on. **Cancel upload** stops one Slide Scan.

If the link has ended, the row says **iPath did not accept this link**. Make a new link on the case page and paste it. The converter continues the same upload when the new link is for the same case and was made by the same person.

More messages and what to do:

| Message | What to do |
|---|---|
| iPath did not accept this link. | The link ran out (usually after 24 hours), was revoked, or your rights on the case changed. Make a new link. |
| Slide upload is not switched on for this community or group. | Ask your administrator. After it is switched on, press **Send again**. |
| This file is over the size limit of iPath. | The file was saved on your PC but not sent. Convert it again with **Smaller**, or ask your administrator to raise the limit. |
| The upload limit is used up. | The storage or daily limit of the person who made the link is reached. Try again tomorrow, remove files in iPath, or ask your administrator. |
| This case cannot take more files. | Remove a file from the case in iPath, or use another case. |
| iPath did not accept the name of this file. | Rename the Slide Scan (it may be too long or have unusual characters) and send it again. |
| iPath has no room for this file right now. | Wait. The converter tries again every minute. If it lasts, tell your administrator. |
| Waiting for a free place. | iPath allows only a few uploads at the same time for you. The upload starts when one is free. |
| iPath is being maintained and takes no new files right now. | Wait. Sending goes on by itself. |
| iPath cannot be reached. | Check your network. The converter tries again by itself. Converting still works. |
| The file changed since it was converted. / The converted file is not there any more. | Convert the Slide Scan again. |
| iPath received a different file than the one sent. | Check the network and the disk, then try again. |
| iPath stored a file that differs from the one sent. | Open the case in iPath and delete that file there. Then send the Slide Scan again if you still need it. |
| iPath did not accept this file as a Slide Scan. | The file was not kept. Press **Details** and send the text to the iPath team. |
| iPath asked to wait. | Too many tries with a wrong link came from your network. The converter tries again by itself. |
| iPath holds too many unfinished uploads for this person. | Finish or cancel some first. Half uploads are removed after 48 hours. |
| The web server in front of iPath refused a piece of the file. | Tell the administrator of this iPath. The file is saved on your PC. |

A row with **Not sent** has a **Send again** button.

## Messages during conversion

| Message | What to do |
|---|---|
| A converter part is missing. | Open **Setup** and download the parts, or install them from a file. |
| The folder that belongs to this .vsi / .mrxs file is missing. | Copy the file together with its folder, then add it again. |
| The file is not there any more. | Check that the drive or share is still connected, then add the file again. |
| This file could not be read as a Slide Scan. | Check that the file is complete and not damaged. If it opens in the scanner's own viewer, tell the iPath team the scanner model. |
| There is not enough free space for this Slide Scan. | Free some space or choose another folder. |
| The computer ran out of memory. | Close other programs. Very large slides need a PC with more memory. |
| The conversion took too long and was stopped. | Try again with only this slide. If it happens again, the file may be damaged. |
| The converted file did not pass the check, so it was thrown away. | Try again. If it fails again, tell the iPath team. |
| The converted file could not be saved. | Check that the folder exists and that you may write to it, then try again. |
| The conversion stopped with an error. | Try again. If it fails again, press **Details** and send the text to the iPath team. |
| This Slide Scan is too big for iPath. | iPath takes slides up to a million pixels on a side and about 250,000 tiles. Ask for a smaller scan area. |

Before it says **Done**, the converter checks the result: the file may hold only the picture tiles and one description of the picture. This check is a guard against accidental metadata. It cannot prove that nothing is hidden inside the picture data.

## Where to get help

Open an issue on the project's GitHub page and write the version number and the exact message. For a question or an idea, use the [GitHub Discussions](https://github.com/brauchlik/iPath/discussions). **Never attach scanner files with patient data, and never paste an upload link.**

### Copy a report for the iPath team

Every error box has a button **Copy report…**. You find it also in the **About** box of the converter. First the converter **shows you the text** in a window. Only when you press **Copy**, the text goes to the clipboard. You can then paste it into an issue or into a mail to support.

The report holds the version of the converter, your system, the state of the downloaded parts and the last lines of the converter's own log. It holds **no file names, no folder names, no links and no addresses**. A Slide Scan appears in it only as a number.

The **About** box also shows the version number (write it in your issue), a link to the **Source code**, and the **Third-party licences**.


> TODO (Kurt): Confirm that "GitHub issues" is the support channel you want the manual to name.

Back to the [user manual](./).
