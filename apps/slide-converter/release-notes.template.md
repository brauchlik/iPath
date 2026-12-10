## iPath Slide Converter {{VERSION}}

Turns whole-slide scanner files (`.svs`, `.ndpi`, `.mrxs`, `.vsi`) on **your own PC** into a `.dzi.zip` (a Deep Zoom pyramid of WebP or JPEG picture tiles in an uncompressed zip; you choose, or Automatic keeps JPEG for a JPEG scanner file) that iPath shows as a slide, and can send the result to an iPath case with the case's upload link.
Built from commit `{{COMMIT}}` (tag `{{TAG}}`). **Test version: the program is still being developed; it is not a medical product.**

### What is new
_(Write the changes since the last release here, in a few lines, before you publish. Delete this line.)_

### Privacy: use only files without patient data
- The converter works on your PC. It reads the scanner file and writes a new file; apart from the engine download at the first start (see below), the sending of a Slide Scan that **you** choose to send to an iPath case (to that case's server only), and the check for a newer version (see below), nothing leaves your PC. On Windows the converter also registers the link type `ipath-wsi://` for your Windows user (one key in your own part of the registry) so that the case page in iPath can open it; such a link only shows you the case and asks, and switching it off in Settings removes the key. The check asks GitHub at each start which converter versions exist (one small request that carries no data about you or your files; GitHub sees your internet address like with any download); switch it off in Settings under *New versions: Do not check*. A new version is only downloaded when you press *Update and restart*.
- It **leaves out the label and overview ("macro") pictures** and **vendor text** (the scanner's own tags and descriptions, which can hold names, dates and ids): only the picture tiles are written, and the converter packs the zip itself, so that nothing else can get in. It then **checks the result** against a list of what may be in the zip: one descriptor with the numbers of the picture, optionally the small `slide.json` with the pixel size, and picture tiles named by level and position, each a plain WebP or baseline JPEG picture without any metadata; no comments, no other files. A result that fails the check is not marked as done. **This check is a guard against accidental metadata, not a proof that nothing is hidden in the picture data** (text inside the compressed picture itself cannot be found without decoding it).
- For an SVS, NDPI or MRXS file the result carries the **pixel size** (micrometres per pixel) and, when the scanner file gives it, the **objective magnification** as plain numbers in one small file (`slide.json`; not yet for a VSI; the converter reads these numbers from the scanner file and writes them in a fixed form, nothing else of the scanner's text goes along; iPath does not show a scale bar yet), and **not the scanner's colour profile** (the colours are treated as standard sRGB).
- It does **not look at the picture itself**: writing or marks that are part of the slide image stay in it. It also does not make a file anonymous in a legal sense. **Use only files that contain no patient data.**
- **DICOM files** (Settings, *Result*) are meant for programs that read DICOM slides: one file for each zoom level in a folder, with the picture tiles as JPEG, the pixel size and the magnification, a standard sRGB colour profile and a neutral slide identifier (the original file name is only written if you change the name). Patient and study fields are empty and no label, overview, barcode, scan date or operator is written. They stay on your PC; the converter does not send them anywhere.
- Logs hold only the stage, the format family, a size class and an error class, never file or folder names.
- The upload link of a case is a secret: do not paste it into an issue, a chat or a screenshot.

### Windows (unsigned installer)
The installer and the program are **not signed yet**, so Windows SmartScreen warns ("Windows protected your PC", "unknown publisher"):
1. Download `iPathSlideConverter-win-Setup.exe` and check it against `SHA256SUMS` (PowerShell: `Get-FileHash .\iPathSlideConverter-win-Setup.exe`).
2. Start it. On the blue SmartScreen window click **More info**, then **Run anyway**.
3. Or take `iPathSlideConverter-win-Portable.zip`: unzip it into a folder of your own and start `iPath Slide Converter.exe` (the same warning appears once).

### Linux
No Linux installer is offered for now (Windows only). Developers can build and run the program from the source (see the README of the converter).

### What the first start downloads
The converter does not carry its engines. On the first start (Windows) the setup screen downloads them from their own projects, checks each file against a fixed SHA-256 and runs each as a **separate program**. Without internet use "Install from a file" with the same files.

| Part | Licence | Source |
|---|---|---|
| libvips (Windows build) | LGPL-2.1-or-later | https://github.com/libvips/libvips |
| OpenSlide (inside the libvips build) | LGPL-2.1 | https://github.com/openslide/openslide |
| fftw (inside the libvips build, unused) | GPL-2.0-or-later | https://www.fftw.org |
| Bio-Formats | GPL-2.0 | https://github.com/ome/bioformats |
| Eclipse Temurin JRE 21 | GPL-2.0 with Classpath Exception | https://adoptium.net |

The exact versions are in the setup screen and in [THIRD-PARTY-NOTICES.md]({{REPO_URL}}/blob/{{TAG}}/THIRD-PARTY-NOTICES.md) (section "Slide converter"); a short list and the licence texts are also inside the program folder (`third-party.txt`, `LICENSE.txt`, the `licenses` folder). The converter itself is MIT licensed, like the rest of this repository.

### Files
| File | What |
|---|---|
| `iPathSlideConverter-win-Setup.exe` | Windows installer |
| `iPathSlideConverter-win-Portable.zip` | Windows, no installation |
| `SHA256SUMS` | checksums of the two files above |

### Help
Questions and errors: [open an issue]({{REPO_URL}}/issues) and say the version, your Windows version and the exact message. **Do not attach scanner files with patient data and never paste an upload link.**
