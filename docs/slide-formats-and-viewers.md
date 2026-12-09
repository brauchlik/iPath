# Whole-slide image formats and web viewers: a survey

Research date: **4 Dec 2026**. Purpose: documentation for the iPath project. Goal behind it: *one way to show every whole-slide image (WSI) in the browser, with nothing for the end user to install; alternatives are welcome.*

How to read this document:

- Numbers in square brackets, like [3], point to the **Sources** list at the end. A claim without a number is either obvious, taken from this repository (section 6), or marked.
- **"not verified"** means I could not confirm it from a primary source. **"search summary"** means I only saw it in a web-search summary of the page, not on the page itself.
- Sections 1 to 5 and 7 are facts. The only judgement is in section 8, **Options for iPath**.
- Method: web search and direct reading of project pages and repositories (licences were read from the repositories or their API). Only generic technical terms were searched. Nothing here comes from private material.

## 0. Short summary

1. There is **no single browser-only way** to read every original scanner file. Formats such as NDPI, MRXS, VSI, CZI, iSyntax and SVSLIDE are proprietary containers, and the only complete open readers (OpenSlide, Bio-Formats) are C and Java programs [1][3].
2. The formats a browser can read **directly** are the ones that are plain tiled TIFF underneath (most SVS, generic pyramidal TIFF, OME-TIFF) when the tiles are JPEG, plus OME-Zarr, DZI/IIIF tiles and DICOM frames. Reading uses HTTP byte ranges and a JavaScript decoder (geotiff.js, Viv, Slim) [8][12][14].
3. OpenSlide has been compiled to WebAssembly by a third party and a demo app opens SVS, NDPI and MIRAX files inside a browser tab; it is small (single-digit stars), uses `SharedArrayBuffer`, and I could not verify it at scale [27].
4. Every solution that gives "one viewer for all" does it by **normalising to one web-native layout**: a DZI/IIIF tile pyramid, a pyramidal TIFF, OME-Zarr or DICOM. The only real question is *where and when* the conversion happens: on the user's PC, on the server at upload, or on the server at each view.
5. Server-side parsing of hostile scanner files is a real risk: OpenSlide had three CVEs in 2026, one an arbitrary memory write from a crafted Ventana BIF file [7].
6. A label picture and a macro picture sit **inside** most scanner files and often show the patient's name or ID. This is why converters strip them, and why converting on the user's PC (architecture A) keeps them from ever reaching the server.
7. DICOM WSI is the standard exchange format and has a mature open viewer (Slim) and several open servers [14][17][19], but it needs a DICOMweb server and a conversion step (wsidicomizer, Apache-2.0) [33].
8. OME-Zarr is attractive for fluorescence and multiplexed data; for brightfield RGB slides its conventions are still thin [35].
9. Licences: the viewers (OpenSeadragon, geotiff.js, Viv, Slim, large_image) are permissive; the readers (OpenSlide, libvips) are LGPL; Bio-Formats is GPL-2.0 with a BSD subset; some DICOM servers and plugins are AGPL. For an MIT project, "call it as a separate program or service" is safe for all of them; "link or bundle it" is safe only for the permissive ones (section 5).
10. Recommendation (section 8): keep architecture A as the default, widen the converter's input list, and treat server-side conversion and DICOM as optional later steps behind a sandbox, not as the base.

## 1. Formats

### 1.1 Overview table

"Open" means a public specification or an open reference implementation. "OS" = OpenSlide, "BF" = Bio-Formats, "vips" = libvips. "Browser" = can a page read the original file directly, without a server that converts it. All OpenSlide statements are from its format list and per-format pages [1]; Bio-Formats statements from its format list and per-format pages [3]; libvips statements from its loader documentation [6]. libvips reads the OpenSlide formats through OpenSlide (`openslideload`), so "vips" equals "OS" for those formats when libvips is built with OpenSlide [6].

| Format | Container | Compression | Tiled? | Openness | OS | BF | Browser direct |
|---|---|---|---|---|---|---|---|
| **Aperio SVS** (.svs) | Single-file TIFF, non-standard metadata in ImageDescription | JPEG, or JPEG 2000 (TIFF compression 33003/33005) | Yes: base and pyramid levels tiled (typically 240x240); thumbnail, label and macro are stripped pages | Vendor document "Digital Slides and Third-Party Data Interchange"; the vendor PDF is linked from OpenSlide; Bio-Formats holds a spec but may not pass it on [1][3] | Yes [1] | Yes [3] | **JPEG: yes** (tiled TIFF read by range). **JPEG 2000: no** unless a JPEG 2000 decoder is added; geotiff.js lists no JPEG 2000 decoder [8] |
| **Hamamatsu NDPI** (.ndpi); NDPIS (.ndpis) | TIFF-like single file with custom tags; VMS/VMU are older multi-file variants | JPEG (VMS, NDPI), NGR uncompressed (VMU) | JPEG with restart markers acting as tiles; large levels may be one big JPEG with width/height set to 0 | Proprietary; understood by reverse engineering | Yes (.vms, .vmu, .ndpi); files over 4 GB since 4.0 [1][2] | Yes (.ndpi, .ndpis, .vms) [3] | Not by a standard TIFF reader. A hosted web viewer says it opens NDPI in the browser; how, and under which licence, is not verified [29] |
| **3DHISTECH MRXS** (.mrxs) | Not a TIFF. An index file, `Slidedat.ini` and several data files in a folder with the same name as the .mrxs | JPEG, PNG or BMP | Yes, many small images; camera tiles overlap | Proprietary, "very complicated" [1] | Yes [1] | **Not in the Bio-Formats format list** [3]; the bioformats2raw converter ships its own `MiraxReader` [34] | No known maintained pure-JS reader. The WebAssembly OpenSlide demo reportedly opens MIRAX (search summary) [27] |
| **Olympus / Evident VSI** (.vsi) | `.vsi` plus a hidden `_name_` folder of `.ets` frame files | Not verified from a primary source (JPEG, JPEG 2000 and raw are commonly cited) | Yes (frames) | Proprietary; Bio-Formats holds specification documents v1.3 and v1.6 but may not distribute them [3] | **No** [1] | Yes (cellSens VSI) [3] | No |
| **Leica SCN** (.scn) | Single-file pyramidal BigTIFF with an XML ImageDescription | JPEG | Yes | Proprietary XML; "official specification" is on Bio-Formats' wish list [3] | Yes, brightfield; fluorescence rejected; inconsistent resolutions refused [1] | Yes [3] | Partly: it is tiled TIFF, but several images share one file and the XML decides the layout, so a plain TIFF reader shows the wrong thing (my inference, not verified) |
| **Leica LIF / LOF** | Binary containers of the confocal and widefield software, not slide scanners | Mostly raw | Not slide pyramids | Specifications exist (LIF v3.2, v2, v1), not distributable [3] | No | Yes [3] | No. These are microscopy files, not routine whole-slide scans |
| **Ventana / Roche BIF** (.bif) | Single-file pyramidal BigTIFF; XMP XML with an `iScan` element; tiles overlap | JPEG (not verified from a primary source) | Yes | Proprietary | Yes; needs libtiff 4 [1] | Yes (Ventana BIF) [3] | No, because overlapping tiles must be re-composed |
| **Philips iSyntax** (.isyntax) | Custom multi-file/wavelet container | Wavelet-based; vendor SDK decodes it | Not a tile grid in the TIFF sense | **Proprietary, closed SDK** with restrictive terms for open tools [40] | **No** [1] | No (not in list) [3] | No. Philips can export DICOM [40] |
| **Philips TIFF export** (.tiff) | Single-file pyramidal TIFF/BigTIFF; ImageDescription XML with DICOM-like keys; label and macro as base64 JPEG in the XML | JPEG (not verified) | Yes; sparse tiles allowed (offset 0) | Export format, documented by OpenSlide's reverse reading | Yes [1] | Not listed separately (Philips TIFF) [3]; may open as plain TIFF (not verified) | Partly: sparse tiles and odd level sizes need care |
| **Zeiss CZI** (.czi) | Binary ZISRAW container of subblocks (overlapping tiles at arbitrary positions) | JPEG XR (common), zstd, raw, rarely JPEG/LZW | Subblocks, not a TIFF grid | Specification described as confidential by one reader's author; an LGPL-3 / commercial C++ library (libCZI) exists [39] | Yes, "some CZI" (4.0.1) [1][2] | Yes [3] | No. JPEG XR has no browser decoder |
| **Sakura SVSLIDE** (.svslide) | SQLite 3 database | JPEG, one greyscale tile per colour channel | Regular grid | Proprietary (reverse-read); stores slide ID, description, creator, diagnosis code fields in tables [1] | Yes [1] | Not in the list [3] | No (a browser could in principle read SQLite through WebAssembly; not verified) |
| **Generic tiled / pyramidal TIFF, BigTIFF** | TIFF 6 or BigTIFF; first page full resolution; smaller tiled pages flagged "reduced resolution" | JPEG, LZW, Deflate (libtiff adds more, e.g. WebP, Zstd) | Yes | **Open** (TIFF 6, BigTIFF) | Yes (`generic-tiff`) [1] | Yes (pyramid TIFF reader in the converter [34]) | **Yes**, by byte range with geotiff.js; BigTIFF support in geotiff.js is "limited" [8] |
| **OME-TIFF** (.ome.tif/.tiff/.btf) | TIFF with OME-XML in the first ImageDescription; pyramid levels as SubIFDs since spec 6.0.0 | Lossless (LZW, zlib, none) or JPEG for 8-bit data in the usual toolchain [12] | Yes for pyramids | **Open** (OME model) [36] | Level 0 only at best (not verified) | Yes, read and write [3] | **Yes**: Viv reads it by range requests [12] |
| **OME-Zarr / OME-NGFF** | A tree of small chunk files (or shards) plus JSON metadata | Zarr codecs (Blosc, zstd, gzip...) | Chunked | **Open** (spec 0.5 uses Zarr v3 with sharding) [35] | No | Writer chain: bioformats2raw [34] | **Yes**: Viv, Vizarr, zarrita.js [12][13][43] |
| **DICOM WSI** (.dcm) | One DICOM instance per pyramid level; frames are tiles; label/overview/thumbnail are extra instances | JPEG, JPEG 2000 (also uncompressed; newer syntaxes exist) | Yes (TILED_FULL or TILED_SPARSE) | **Open standard** (NEMA DICOM; WSI came in with Supplement 145) [32] | Yes (libdicom, JPEG baseline and JPEG 2000) [1] | Yes (DICOM reader, BSD module) [3][4] | **Yes**, through a DICOMweb server (Slim) [14]; files alone are not enough |
| **DZI (Deep Zoom)** (.dzi + `name_files/`) | XML descriptor plus tiles `name_files/{level}/{col}_{row}.{ext}`; level 0 is 1x1, each level doubles | jpg or png in the schema; WebP works with OpenSeadragon and libvips can write it (this project uses it) [6][10][38] | Yes | **Open** (Microsoft schema, widely implemented) [38] | No | No | **Yes**, natively in OpenSeadragon [10] |
| **IIIF Image API** | Not a file format: an HTTP URL scheme `{id}/{region}/{size}/{rotation}/{quality}.{format}` | Server decides (JPEG, PNG, WebP...) | Server decides | **Open** (IIIF Image API 3.0, compliance levels 0 to 2) [37] | n/a | n/a | **Yes**, natively in OpenSeadragon and OpenLayers [10][11] |

Notes on the table:

- Typical file sizes vary with scan area, magnification and compression. Figures from general experience: a 20x to 40x tissue scan is some 100 MB to a few GB; a DZI tile tree of the same slide is the same order of magnitude but needs 10^5 to 10^6 small files (which is why iPath stores it as one stored `.dzi.zip`, section 6). **I found no citable source for typical sizes, so treat them as unverified.**
- JPEG 2000 and JPEG XR are the two compressions a browser cannot decode natively. JPEG 2000 has WebAssembly decoders (section 2.4); I found none for JPEG XR.
- WebP is supported by all current browsers: caniuse lists Chrome 32+, Firefox 65+, Safari 16+, Edge 18+, with about 97 % of global usage [31]. JPEG XL and AVIF are not needed for this purpose.

### 1.2 Which formats carry patient-identifying data

A slide is a physical object with a printed or handwritten label, and scanners photograph it. Identifying data can sit in four places:

| Place | What is there | Where it lives |
|---|---|---|
| **Label picture** | Photo of the slide label: typed ID, name, barcode | Aperio: a stripped TIFF page with NewSubfileType 1 [1]. Philips: base64 JPEG in the XML, sometimes also a TIFF page [1]. MIRAX: image named `ScanDataLayer_SlideBarcode` [1]. Zeiss: `Label` attachment, a nested CZI [1]. DICOM: instance with image flavor `LABEL` [1]. Sakura: label scan row in the database [1] |
| **Macro / overview picture** | Low-resolution photo of the whole slide; may show the label and handwriting | Aperio: NewSubfileType 9 [1]. MIRAX: `ScanDataLayer_SlideThumbnail`. Hamamatsu: macro image. Leica: macro image in the pyramid collection. Zeiss: `SlidePreview`. DICOM: `OVERVIEW` |
| **Text metadata** | Barcode text (OpenSlide exposes `leica.barcode`, `openslide.barcode` for DICOM), slide name, operator, scan date, scanner serial, comments, sometimes patient fields; DICOM carries patient demographics in the header | ImageDescription (Aperio), XML (Leica, Philips, Ventana XMP), `Slidedat.ini` (MIRAX), database tables (Sakura), DICOM attributes [1] |
| **File and folder names** | Often the accession number or patient name | Outside the file; scanners may also write decoded barcode text into names [41] |

Why converters strip them: the label and macro are not needed for diagnosis, they are the most common identifier leak, and removal cannot be undone, so tools work on copies [41]. Open tools exist for Aperio SVS (`svs-deidentifier`, `aperio-svs-deid`) [41]. The NCI de-identification task group says the label image can generally be discarded if the images are tracked by pseudonymised metadata, that a kept barcode must be decoded and checked, and that secondary labels elsewhere on the slide may still appear in the macro image or the tissue image [41]. Text burned into the tissue image, and file names, are not removed by deleting the label.

`wsidicomizer` leaves out the properties flagged "no confidential" by the DICOM basic confidentiality profile, but still writes acquisition date and device serial number by default [33].

### 1.3 Format details that matter for web viewing

**Aperio SVS.** The first image is the full-resolution tiled baseline; the second is a stripped thumbnail; then tiled pyramid levels with the same compression and tile size; optional stripped label and macro at the end [1]. JPEG 2000 variants use compression 33003 (YCbCr, no multiple-component transform, possible 4:2:2 sub-sampling) or 33005 (MCT, decodes to RGB), and the TIFF may not state colour space or sub-sampling correctly, so the codestream must be read [1]. A browser TIFF reader that only knows JPEG (as geotiff.js does out of the box [8]) cannot show these files.

**Hamamatsu NDPI.** JPEG cannot exceed 65 535 pixels per side, so NDPI "stuffs large levels into a single JPEG and sets the overflowed width/height fields to 0"; random access works only through JPEG restart markers listed in a custom TIFF tag, giving odd tile shapes such as 4096x8 [1]. This is not what a generic TIFF tile reader expects.

**MIRAX.** The camera takes overlapping photos; the format stores each as non-overlapping pieces, packs them into a few data files with an index, and builds each coarser level by 2x2 concatenation of images. Overlaps of non-integral width can end up inside a single image at high levels [1]. Rendering needs a library that knows this.

**Philips.** The TIFF export reports level dimensions as tile size times tile count, so edge padding differs per level and the aspect ratios are inconsistent; correct downsamples come from the XML's pixel spacings. Tiles outside a region of interest may be absent and render white [1].

**Zeiss CZI.** Tiles overlap at arbitrary pixel positions, and a slide "may or may not include downsampled levels" [1].

**DICOM.** Each pyramid level is one tiled image; frames are the tiles. A level may be spread over several files (concatenation) and tiles may be absent (sparse) [1][14][32]. Retrieval over DICOMweb (WADO-RS) gives the frame pixel data in its stored encoding, which the client decodes (Slim uses libjpeg-turbo, OpenJPEG and CharLS) [14][32].

**OME-TIFF.** Pyramid levels must not be in the primary IFD chain and must be marked reduced-resolution (NewSubFileType bit 0); full-resolution planes are normal IFDs referenced by the OME-XML; BigTIFF is recommended for large pyramids [36]. The usual open toolchain is `bioformats2raw` (any readable format to OME-Zarr) then `raw2ometiff` (to OME-TIFF), both GPL-2.0 [34].

**OME-Zarr.** Version 0.5 stores `multiscales` metadata in `zarr.json` under `attributes.ome`, uses Zarr v3 and allows sharding (many chunks per object) to avoid millions of tiny files [35]. As of 0.5 there is "no formal specification for mixing RGB image components with conventional optical channels"; a whole-slide RGB image would normally be a channel axis of size 3, which I could not confirm as a convention (search summary) [35].

**DZI.** A descriptor with `TileSize`, `Overlap`, `Format` and `<Size Width Height>`; the example in the OpenSeadragon wiki: with overlap 1 and tile size 254, tile 0_0 is 255x255 and non-edge tiles are 256x256 [10]. A DZI carries **no** label, no macro and no scanner metadata unless someone adds them, which is its privacy advantage.

**IIIF Image API 3.0.** `max` replaces `full` for size; quality is `default`, `color`, `gray` or `bitonal`; compliance levels 0 to 2 are declared in `info.json` [37]. OpenLayers has IIIF and Zoomify tile sources [11]; OpenSeadragon has a combined IIIF tile source for API 1.0 to 2.0 and later versions, plus DZI and Zoomify [10].

## 2. Web viewers and tile services

"No install" means: the end user needs only a browser. Some items below need a server component run by the platform operator. The table says which.

### 2.1 Browser libraries (client side)

| Project | What it does | Reads which source | Server needed | Licence | Maintenance (repo activity seen 4 Dec 2026) |
|---|---|---|---|---|---|
| **OpenSeadragon** | Pan/zoom viewer for tiled images, pure JavaScript | DZI, IIIF, Zoomify, legacy pyramids, custom tile sources, TIFF through the plugin below [10] | Only static tiles or any tile server | BSD-3-Clause (repo licence, npm package 6.1.1) [10] | Active (push on 3 Dec) |
| **geotiff.js** | Reads TIFF/BigTIFF in the browser by HTTP range; tiled images, automatic overview selection, worker pool | Decoders: Packbits, LZW, Deflate, JPEG, LERC, and image formats the browser decodes (such as WebP); no JPEG 2000 listed; BigTIFF "limited" [8] | A server that honours `Range` | MIT [8] | Active |
| **geotiff-tilesource** | OpenSeadragon tile source on top of geotiff.js: "local and remote TIFF files viewed without an image server" [9] | Tiled pyramidal TIFF with the codecs above | A server that honours `Range`; some dev servers do not [9] | MIT (repo licence file; npm metadata shows no licence field) [9] | Version 2.3.2, active |
| **OpenLayers** | Map library used by several WSI viewers | IIIF, Zoomify, GeoTIFF/COG pyramids, PMTiles with range requests, custom loaders [11] | Depends on source | BSD-2-Clause [11] | Active |
| **Leaflet** | Map library with simple tile layers | Any tile URL pattern; no TIFF, no DICOM | Tiles | BSD-2-Clause | Active; I found no maintained WSI viewer built on it (not verified) |
| **Viv** | WebGL (deck.gl) library for multichannel imaging | OME-TIFF with pyramids, OME-Zarr; JPEG-compressed 8-bit TIFF is supported; JPEG 2000 above 8 bit "planned" [12] | Range requests, CORS | MIT [12] | Last push 21 Oct 2026 |
| **Avivator** | Stand-alone viewer app built on Viv; client-side only; small local OME-TIFFs can be dropped in | Bio-Formats-compatible OME-Zarr and OME-TIFF, over HTTP or local; treats 3-channel uint8 as RGB (H&E) [12] | None for local files; range-capable storage for remote | MIT (same repository) [12] | Same as Viv |
| **Vizarr** | Minimal Zarr viewer on Viv | OME-Zarr [13] | Static hosting | MIT [13] | Last push 22 Jun 2026 |
| **dicom-microscopy-viewer** | Library: tiles from DICOMweb, rendered by OpenLayers; needs a DICOMweb client and per-image metadata [15] | DICOM VL Whole Slide Microscopy | A DICOMweb server | MIT [15] | Active |
| **Slim** | Full single-page app on the library above: view, annotate, store annotations as DICOM SR; "runs fully client-side, with no custom server components" [14] | DICOM WSI via QIDO-RS, WADO-RS (view), STOW-RS (annotations) [14] | Any DICOMweb server (Google Cloud Healthcare API, dcm4chee-arc-light, Orthanc with DICOMweb plugin are named by the project) [14] | Apache-2.0 [14] | Active (push on 4 Dec) |
| **OHIF** | General medical image viewer; has a microscopy extension and mode (`@ohif/extension-dicom-microscopy`, `@ohif/mode-microscopy`) built on dicom-microscopy-viewer [16] | DICOM WSI | DICOMweb server | MIT [16] | Active |
| **Cornerstone3D** | Radiology-oriented rendering libraries (not a WSI viewer; listed only because OHIF builds on it) | DICOM | DICOMweb | MIT | Active |

### 2.2 Server-side tile services and platforms

| Project | Role | Reads which originals | Output | Licence (as read) | Notes |
|---|---|---|---|---|---|
| **large_image** (Girder/Kitware) | Python library: tile sources per format, chosen by trying each reader | Sources: openslide, pil, bioformats, gdal, mapnik, vips, tiff, tifffile, deepzoom, dicom, ometiff, openjpeg, zarr, nd2, multi [20] | Tiles, regions, thumbnails | Apache-2.0 [20] | Server-side tile generation for **many formats** through OpenSlide, libvips, GDAL and Bio-Formats. Maps SVS to tiff/tifffile/bioformats; CZI, LIF to bioformats [20] |
| **Digital Slide Archive / HistomicsUI** | Girder-based archive with a browser viewer, annotation and analysis; HistomicsUI is the viewer plugin | Everything large_image reads | Browser UI | Apache-2.0 [21] | A full platform (database, users, jobs), not only a viewer |
| **Cantaloupe** | Java IIIF image server | JPEG 2000 (Kakadu native, OpenJPEG, Grok), TIFF including pyramidal (Java2D/JAI); not the proprietary scanner formats; recommends pyramidal tiled TIFF for deep zoom [22] | IIIF Image API | "University of Illinois/NCSA Open Source License" (GitHub shows no SPDX id) [22] | Latest release seen: v5.0.8 (28 Oct 2026). The bundled Kakadu library is "only licensed for non-profit use" [22]. Not an OpenSlide front end |
| **IIPImage server (iipsrv)** | C++ FastCGI image server | TIFF (tiled pyramid, through libtiff), JPEG 2000 (OpenJPEG or Kakadu), JPEG since 1.3; OME-TIFF and partial SVS since 1.2; **cannot read SVS with JPEG 2000 or other non-standard TIFF features** [23] | IIP, IIIF 1-3, Zoomify, DeepZoom; outputs JPEG, PNG, WebP, AVIF [23] | GPL-3.0 [23] | Used by caMicroscope through its own fork (the fork exists in the project's organisation; how it is wired in is not verified) [26] |
| **OMERO + OMERO.web + iviewer** | Research image database with a Django web client and a JavaScript viewer app | Bio-Formats readers (import), then its own pixel store; large images need a pyramid | Browser UI (iviewer, OpenLayers-based; not verified) | Server GPL-2.0; OMERO.web README says AGPL while its `setup.py` says GPLv2+ (**inconsistent, not verified**); iviewer AGPL-3.0 [24] | Heavy: Java server, PostgreSQL, importer. Widely used in research imaging (no number verified) |
| **Cytomine** | Collaborative annotation platform for large images | Not verified in detail | Browser UI | Apache-2.0 [25] | After the company's bankruptcy in mid-2024 the University of Liege continues it as a single open-source release; older repositories are archived [25] |
| **caMicroscope** | Web viewer for pathology with annotation and ML plug-ins | Through an image-server backend (not verified in detail) | Browser UI | BSD-3-Clause; the backend "Caracal" is GPL-3.0 [26] | Last push 19 Aug 2026 |
| **Orthanc + WSI plugin** | Light DICOM server; the plugin shows whole-slide DICOM series in an OpenLayers viewer with annotations (since 4.0), and ships a "DICOM-izer" tool (converts WSI to DICOM, Supplement 145) and a tool to turn a DICOM series back into a pyramidal TIFF [17] | DICOM; converter reads the common formats (via OpenSlide/Python; details not verified) | Browser viewer | WSI plugin AGPL; Orthanc core GPL-3; the DICOMweb plugin AGPL [17][18] | The same server then also feeds Slim over DICOMweb |
| **dcm4chee-arc-light** | Java DICOM archive with DICOMweb | DICOM | DICOMweb | MPL-1.1 (README) [19] | Used by the Slim project in its Docker Compose stack [14] |
| **Google Cloud Healthcare API** | Hosted DICOMweb store | DICOM | DICOMweb | Commercial service | Named by Slim as a back end [14]. Cloud service: not for private pathology data without a legal basis |

### 2.3 What exists in WebAssembly or pure JavaScript

| Item | What it does | Status |
|---|---|---|
| **OpenSlide WebAssembly** (`@conflux-xyz/openslide-wasm`, MIT wrapper around compiled OpenSlide) | Opens a slide from a local `File` or from a URL with range requests, reads regions; wrapper calls `open`, `getLevelDimensions`, `readRegion`, `getBestLevelForDownsample` [27] | Version 2.3.0 on npm; the npm page says only SVS loading is supported while the GitHub README says any OpenSlide format: the sources conflict. Needs `SharedArrayBuffer`, so the page must be cross-origin isolated (`Cross-Origin-Opener-Policy: same-origin`, `Cross-Origin-Embedder-Policy: require-corp`); remote files need CORS and range support [27]. About 7 stars on GitHub |
| **Slidecraft** | Browser app on that package: SVS, NDPI or MIRAX dropped on the page, no upload, worker pool, lazy `File.slice` reads [27] (search summary) | Demo, not verified at scale |
| **@computationalpathologygroup/openslide-js** | Another OpenSlide-in-WebAssembly package, LGPL-2.1-only, version 1.0.0-beta.4, keyword deep-zoom [27] (search summary) | Beta |
| **ImageBox3** | Client-side "tile server": geotiff.js plus service workers, IIIF 3 style tile requests, range requests against remote storage [28] | Research prototype from a US research group; for tiled TIFF only (not NDPI or MRXS) |
| **Find Nuclei** (hosted viewer) | States that it opens Hamamatsu NDPI in the browser, including files over 4 GB, reads only the viewed part, and never uploads the file; shows the label if the file has one [29] | A product page; code, licence and algorithm **not verified** |
| **JPEG 2000 in the browser** | `@cornerstonejs/codec-openjpeg` (OpenJPEG built to WebAssembly, decoder and encoder, recently published) and several smaller packages [30] (search summary) | Available; not yet wired into geotiff.js by any project I verified, although geotiff.js has a documented custom-decoder hook [8] |
| **WebP** | Native in all current browsers [31]; no decoder needed | Done |
| **JPEG (baseline)** | Native | Done |
| **JPEG XR (CZI), JPEG-LS** | Browser decoders for JPEG-LS exist in the DICOM viewer (CharLS) [32]; none found for JPEG XR | Gap |
| **itk-wasm** | Task named WebAssembly image-processing toolkit; the only itk-wasm package I saw is for HTJ2K [30] (search summary) | General WSI reading: not verified |
| **NDPI / MRXS readers in pure JS** | None I could verify as open source | Gap |

### 2.4 How far browser-only reading of proprietary formats goes

- **Works today:** tiled TIFF with JPEG tiles (SVS with JPEG, generic pyramidal TIFF, OME-TIFF), by byte range, with geotiff.js [8][9][12]. Cost: one HTTP request per tile or per few tiles, no server code.
- **Works in principle with extra effort:** SVS with JPEG 2000 (add a WebAssembly decoder to geotiff.js [8][30]); NDPI (restart-marker random access can be done in JavaScript; one product claims it [29]); anything OpenSlide reads, by running OpenSlide compiled to WebAssembly in a worker [27].
- **Does not work:** CZI with JPEG XR (no decoder), iSyntax (closed SDK [40]), VSI (no open pure-JS reader found), and anything in a multi-file folder (MRXS, VSI) when the user drops only one file, because the page cannot read sibling files unless the user picks the whole folder (a browser limitation; Find Nuclei notes that opening a folder works in Chrome and Edge but not Firefox or Safari [29]).
- **Scale limits:** the WebAssembly route holds a 32-bit memory space per instance and uses `SharedArrayBuffer` (isolation headers). A first view of an NDPI or MRXS file triggers many small reads, so a local disk is fine and a remote slow disk is not. These are my engineering observations, not measurements.

### 2.5 Commercial viewers (only a list; no feature claims)

Platforms with a browser viewer that accept several scanner formats, named in a platform comparison and a neuropathology review: **Proscia Concentriq** (lists DICOM, SVS, SCN, TIFF, BIF input), **PathPresenter** (cloud/hybrid, web-based), **Sectra** (enterprise imaging with pathology, DICOM), **Indica Labs HALO**, **Aiforia** (author of the comparison) [42]. Scanner vendors also ship their own viewers or archives (not verified here). These are products with licence fees or service contracts; none can be embedded in an MIT project.

## 3. Architectures for "one viewer for all formats"

Common facts first. A browser draws tiles of about 256 to 1024 px (JPEG, WebP, PNG; sometimes raw pixels from a decoder). To show any slide, something must produce such tiles. The choices differ in **who** reads the original, **when**, and **what gets stored**.

### A. Convert on the user's PC to a web-native pyramid, then upload

What iPath does today (section 6): a desktop converter (libvips/OpenSlide, Bio-Formats) writes a stored `.dzi.zip` with WebP tiles; the viewer reads tiles by byte range from the zip. Pyramidal TIFF with JPEG tiles is read by byte range too.

- **Pros:** no parsing of hostile scanner files on the server; label, macro and scanner metadata are never uploaded (the converter removes them by construction); viewing needs only static byte-range reads, so the server is cheap (no CPU per view); the PC does the work, and the user sees what the other side will see (can preview); no GPL code is ever on the server.
- **Cons:** the user must install and run a converter once per computer, which contradicts "nothing to install" for the **uploader** (not for the reader); the converter needs a first-run download of engines (pinned sizes in `engines.json`: libvips about 20 MB; Bio-Formats about 54 MB and a Java runtime about 49 MB, the last two only for VSI); each format needs engine support; conversion is lossy (re-encoding to WebP; section 6 notes the tool never writes better than the source) and slow for large slides; originals are not kept unless the user keeps them; the output carries no colour profile (sRGB is assumed); the pixel size and the objective magnification travel as plain numbers in one small `slide.json` (SVS, NDPI and MRXS; a VSI not yet; README).
- **Effort:** already built; adding formats is mostly "OpenSlide knows it" (SCN, BIF, SVSLIDE, Philips TIFF, CZI) plus tests.
- **Security:** best of the options: untrusted parsing happens on the user's own machine, on the user's own files. The server parses only a zip directory and a descriptor, bounded (section 6).
- **Who uses it in practice:** many research sites convert to a pyramidal TIFF or DZI before upload; cultural-heritage portals pre-generate tile pyramids. (General practice; no number verified.)
- **Maintainable by a small project:** yes. The converter wraps existing engines and downloads them at run time.

### B. Server-side tile service reading the originals on demand

large_image/OpenSlide/libvips/Cantaloupe/IIPImage [20][22][23]. The browser asks for tile `z/x/y`; the server opens the original, decodes the needed region, re-encodes to JPEG or WebP, caches it.

- **Pros:** the strongest "nothing to install": the user drags in an SVS, NDPI or MRXS file and it works; one viewer; originals are kept; pixel sizes, magnification and colour profiles can be shown; large_image covers many formats at once (openslide, bioformats, gdal, vips, tiff, dicom, zarr...) [20].
- **Cons:** needs **CPU and RAM per viewer** (decoding a region of a JPEG-in-NDPI slide or a MIRAX slide is not cheap; OpenSlide caches decoded tiles in RAM); latency of the first view is higher than static tiles; you need a tile cache (disk or Redis-style) and eviction; storage holds full originals (often 0.5 to several GB each) **including label and macro**, so the privacy problem (section 1.2) moves to the server and the server's backup; the same file-reading engines are linked into a long-running server process; operators of consortia (e.g. Digital Slide Archive) accept this because they run a platform with accounts and jobs [21].
- **Licences:** large_image Apache-2.0; OpenSlide and libvips LGPL; Bio-Formats GPL (called as Java library, it forces the calling process to be GPL, so use it only as a separate service or skip it); Cantaloupe NCSA; IIPImage GPL-3 (separate service) [20][22][23].
- **Security:** parses hostile files in native code on the server. OpenSlide 4.0.1 fixed an arbitrary memory write with a crafted Ventana BIF file (CVE-2026-48977) and an uninitialised-memory leak (CVE-2026-54604); a heap out-of-bounds read in MIRAX tile positions (CVE-2026-111130) affects OpenSlide through 4.0.1 with no fixed version seen [7]. Mitigation is container isolation: a worker with no network, a read-only file system, no secrets, CPU/RAM/time limits, a seccomp profile, and a separate process for each file. All of it is work for the operator.
- **Effort:** large for a small team: a tile endpoint with auth, caching, job limits, container hardening, monitoring, and per-format bug fixing. Using large_image as a sidecar is easier than writing it, but adds a Python service with GDAL and Java (Bio-Formats) dependencies.
- **Who uses it in practice:** Digital Slide Archive/HistomicsUI (large_image) [21]; OMERO [24]; caMicroscope (IIPImage fork) [26]; IIIF servers in libraries [22][37].
- **Maintainable by a small project:** only as a thin proxy to a ready-made service; maintaining format support yourself is not realistic.

### C. Convert on the server after upload (batch, queue)

The user uploads the original once; a worker converts to a DZI or pyramidal TIFF (with libvips/OpenSlide or Bio-Formats), strips label and macro, then deletes the original or keeps it in a quarantine.

- **Pros:** the uploader needs nothing but a browser; one conversion per slide (views are as cheap as in A); the server controls quality and tile size; the same worker can create thumbnails and a hash.
- **Cons:** the original, with label and macro, **arrives on the server** before conversion, so the platform must treat it as identifying data (storage, backups, access, retention); a multi-GB upload per slide through a browser (chunked, resumable upload exists in iPath); a queue, retry, progress and failure handling; conversion CPU on the server; the same hostile-file risk as B but run offline, which makes sandboxing easier (one worker per job, no network); Bio-Formats GPL means running Java as a separate process.
- **Effort:** medium: a worker container, a job table, status in the UI, failure messages, cleanup. The conversion command lines already exist in the converter's design (vips `dzsave`; Bio-Formats then vips for VSI).
- **Security:** better than B (no request-time parsing, strong sandbox possible) but still parses untrusted files; label handling has to be proven (the converter has an output check step for this).
- **Who uses it in practice:** research archives that convert at ingest; the Orthanc DICOM-izer is of this type (WSI to DICOM) [17].
- **Maintainable by a small project:** yes, if it reuses the converter engines and one sandboxed container.

### D. DICOM WSI as the exchange format, DICOMweb viewers

Convert to DICOM WSI (wsidicomizer, Orthanc DICOM-izer, vendor export), store in a DICOMweb server, view with Slim or OHIF [14][16][17][33].

- **Pros:** an international standard with a strong ecosystem: Slim (Apache-2.0), dicom-microscopy-viewer (MIT), OHIF, dcm4chee, Orthanc, Google Cloud Healthcare API [14][15][16][19]; OpenSlide reads DICOM [1]; several scanner vendors export it [40]; `wsidicomizer` copies JPEG tiles **losslessly** for SVS, NDPI, Philips TIFF and VSI and re-encodes others [33]; the label and overview have defined image flavors; metadata (specimen, stain, anatomy) have standard places.
- **Cons:** needs a DICOMweb server (another service with a database and its own authentication, usually CORS and token plumbing); a conversion step is still needed for non-DICOM input; patient demographics live **in the DICOM header**, so de-identification is a DICOM task, not "drop the label"; viewing needs multipart/related responses and client-side decoding (JPEG 2000, JPEG-LS); some servers cannot serve WSI efficiently (a cloud DICOM service says other formats need conversion [32] (search summary)); wsidicomizer needs Python 3.12 or newer and, for some formats, the OpenSlide or Bio-Formats extras [33].
- **Effort:** large if iPath has to host it; small if iPath only **exports** DICOM or links to an external DICOMweb server.
- **Security:** DICOM parsers are also native code in some servers (dcm4chee is Java; Orthanc is C++); the converter runs on the PC or in a worker.
- **Who uses it in practice:** the NCI Imaging Data Commons uses Slim [14]; vendors and archives that follow the DICOM WSI connectathons [32]. How widespread DICOM WSI is in daily clinical use is not verified here.
- **Maintainable by a small project:** as an **export or import format**, yes (a Python tool and a viewer already exist); as the primary store with its own server, no.

### E. Cloud-native OME-Zarr with browser readers

Store each slide as an OME-Zarr tree on static or object storage; readers (Viv, Vizarr, zarrita.js) fetch chunks over HTTP [12][13][43].

- **Pros:** completely static hosting, no tile server, no decoding service; an open format with strong momentum in microscopy; sharding in Zarr v3 avoids millions of tiny files [35]; works well for multichannel fluorescence (Viv's main use) [12].
- **Cons:** brightfield RGB whole-slide conventions are not formalised (see 1.3); JPEG-compressed 8-bit RGB is not the typical Zarr codec set, so slides get large unless lossy codecs are used (not verified for current codecs); conversion needs Bio-Formats (GPL) through bioformats2raw [34]; for object storage the number of chunk files is a problem without sharding; label/metadata handling still depends on the converter; viewers for pathology annotation workflows are fewer than for DICOM or DZI.
- **Effort:** medium to large (new viewer path, new store layout, conversion tool, tests).
- **Security:** static files only at view time; conversion as in A or C.
- **Who uses it in practice:** research imaging and spatial-biology groups (Vitessce, Viv, Vizarr) [12][13]; not verified for routine pathology.
- **Maintainable by a small project:** only for niche data (fluorescence or multiplex), not as the main WSI path.

### F. Browser-only reading of the original

The browser reads the scanner file itself by byte range and decodes it.

- **What works:** tiled TIFF/SVS with JPEG tiles, OME-TIFF, generic pyramidal TIFF, BigTIFF (limited), directly from storage: geotiff.js, geotiff-tilesource, Viv [8][9][12]. iPath already does this for TIFF and SVS (section 6).
- **What partly works:** anything OpenSlide reads, by OpenSlide compiled to WebAssembly in the browser (demo-level) [27]; NDPI in a hosted product [29].
- **What does not work:** CZI with JPEG XR; iSyntax; multi-file folders when only one file is chosen; SVS with JPEG 2000 without an extra decoder; files whose layout needs re-composition (Ventana overlaps, MIRAX overlaps) unless the whole OpenSlide logic runs in the page [1][8][27].
- **Pros:** no conversion, no upload of derived data, no server CPU; with a local file, nothing leaves the PC; the uploader's browser could do the work.
- **Cons:** the viewer then carries the format zoo as JavaScript/WebAssembly; the original (with label) is stored on the server; memory and CPU on every viewer's device; WebAssembly OpenSlide needs `SharedArrayBuffer` headers that influence the whole web app (cross-origin isolation can block embedding third-party content); no mature, widely used implementation I could verify.
- **Effort:** low for tiled JPEG TIFF (done); high and risky for the rest.
- **Security:** the parsing runs in the viewer's browser sandbox, which is the safest place for hostile data apart from not parsing at all, but a bug there still affects every reader of the case.
- **Who uses it in practice:** research and prototype tools (ImageBox3, the OpenSlide WASM demo, one hosted product) [27][28][29]; not verified for production clinical platforms.
- **Maintainable by a small project:** for tiled TIFF yes; for the proprietary formats no, unless the WebAssembly OpenSlide package matures.

### Summary comparison

| | A: convert on PC | B: server tile service | C: server batch convert | D: DICOM + DICOMweb | E: OME-Zarr | F: browser-only |
|---|---|---|---|---|---|---|
| Uploader installs something | Yes (converter) | No | No | Yes or a server tool | Yes or server tool | No |
| Reader installs something | No | No | No | No | No | No |
| Original with label stored on server | No | **Yes** | **Yes, at least for a while** | Depends | No (converted) | **Yes** |
| Parses untrusted files on server | Only zip directory | **Yes, per request** | **Yes, in a worker** | In the DICOM server | No at view time | No |
| CPU per view | None | **High** | None | Low (client decode) | None | Client |
| Formats covered | OpenSlide + VSI | Very wide (large_image) | Same as converter | Whatever converts to DICOM | Whatever Bio-Formats reads | Tiled JPEG TIFF only |
| New services to run | None | Tile service + cache | Worker + queue | DICOMweb server | Static store | None |
| Small-project maintainable | Yes | Only as a thin proxy | Yes, with a sandbox | As export only | Niche only | Tiled TIFF only |

## 4. Reading libraries and converters (facts used above)

| Tool | Role | Reads / writes | Licence |
|---|---|---|---|
| **OpenSlide** 4.0.x | C library; formats: Aperio, ARGOS, DICOM, Hamamatsu (VMS, VMU, NDPI), Huron, Leica SCN, MIRAX, Philips TIFF, Sakura, Trestle, Ventana, Zeiss CZI, generic tiled TIFF; "support is not endorsed by vendors and may be incomplete" [1][2] | Read only; Python and Java bindings | LGPL-2.1 [2] |
| **libdicom** | C library used by OpenSlide for DICOM | Read | MIT (GitHub licence field) |
| **libvips** 8.x | Image library; `openslideload` (all OpenSlide formats), `tiffload` (tiled, pyramidal, SUBIFD), `dzsave` (writes DZI as a directory or a `.zip`, JPEG by default, other suffixes possible) [6] | Read and write | LGPL-2.1-or-later [6] |
| **Bio-Formats** 8.5.0 | Java library; readers for SVS, NDPI, VMS, cellSens VSI, Leica SCN/LIF/LOF/XLEF, Ventana BIF, Zeiss CZI, DICOM, OME-TIFF and 150 more; writes OME-TIFF [3] | Read; write OME-TIFF | GPL-2.0, with a BSD-licensed subset; per-format "BSD-licensed" flags on each format page [3][5] |
| **bioformats2raw / raw2ometiff** | Convert any Bio-Formats input (and MRXS, through its own reader) to OME-Zarr, and OME-Zarr to OME-TIFF [34] | | GPL-2.0 each |
| **wsidicomizer / wsidicom / opentile** | Python: SVS, NDPI, Philips TIFF, VSI lossless; CZI, MRXS, Trestle, Ventana lossy; Leica SCN, Sakura, VMS through OpenSlide; iSyntax through an extra [33] | Write DICOM WSI | Apache-2.0 (wsidicomizer and wsidicom, GitHub licence field) |
| **Orthanc DICOM-izer** | Command-line conversion to DICOM WSI (Supplement 145) [17] | | AGPL (the WSI project) |
| **isyntax2raw** | Convert iSyntax to open formats; **OpenPhi** wraps the Philips SDK in an OpenSlide-like Python API [40] | | OpenPhi: MIT; SDK: closed |
| **libCZI** | C++ reader/writer for CZI | Read, write | LGPL-3 or commercial [39] |
| **tifffile** (Python) | TIFF, BigTIFF, OME-TIFF, pyramids; used by large_image | | (licence not fetched) |

## 5. Licences and what they mean for an MIT project

Licences were read from each repository (GitHub licence field or the licence file) on 4 Dec 2026, unless another source is named. This is a developer's reading, not legal advice (the same caveat as in `THIRD-PARTY-NOTICES.md`).

### 5.1 The table

| Component | Licence | Source |
|---|---|---|
| OpenSeadragon 6.1.1 | BSD-3-Clause | [10] |
| geotiff.js | MIT | [8] |
| geotiff-tilesource 2.3.2 | MIT | [9] |
| OpenLayers | BSD-2-Clause | [11] |
| Leaflet | BSD-2-Clause | GitHub licence field |
| Viv, Vizarr | MIT | [12][13] |
| zarrita.js | MIT | [43] |
| Slim | Apache-2.0 | [14] |
| dicom-microscopy-viewer | MIT | [15] |
| OHIF Viewers, Cornerstone3D | MIT | [16] |
| large_image, Girder, Digital Slide Archive, HistomicsUI | Apache-2.0 | [20][21] |
| Cantaloupe | University of Illinois/NCSA Open Source License (a permissive, BSD-style licence; GitHub reports "no assertion") | [22] |
| IIPImage server (iipsrv) | GPL-3.0 | [23] |
| OpenSlide | LGPL-2.1 | [2] |
| libvips | LGPL-2.1-or-later | [6] |
| libdicom | MIT | GitHub licence field |
| Bio-Formats | GPL-2.0; the BSD-2 licence applies to the reader/writer components marked "BSD-licensed" in its format table | [3][5] |
| bioformats2raw, raw2ometiff | GPL-2.0 | [34] |
| wsidicomizer, wsidicom | Apache-2.0 | [33] |
| libCZI | LGPL-3 or commercial (the older repository was GPL-3) | [39] |
| OpenSlide WebAssembly wrapper (conflux-xyz) | MIT wrapper, but it **contains compiled OpenSlide and its dependencies** (LGPL-2.1 and others) | [27] |
| Orthanc core | GPL-3 (search summary) | [18] |
| Orthanc DICOMweb plugin, WSI plugin | AGPL-3.0 | [17][18] |
| dcm4chee-arc-light | MPL-1.1 | [19] |
| OMERO.iviewer | AGPL-3.0 | [24] |
| OMERO server / OMERO.web | GPL-2.0 / AGPL or GPL-2+ (**the project's own files disagree; not verified**) | [24][5] |
| Cytomine | Apache-2.0 | [25] |
| caMicroscope / Caracal | BSD-3-Clause / GPL-3.0 | [26] |
| OME-TIFF model schema files | CC BY 4.0 (attribution) | [5] |

### 5.2 What the licence classes mean for iPath (MIT)

- **Permissive (MIT, BSD, Apache-2.0, NCSA).** May be bundled and redistributed with iPath. Keep the copyright notice and licence text, which iPath does in `THIRD-PARTY-NOTICES.md`. Apache-2.0 adds a patent grant and asks that a `NOTICE` file travels along. Already in iPath: OpenSeadragon, geotiff-tilesource with geotiff.js.
- **LGPL (OpenSlide, libvips, libCZI).** Calling the program as a **separate process** (command line, as the converter does) puts no condition on iPath's own code. Linking it as a library is allowed, but when iPath ships the binary it must ship the licence text, make the library's source available and let the user replace the library (dynamic linking or a replaceable module). Statically embedding it, or compiling it into the web bundle as WebAssembly, is the riskiest variant for an MIT project and needs care. Modifying the library makes the modified library LGPL.
- **GPL (Bio-Formats, bioformats2raw, IIPImage, Java runtime with classpath exception).** Linking or bundling in one program makes the combined program GPL. Running the GPL program as a separate process and talking to it by command line and files is the usual arm's-length use; the GPL part must still be offered with its source when it is redistributed. The converter follows this: it downloads these parts from their own projects at first start and starts them as separate programs; they are **not** in the installer or this repository [`THIRD-PARTY-NOTICES.md`]. The Bio-Formats BSD subset (for example its DICOM reader) is usable in non-GPL software, other readers need the GPL or a commercial licence from the OME licensing partner [5]. In the Bio-Formats source tree the SVS, NDPI, cellSens VSI, Leica SCN/LIF/LOF, Ventana BIF and Zeiss CZI readers are in the GPL module and the DICOM reader in the BSD module [4] (the OME-TIFF reader's module was not checked).
- **AGPL (Orthanc plugins, OMERO.iviewer).** Like GPL, plus: if someone **modifies** the program and lets users use it over a network, they must offer those users the modified source. Running an unmodified AGPL service next to iPath and calling it over HTTP puts no condition on iPath's code. Embedding it into iPath, or modifying it, does. A third-party review says Orthanc's FAQ treats unmodified use, including with an AGPL plugin, as acceptable for internal and cloud use and words it as a request; **I did not read the FAQ myself** [18] (search summary).
- **MPL-1.1 (dcm4chee).** File-level copyleft: changes to MPL files must be published; a separate service called over DICOMweb creates no obligation for iPath.
- **Commercial/restricted pieces.** Cantaloupe's bundled Kakadu is licensed for non-profit use only [22]. Zeiss' libCZI has a commercial licence for users who cannot accept LGPL [39]. The Philips iSyntax SDK is closed, with terms that clash with open-source tools [40].

### 5.3 What stays "downloaded at first run" in the iPath converter

From `THIRD-PARTY-NOTICES.md` and `engines.json` in this repository (facts, not new research):

| Part | Version | Licence | Needed for |
|---|---|---|---|
| libvips (Windows build "vips-dev-x64-all") with OpenSlide 4.0.1 inside | 8.19.0 | LGPL-2.1-or-later; the bundle also contains GPL-2.0 fftw (not used) and other libraries that were **not all checked** | SVS, NDPI, MRXS, and the tile writing step for VSI |
| Bio-Formats `bioformats_package.jar` | 8.5.0 | GPL-2.0 | VSI |
| Eclipse Temurin JRE | 21.0.13.1+2 | GPL-2.0 with Classpath Exception | VSI (runs Bio-Formats) |

Each file is checked against a pinned SHA-256; the converter runs them as separate programs; "Install from a file" takes the same files from a USB stick; on Linux it uses `vips`, `vipsheader` and `java` from the PATH and downloads only Bio-Formats. None is linked into the converter or the iPath server image.

## 6. What iPath does today

All statements here come from this repository (`docs/api-for-ui.md`, `src/iPath.Infrastructure/Files/DziZip.cs`, `src/iPath.Infrastructure/Files/TiffPyramid.cs`, `src/iPath.Infrastructure/Files/MagickWsiThumbnail.cs`, `apps/slide-converter/README.md`, the slide converter plan (project archive), `ui/src/components/SlideViewer.vue`, `ui/package.json`). They describe the state of the repository on 4 Dec 2026.

**Classification of uploads** (by content, never by file name or browser type; see [api-for-ui.md](api-for-ui.md), "Uploads (F1)"):

| Upload | Kind | Stored as |
|---|---|---|
| A known image by its first bytes (JPEG, PNG, GIF, BMP, TIFF, WebP) | `Image` | its own type |
| A TIFF or BigTIFF **with a pyramid** (a tiled first page with smaller tiled pages after it, or the Aperio description, i.e. SVS) | `Wsi` | `image/tiff` |
| A multi-page TIFF of strips | `Image` | `image/tiff` |
| A zip with the **`.dzi.zip` structure**: one `name.dzi` descriptor (Deep Zoom namespace, `Format` jpg, jpeg or webp, tile size 32 to 4096, plausible dimensions) at the root or one folder down, tiles `name_files/{level}/{column}_{row}.{format}` inside the level grid, top level complete, plain relative names, at most 300,000 entries | `Wsi` | `application/zip` |
| Anything else (NDPI, MRXS, VSI, SCN, BIF, CZI, SVSLIDE, DICOM, plain zip...) | `File` | `application/octet-stream`, `application/zip`, ... |

A `File` is stored as a plain file: downloadable, with no viewer and no thumbnail. The upload cap is `Files:MaxUploadBytes`, default 4 GB, checked while streaming. The `.dzi.zip` is recognised by structure: `slide.zip` with the structure is a `Wsi`, `slide.dzi.zip` without it is a `File`.

**How `Wsi` files are read and served:**

- `.dzi.zip`: only the zip's central directory and the descriptor (at most 64 KiB, DTDs off) are read when classifying; nothing is extracted or decompressed beyond that. `GET /api/files/{id}/dzi` returns the descriptor rewritten so its `Url` is `/api/files/{id}/dzi_files/`; `GET /api/files/{id}/dzi_files/{level}/{column}_{row}.{ext}` returns one tile, **the stored bytes read by byte range** (a deflated entry is inflated). Level, column and row must be canonical numbers inside the slide's grid; `ext` is `jpg`, `jpeg` or `webp`; a tile whose bytes are not JPEG or WebP is answered with 404. The converter writes stored (not deflated) entries.
- Pyramidal TIFF / SVS: **no endpoint of its own**; the UI's GeoTIFF tile source reads `GET /api/files/{id}` with HTTP range requests. The viewer is `ui/src/components/SlideViewer.vue`: **OpenSeadragon 6.1.1** with **geotiff-tilesource 2.3.2** for TIFF, OpenSeadragon's own `DziTileSource` for the zip; one viewer for pictures, DZI and TIFF.
- Every image answer carries `X-Content-Type-Options: nosniff`, `Cache-Control: private, no-cache` and an `ETag`; the access check runs on every request.
- Thumbnails: made on first request from the smallest pyramid level that covers the box (a TIFF page or one `.dzi.zip` level), never from the full-resolution data, with Magick.NET (ImageMagick) under hard limits (100 million pixels, 30,000 px per side, 1 GiB memory, 60 s, at most 64 tiles per assembled level). So the server does decode **one small piece of an upload with a native image library**, but never reads the scanner container itself.
- `TiffPyramid` parses the TIFF directory only (no pixel is decoded), bounded in pages (1,024), entries per page and offsets, loops refused; a malformed file is "not a pyramid". The stripped pages that follow the pyramid (Aperio's thumbnail, label and macro) are not treated as tissue levels.

**What this means in practice:**

- An uploaded **SVS is accepted as it is**, and the stored file **still contains** the label and macro pages (the design document states this and recommends the converter) [the slide converter plan (project archive)]. The viewer reads the tiled pyramid levels and ignores the stripped pages, but they are in the stored file.
- An SVS with **JPEG 2000** tiles will most likely not display, because the viewer's GeoTIFF reader has no JPEG 2000 decoder [8]; the design document lists this as inferred, not tested.
- NDPI, MRXS, VSI, SCN, BIF, CZI, SVSLIDE and iSyntax uploaded as originals are stored as plain files with no viewer. The converter is the path for them.

**The Slide Converter** (`apps/slide-converter`, see its README for the current version): a small desktop app (.NET with a web view) that turns **.svs, .ndpi, .mrxs and .vsi** into **one stored `.dzi.zip` with WebP tiles** (tile 254 px, bigger for a huge canvas; overlap 1 in the design document). It runs on the user's PC, **removes the label and overview pictures, leaves out scanner details** (barcode, slide name, scan date, operator), and saves under a name the user chooses. For the OpenSlide family it runs `vips dzsave` on level 0 only, so label and overview never come along; a `.mrxs` needs its folder next to it. For VSI, Bio-Formats writes the largest non-thumbnail series as a lossless tiled intermediate and then the same libvips step writes the tiles. It writes the zip itself from an allow-list and an output check ("done" means: only the allowed entries (the descriptor, the tiles and the optional `slide.json`), the exact descriptor, every tile of every level, every tile plain lossy WebP without a metadata chunk). It never writes more quality than the source had; the result has no colour profile (sRGB is assumed) and carries the pixel size and the objective magnification only as numbers in an optional `slide.json` (mppX, mppY, magnification; for SVS, NDPI and MRXS, not yet for VSI; nothing else of the scanner's text). It can send the result to a case by an upload link (chunked, resumable, hash-checked, one upload at a time). Not in it yet according to the README: preview, a series dialog, update check, signing, drag-and-drop from the file manager. SCN and BIF are planned in the design document but not in the README's current list. Before 0.4.0 it wrote a pyramid BigTIFF.

**The new setting: Slide Scan upload per community.** A file that the server classifies as a slide (kind `Wsi`: pyramid TIFF or SVS, `.dzi.zip`) is stored only where **Slide Scan upload** is on. **Default: off** (a new community starts off). In user-facing text the word is "Slide Scan".

| Where | Value | Notes |
|---|---|---|
| Community | `slideScanUpload`: true or false | Changed by `PUT /api/communities/{id}`; visible only to those who may edit the community |
| Group | `slideScan`: `inherit` (default), `on` or `off` | The group's own value counts, else the community's. A group moderator may only take it away from the group (`inherit` or `off`), never set `on` |
| Upload link | `slideUploadEnabled` in `GET /api/upload-link/self` | When it is off the upload is refused before the body is read (`403 Slides.NotEnabled`); the link is not revoked and works again when the setting is on |

The community change is audited. A one-time database migration (`WSI1SlideScanSettings`, Sqlite and Postgres) switches the setting on for every community that already holds at least one stored `Wsi` file in a live case; the legacy import stores no `Wsi`, and `reclassify-files --apply` turns old slides into `Wsi` and switches the setting on for the communities it touches.

## 7. Open questions and things I could not verify

- Typical file and tile-tree sizes per format: no citable source found (section 1.1).
- Compression and tiling details for VSI, BIF, Philips TIFF, Leica SCN: only OpenSlide and Bio-Formats pages were read; I did not open the vendor documents, and Bio-Formats withholds some specifications.
- Whether the Bio-Formats readers listed with a "BSD-licensed" flag include the OME-TIFF reader: the icons were not readable in the fetched pages.
- Whether OpenSlide reads OME-TIFF pyramids (SubIFD levels) beyond level 0.
- The inner workings, licence and code of the hosted NDPI-in-the-browser viewer [29].
- Quality of `@conflux-xyz/openslide-wasm` beyond SVS: sources disagree [27].
- JPEG 2000 decoding inside geotiff.js with a WebAssembly decoder: no existing integration verified.
- The Orthanc project's own wording on AGPL plugins; the OMERO.web licence inconsistency; the iPath-specific question of what a lawyer would say about running GPL programs from a downloaded engine (already raised in the repository's notices).
- The wiring of caMicroscope to IIPImage; the supported formats of Cytomine's image server; how iviewer renders (OpenLayers is my assumption).
- Everything under "who uses it in practice" that is not backed by a citation is general experience.
- Commercial products: only names from comparison pages; no feature claim verified.

## 8. Options for iPath

This section is judgement, kept apart from the facts above. It assumes the constraints already stated: MIT licence, a small team, labels must not reach the server by accident, nothing for **readers** to install, and a goal of showing all formats with one viewer.

### 8.1 Recommendation matrix

Scores: **+** good, **0** neutral, **-** weak.

| Option | Covers "all formats" | Privacy (label never stored) | Server effort and risk | Install for the uploader | Small-team maintainable | Verdict |
|---|---|---|---|---|---|---|
| **A** Convert on PC (today) | + (OpenSlide family + VSI; SCN, BIF, CZI possible) | **+** | **+** | - (converter) | + | **Keep as the default path** |
| **A+** Same conversion, **in the browser tab** with OpenSlide WebAssembly | 0 (SVS verified by the npm page; others claimed) | + | + | **+** (none) | 0 (immature upstream, needs cross-origin isolation) | **Try as a prototype**, not a promise |
| **B** Server tile service on originals | + | - | - | + | - | **No**, unless a partner already runs one |
| **C** Server batch conversion | + | 0 (original with label lands first) | 0 | + | 0 | **Later, optional**, sandboxed worker, per community, with a label-removal check |
| **D** DICOM WSI + DICOMweb + Slim | + | 0 | - | 0 | - (as primary store), + (as export) | **Offer export/import only**; do not host |
| **E** OME-Zarr | 0 (needs conversion) | + | + | 0 | - | **No** for brightfield; keep for fluorescence ideas |
| **F** Browser-only, tiled TIFF | - (JPEG tiled TIFF only) | - (originals stored) | + | + | + | **Keep what exists**; extend only with a JPEG 2000 decoder if SVS J2K shows up often |

### 8.2 Recommendation

1. **Keep architecture A as the main road** (a stored `.dzi.zip` with WebP tiles, plus pyramidal TIFF by byte range). It is the only option that needs no tile service, adds no server-side parsing of scanner containers, and keeps label and macro off the server. Its cost is one install for the uploader, once.
2. **Widen A's input list** with formats that OpenSlide already reads and that are common in pathology: Leica SCN, Ventana BIF, Philips TIFF export, Zeiss CZI (partial in OpenSlide 4.0.1), Sakura SVSLIDE. This is mostly a test and quality matter, since the engine path (`vips dzsave` on level 0) is the same. Pin OpenSlide at 4.0.1 or later; the 2026 CVEs hit the BIF and MIRAX readers [7].
3. **Prototype "A in the browser tab"** (A+) because it answers the maintainer's wish most directly: a person drags an SVS/NDPI/MRXS file onto an iPath page, a Web Worker running OpenSlide WebAssembly reads it from the local disk, the page builds the DZI tiles (WebP via the browser's canvas or an encoder), and uploads only those; the label never leaves the PC, and nothing is installed. Risks: the upstream package is small and its format claims conflict [27]; it needs `SharedArrayBuffer`, so the page needs cross-origin isolation headers, which affects embedding and third-party content; memory limits in the browser; a folder pick for MRXS and VSI; and LGPL obligations if the WebAssembly module is shipped in iPath's bundle (it would have to be replaceable and carry its notice). Time-box it as a spike with the public OpenSlide test slides, and decide with measurements.
4. **Do not build B.** Running a tile service on originals stores labels, parses hostile files per request, needs CPU and cache, and needs a continuous patch routine for OpenSlide's native code [7]. If a research partner wants it, run large_image or a DICOM server as a separate service next to iPath, not inside it.
5. **Consider C only as a later, opt-in step** if users cannot install the converter: a single sandboxed worker container (no network, read-only input, limits), the label-removal check the converter already has, original deleted after conversion, per-community switch next to the Slide Scan setting. It would reuse the converter's engines (LGPL/GPL parts as separate programs).
6. **Treat DICOM as an interchange target, not the store.** Offering "export as DICOM WSI" through `wsidicomizer` (Apache-2.0) would help hospitals that already have a PACS; hosting a DICOMweb server and Slim for the whole platform costs more than it brings for iPath's case-based consultation use.
7. **Leave OME-Zarr for fluorescence and multiplex data**, if iPath ever shows them, with Viv or Vizarr; do not pursue it for H&E slides.
8. **Document the SVS gap**: raw SVS uploads still carry label and macro pages and J2K SVS will not show. Either refuse raw SVS where the converter is expected (an iPath decision, not mine), or strip the stripped pages server-side with a small managed TIFF rewriter. Both are outside this survey.

## Sources

Numbers match the brackets in the text. All pages were read on 4 Dec 2026 unless "search summary" is stated.

1. OpenSlide, supported formats: https://openslide.org/formats/ and the per-format pages https://openslide.org/formats/aperio/ , /hamamatsu/ , /mirax/ , /philips/ , /sakura/ , /ventana/ , /leica/ , /zeiss/ , /dicom/ , /generic-tiff/
2. OpenSlide repository (LGPL-2.1, releases, 4.0.1): https://github.com/openslide/openslide , licence file https://github.com/openslide/openslide/blob/main/COPYING.LESSER
3. Bio-Formats, supported formats and per-format pages: https://bio-formats.readthedocs.io/en/stable/supported-formats.html , https://bio-formats.readthedocs.io/en/stable/formats/aperio-svs-tiff.html , /hamamatsu-ndpi.html , /cellsens-vsi.html , /leica-scn.html , /leica-lif.html , /leica-lof.html , /ventana-bif.html , /zeiss-czi.html , /ome-tiff.html
4. Bio-Formats source tree (GPL and BSD reader modules): https://github.com/ome/bioformats/tree/develop/components/formats-gpl/src/loci/formats/in and https://github.com/ome/bioformats/tree/develop/components/formats-bsd/src/loci/formats/in
5. Open Microscopy Environment, licensing: https://www.openmicroscopy.org/licensing/
6. libvips: https://www.libvips.org/API/current/ctor.Image.openslideload.html , https://www.libvips.org/API/current/ctor.Image.tiffload.html , https://www.libvips.org/API/current/method.Image.dzsave.html , repository and licence https://github.com/libvips/libvips
7. OpenSlide CVEs (OSV records): https://osv.dev/vulnerability/CVE-2026-48977 , https://osv.dev/vulnerability/CVE-2026-54604 , https://osv.dev/vulnerability/CVE-2026-111130
8. geotiff.js: https://github.com/geotiffjs/geotiff.js
9. geotiff-tilesource: https://github.com/pearcetm/GeoTIFFTileSource , https://www.npmjs.com/package/geotiff-tilesource
10. OpenSeadragon: https://github.com/openseadragon/openseadragon , DZI format page https://github.com/openseadragon/openseadragon/wiki/The-DZI-File-Format , DZI example https://openseadragon.github.io/examples/tilesource-dzi/ , library documentation through Context7 (IIIF, Zoomify, DZI tile sources)
11. OpenLayers: https://github.com/openlayers/openlayers (examples: IIIF, Zoomify, Cloud Optimized GeoTIFF pyramid, PMTiles with range requests; read through Context7)
12. Viv and Avivator: https://github.com/hms-dbmi/viv , https://github.com/hms-dbmi/viv/blob/main/sites/docs/tutorial/README.md , https://forum.image.sc/t/viv-and-avivator/45999 (search summary)
13. Vizarr: https://github.com/hms-dbmi/vizarr
14. Slim and its paper: https://github.com/ImagingDataCommons/slim , https://arxiv.org/abs/2205.09122 , https://slim-website.web.app/ (search summary)
15. dicom-microscopy-viewer: https://github.com/ImagingDataCommons/dicom-microscopy-viewer
16. OHIF: https://github.com/OHIF/Viewers , https://www.npmjs.com/package/@ohif/extension-dicom-microscopy (search summary)
17. Orthanc whole-slide imaging: https://orthanc.uclouvain.be/book/plugins/wsi.html , https://www.orthanc-server.com/static.php?page=wsi (search summary)
18. Orthanc DICOMweb plugin and licences: https://www.orthanc-server.com/static.php?page=dicomweb , https://github.com/orthanc-mirrors/orthanc-dicomweb (search summary)
19. dcm4chee-arc-light: https://github.com/dcm4che/dcm4chee-arc-light (README, MPL-1.1)
20. large_image: https://girder.github.io/large_image/ , https://girder.github.io/large_image/formats.html , https://github.com/girder/large_image (Apache-2.0)
21. Digital Slide Archive and HistomicsUI: https://github.com/DigitalSlideArchive/digital_slide_archive , https://github.com/DigitalSlideArchive/HistomicsUI
22. Cantaloupe: https://github.com/cantaloupe-project/cantaloupe (licence file, releases, README), https://cantaloupe-project.github.io/manual/5.0/processors.html , https://cantaloupe-project.github.io/manual/5.0/images.html
23. IIPImage: https://iipimage.sourceforge.io/documentation/images/ , https://github.com/ruven/iipsrv (search summary for the format and codec statements; GPL-3.0 from the repository)
24. OMERO: https://github.com/ome/omero-iviewer (licence file under `plugin/`), https://github.com/ome/omero-web , https://github.com/ome/openmicroscopy
25. Cytomine: https://github.com/cytomine/cytomine , https://forum.image.sc/t/2025-cytomine-news-university-of-liege-takes-over-cytomine-ip-new-open-source-and-partnership-model/116765 (search summary)
26. caMicroscope: https://github.com/camicroscope/caMicroscope , https://github.com/camicroscope/caracal
27. OpenSlide in WebAssembly: https://github.com/conflux-xyz/openslide-wasm , https://www.npmjs.com/package/@conflux-xyz/openslide-wasm , https://github.com/GlastonburyC/slidecraft , https://www.jsdelivr.com/package/npm/@computationalpathologygroup/openslide-js (the last two: search summary)
28. ImageBox3: https://arxiv.org/abs/2207.01734 , https://www.researchsquare.com/article/rs-6256330/v1 (search summary)
29. Hosted NDPI viewer page: https://find-nuclei.github.io/docs/guides/hamamatsu-ndpi.html
30. JPEG 2000 and WebAssembly packages: https://www.npmjs.com/package/@cornerstonejs/codec-openjpeg (search summary)
31. WebP browser support: https://caniuse.com/webp (data from https://github.com/Fyrd/caniuse)
32. DICOM WSI: Supplement 145 https://www.dicomstandard.org/News/ftsup/docs/sups/sup145.pdf , D. Clunie's slides https://www.dicomstandard.org/docs/librariesprovider2/dicomdocuments/wp-cotent/uploads/2018/10/day2_s6_whole_slide_imaging_d-clunie.pdf , connectathon paper https://www.sciencedirect.com/science/article/pii/S2153353922003194 (search summary)
33. wsidicomizer: https://github.com/imi-bigpicture/wsidicomizer
34. bioformats2raw and raw2ometiff: https://github.com/glencoesoftware/bioformats2raw , https://github.com/glencoesoftware/raw2ometiff
35. OME-NGFF: https://ngff.openmicroscopy.org/specifications/index.html , RFC-2 https://ngff.openmicroscopy.org/rfc/2/ , release note https://forum.image.sc/t/ngff-0-5-release-with-support-for-zarr-v3-shards/107818 , guide https://imaging-formats.github.io/yaozarrs/ome_zarr_guide/ (search summary)
36. OME-TIFF specification: https://ome-model.readthedocs.io/en/stable/ome-tiff/specification.html , sub-resolution design https://ome.github.io/design/OME005/ (search summary)
37. IIIF Image API 3.0: https://iiif.io/api/image/3.0/
38. Deep Zoom schema: https://github.com/gmp26/openzoom-sdk/blob/master/resources/specs/deepzoom/DeepZoomSchema.xsd (search summary)
39. libCZI: https://github.com/ZEISS/libczi (search summary)
40. Philips iSyntax: https://academic.oup.com/bioinformatics/article/37/21/3995/6343446 (OpenPhi), https://forum.image.sc/t/philips-isyntax/38009 (search summary)
41. De-identification: https://github.com/pearcetm/svs-deidentifier , https://github.com/kbsmc-path/aperio-svs-deid , NCI MIDI task group report https://arxiv.org/pdf/2303.10473 (search summary)
42. Commercial platforms (names only): https://www.aiforia.com/resource-library/how-to-choose-the-right-digital-pathology-platform , https://pmc.ncbi.nlm.nih.gov/articles/PMC12592941/ (search summary)
43. zarrita.js: https://github.com/manzt/zarrita.js
