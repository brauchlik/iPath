# Third-party notices

Code that is bundled into the iPath web UI, the mobile app and the server and whose licence asks for its notice to travel with it. Packages that are only used to
build or test iPath are not listed. The versions are pinned in `ui/package.json`, `apps/mobile/package.json` and `Directory.Packages.props`.

## Not in this file

This file lists third-party **code** and its licences. Two kinds of third-party material are not code licences and are kept elsewhere on purpose:

- **ICD-O code lists and titles** (ICD-O-3 and ICD-O-4, © World Health Organization). They are WHO-licensed content, never committed to this repository; the operator of an installation loads them from a folder outside the repository
  (`ValueSets:Folder`, see `deploy/RUNBOOK.md`). Only the earlier hand-written lists, which are gone, are noted further down for the licence record.
- **Questionnaire content** (the forms, wording and value sets for the clinical pictures). It is the contribution of pathologists and other authors, with its own terms, and lives in a separate content repository that is not part of this one,
  not here; this repository holds the software that renders and stores questionnaires, not their content.

Also not covered by this file: the .NET runtime and the container base images (`mcr.microsoft.com/dotnet/*`, `node:22-alpine`) of the `Dockerfile`, which carry their own notices, and the iOS build of the mobile app (it does not exist yet).

## Project logos

The About page shows the logo of a project in its "Open-source software" box. For .NET and Vue the project's own pages allow it. For PostgreSQL, Wolverine and OpenSeadragon the project states no permission for the logo
(the entries say what is stated), and the owner of the iPath project decided to show it to identify the project. The files are unchanged copies (scaled by the browser only; the one change to the PostgreSQL file is noted there),
kept in `ui/src/assets/oss/`. Every logo is a trademark of its owner, shown to identify the project; no endorsement. The boxes of the other projects (LHC-Forms) show a neutral icon instead.

### .NET / ASP.NET Core (`ui/src/assets/oss/dotnet.svg`)

- Owner: the .NET authors (.NET Foundation). Source: https://github.com/dotnet/brand/blob/main/logo/dotnet-logo.svg
- Terms: the brand repository's README (https://github.com/dotnet/brand) says you may "use the illustrations and logo to represent .NET in related content, per the .NET Brand Guidelines"
  (the guidelines ask for at least 50 px on screen and clear space around the logo, which the box keeps). The guidelines and the logo are copyright of the .NET authors.
- Trademark of its owner, shown to identify the project; no endorsement.

### PostgreSQL (`ui/src/assets/oss/postgresql.svg`)

- Owner: PostgreSQL Community Association of Canada (the Elephant Logo "Slonik" is its registered trademark). Source: https://wiki.postgresql.org/wiki/Logo (the 3-colour SVG,
  https://wiki.postgresql.org/images/a/a4/PostgreSQL_logo.3colors.svg).
- Terms: the wiki publishes the logo and says "Use of the logo is subject to our Trademark Policy" (https://www.postgresql.org/about/policies/trademarks/). The file page lists no licence ("Licence : ?").
  The policy's list of fair uses that need no approval covers the names Postgres and PostgreSQL; it does not explicitly cover the logo. **No permission was asked for and none is claimed.**
  The logo is shown only to identify the project, next to a link to postgresql.org. The drawing is unmodified; only the XML DOCTYPE line (a link to the W3C DTD) was removed from the file. The decision to show it was taken by the owner of the iPath project.
- Trademark of its owner, shown to identify the project; no endorsement. iPath is not affiliated with the PostgreSQL project.

### Vue (`ui/src/assets/oss/vue.svg`)

- Owner: Evan You (logo designer and copyright owner). Source: https://github.com/vuejs/art/blob/master/logo.svg
- Terms: the Vue.js artworks are CC BY-NC-SA 4.0 (https://creativecommons.org/licenses/by-nc-sa/4.0/) with extra conditions; it is "OK to use the Vue logo ... in open source / non-profit projects related to
  Vue.js" and "to illustrate a commercial product's Vue.js integration in its marketing copy" (https://github.com/vuejs/art/blob/master/README.md). The file is not modified.
- Trademark of its owner, shown to identify the project; no endorsement.

### Wolverine (`ui/src/assets/oss/wolverine.png`)

- Owner: Jeremy D. Miller and contributors (JasperFx). Source: https://raw.githubusercontent.com/JasperFx/wolverine/main/docs/public/logo.png (file `docs/public/logo.png` of https://github.com/JasperFx/wolverine, 500 x 500 PNG, the same file the project's documentation site serves).
- Terms: the repository that contains the file is MIT-licensed ("Copyright (c) Jeremy D. Miller and Contributors"). There is no separate statement about the logo and no trademark policy; the MIT licence of the repository is the only stated term.
  The file is shown unmodified (scaled by the browser only) to identify the project. The decision to show it was taken by the owner of the iPath project.
- Trademark of its owner, shown to identify the project; no endorsement.

### OpenSeadragon (`ui/src/assets/oss/openseadragon.png`)

- Owner: the OpenSeadragon project. Source: https://openseadragon.github.io/images/logo.png (70 x 80 PNG, the logo of the project's website).
- Terms: the OpenSeadragon code repository (https://github.com/openseadragon/openseadragon) is BSD-3-Clause. The logo is served only from the project's website; no separate licence or logo statement was found, no source repository of the website was found, and there is no trademark policy.
  The file is shown unmodified, at its own size or smaller and never enlarged, to identify the project. The decision to show it was taken by the owner of the iPath project.
- Trademark of its owner, shown to identify the project; no endorsement.

## OpenSeadragon 6.1.1 (BSD-3-Clause)

```
Copyright (C) 2009 CodePlex Foundation
Copyright (C) 2010-2025 OpenSeadragon contributors

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

- Redistributions of source code must retain the above copyright notice,
  this list of conditions and the following disclaimer.

- Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

- Neither the name of CodePlex Foundation nor the names of its contributors
  may be used to endorse or promote products derived from this software
  without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED.  IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
```

## geotiff-tilesource 2.3.2 (MIT) and what it bundles

geotiff-tilesource bundles geotiff.js (MIT), @petamoriken/float16 (MIT), quick-lru (MIT), pako (MIT AND Zlib), zstddec
(MIT AND BSD-3-Clause), xml-utils (CC0-1.0) and two Apache-2.0 parts: **web-worker** 1.3.0 and **lerc** 3.0.0. Its own list of
notices follows unchanged (`node_modules/geotiff-tilesource/dist/bundled-licenses.txt`).

```
Name: @petamoriken/float16
Version: 3.9.0
License: MIT
Private: false
Description: IEEE 754 half-precision floating-point for JavaScript
Repository: https://github.com/petamoriken/float16.git
Homepage: https://github.com/petamoriken/float16
Author: Kenta Moriuchi <moriken@kimamass.com> (https://moriken.dev)
License Copyright:
===

MIT License

Copyright (c) 2017-2024 Kenta Moriuchi

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

Name: geotiff-tilesource
Version: 2.3.2
License: null
Private: false
Description: A plugin tilesource for OpenSeadragon that uses geotiff.js to provide serverless access to view compatible local or remote TIFF files
Repository: https://github.com/pearcetm/GeoTIFFTileSource
License Copyright:
===

MIT License

Copyright (c) 2022-2024 Thomas Pearce (pearcetm) and contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

Name: xml-utils
Version: 1.10.1
License: CC0-1.0
Private: false
Description: Parse XML without Blowing Up Your Bundle Size
Repository: git+https://github.com/DanielJDufour/xml-utils.git
Homepage: https://github.com/DanielJDufour/xml-utils#readme
Author: Daniel J. Dufour
License Copyright:
===

Creative Commons Legal Code

CC0 1.0 Universal

    CREATIVE COMMONS CORPORATION IS NOT A LAW FIRM AND DOES NOT PROVIDE
    LEGAL SERVICES. DISTRIBUTION OF THIS DOCUMENT DOES NOT CREATE AN
    ATTORNEY-CLIENT RELATIONSHIP. CREATIVE COMMONS PROVIDES THIS
    INFORMATION ON AN "AS-IS" BASIS. CREATIVE COMMONS MAKES NO WARRANTIES
    REGARDING THE USE OF THIS DOCUMENT OR THE INFORMATION OR WORKS
    PROVIDED HEREUNDER, AND DISCLAIMS LIABILITY FOR DAMAGES RESULTING FROM
    THE USE OF THIS DOCUMENT OR THE INFORMATION OR WORKS PROVIDED
    HEREUNDER.

Statement of Purpose

The laws of most jurisdictions throughout the world automatically confer
exclusive Copyright and Related Rights (defined below) upon the creator
and subsequent owner(s) (each and all, an "owner") of an original work of
authorship and/or a database (each, a "Work").

Certain owners wish to permanently relinquish those rights to a Work for
the purpose of contributing to a commons of creative, cultural and
scientific works ("Commons") that the public can reliably and without fear
of later claims of infringement build upon, modify, incorporate in other
works, reuse and redistribute as freely as possible in any form whatsoever
and for any purposes, including without limitation commercial purposes.
These owners may contribute to the Commons to promote the ideal of a free
culture and the further production of creative, cultural and scientific
works, or to gain reputation or greater distribution for their Work in
part through the use and efforts of others.

For these and/or other purposes and motivations, and without any
expectation of additional consideration or compensation, the person
associating CC0 with a Work (the "Affirmer"), to the extent that he or she
is an owner of Copyright and Related Rights in the Work, voluntarily
elects to apply CC0 to the Work and publicly distribute the Work under its
terms, with knowledge of his or her Copyright and Related Rights in the
Work and the meaning and intended legal effect of CC0 on those rights.

1. Copyright and Related Rights. A Work made available under CC0 may be
protected by copyright and related or neighboring rights ("Copyright and
Related Rights"). Copyright and Related Rights include, but are not
limited to, the following:

  i. the right to reproduce, adapt, distribute, perform, display,
     communicate, and translate a Work;
 ii. moral rights retained by the original author(s) and/or performer(s);
iii. publicity and privacy rights pertaining to a person's image or
     likeness depicted in a Work;
 iv. rights protecting against unfair competition in regards to a Work,
     subject to the limitations in paragraph 4(a), below;
  v. rights protecting the extraction, dissemination, use and reuse of data
     in a Work;
 vi. database rights (such as those arising under Directive 96/9/EC of the
     European Parliament and of the Council of 11 March 1996 on the legal
     protection of databases, and under any national implementation
     thereof, including any amended or successor version of such
     directive); and
vii. other similar, equivalent or corresponding rights throughout the
     world based on applicable law or treaty, and any national
     implementations thereof.

2. Waiver. To the greatest extent permitted by, but not in contravention
of, applicable law, Affirmer hereby overtly, fully, permanently,
irrevocably and unconditionally waives, abandons, and surrenders all of
Affirmer's Copyright and Related Rights and associated claims and causes
of action, whether now known or unknown (including existing as well as
future claims and causes of action), in the Work (i) in all territories
worldwide, (ii) for the maximum duration provided by applicable law or
treaty (including future time extensions), (iii) in any current or future
medium and for any number of copies, and (iv) for any purpose whatsoever,
including without limitation commercial, advertising or promotional
purposes (the "Waiver"). Affirmer makes the Waiver for the benefit of each
member of the public at large and to the detriment of Affirmer's heirs and
successors, fully intending that such Waiver shall not be subject to
revocation, rescission, cancellation, termination, or any other legal or
equitable action to disrupt the quiet enjoyment of the Work by the public
as contemplated by Affirmer's express Statement of Purpose.

3. Public License Fallback. Should any part of the Waiver for any reason
be judged legally invalid or ineffective under applicable law, then the
Waiver shall be preserved to the maximum extent permitted taking into
account Affirmer's express Statement of Purpose. In addition, to the
extent the Waiver is so judged Affirmer hereby grants to each affected
person a royalty-free, non transferable, non sublicensable, non exclusive,
irrevocable and unconditional license to exercise Affirmer's Copyright and
Related Rights in the Work (i) in all territories worldwide, (ii) for the
maximum duration provided by applicable law or treaty (including future
time extensions), (iii) in any current or future medium and for any number
of copies, and (iv) for any purpose whatsoever, including without
limitation commercial, advertising or promotional purposes (the
"License"). The License shall be deemed effective as of the date CC0 was
applied by Affirmer to the Work. Should any part of the License for any
reason be judged legally invalid or ineffective under applicable law, such
partial invalidity or ineffectiveness shall not invalidate the remainder
of the License, and in such case Affirmer hereby affirms that he or she
will not (i) exercise any of his or her remaining Copyright and Related
Rights in the Work or (ii) assert any associated claims and causes of
action with respect to the Work, in either case contrary to Affirmer's
express Statement of Purpose.

4. Limitations and Disclaimers.

 a. No trademark or patent rights held by Affirmer are waived, abandoned,
    surrendered, licensed or otherwise affected by this document.
 b. Affirmer offers the Work as-is and makes no representations or
    warranties of any kind concerning the Work, express, implied,
    statutory or otherwise, including without limitation warranties of
    title, merchantability, fitness for a particular purpose, non
    infringement, or the absence of latent or other defects, accuracy, or
    the present or absence of errors, whether or not discoverable, all to
    the greatest extent permissible under applicable law.
 c. Affirmer disclaims responsibility for clearing rights of other persons
    that may apply to the Work or any use thereof, including without
    limitation any person's Copyright and Related Rights in the Work.
    Further, Affirmer disclaims responsibility for obtaining any necessary
    consents, permissions or other rights required for any use of the
    Work.
 d. Affirmer understands and acknowledges that Creative Commons is not a
    party to this document and has no duty or obligation with respect to
    this CC0 or use of the Work.

---

Name: geotiff
Version: 2.1.3
License: MIT
Private: false
Description: GeoTIFF image decoding in JavaScript
Repository: undefined
Author: Fabian Schindler
Contributors:
  Fabian Schindler <fabian.schindler@eox.at>
License Copyright:
===

The MIT License (MIT)

Copyright (c) 2015 EOX IT Services GmbH

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

Name: quick-lru
Version: 6.1.2
License: MIT
Private: false
Description: Simple “Least Recently Used” (LRU) cache
Repository: undefined
Author: Sindre Sorhus <sindresorhus@gmail.com> (https://sindresorhus.com)
License Copyright:
===

MIT License

Copyright (c) Sindre Sorhus <sindresorhus@gmail.com> (https://sindresorhus.com)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

---

Name: web-worker
Version: 1.3.0
License: Apache-2.0
Private: false
Description: Consistent Web Workers in browser and Node.
Repository: undefined
Homepage: https://github.com/developit/web-worker
License Copyright:
===

                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright [yyyy] [name of copyright owner]

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.

---

Name: lerc
Version: 3.0.0
License: Apache-2.0
Private: false
Description: Rapid decoding of Lerc compressed raster data for any standard pixel type.
Repository: https://github.com/Esri/lerc.git
Homepage: https://github.com/Esri/lerc
Author: Esri <dev_tools@esri.com> (http://developers.arcgis.com)
Contributors:
  Johannes Schmid
  Chayanika Khatua
  Wenxue Ju

---

Name: zstddec
Version: 0.1.0
License: MIT AND BSD-3-Clause
Private: false
Description: ZSTD (Zstandard) decoder for Web and Node.js, using WebAssembly
Repository: undefined
Author: Don McCurdy <dm@donmccurdy.com>
License Copyright:
===

The MIT License (MIT)

Copyright (c) 2020 Don McCurdy

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

***

BSD License

For Zstandard software

Copyright (c) 2016-present, Yann Collet, Facebook, Inc. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

 * Redistributions of source code must retain the above copyright notice, this
 list of conditions and the following disclaimer.

 * Redistributions in binary form must reproduce the above copyright notice,
 this list of conditions and the following disclaimer in the documentation
 and/or other materials provided with the distribution.

 * Neither the name Facebook nor the names of its contributors may be used to
 endorse or promote products derived from this software without specific
 prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

---

Name: pako
Version: 2.1.0
License: (MIT AND Zlib)
Private: false
Description: zlib port to javascript - fast, modularized, with browser support
Repository: undefined
Contributors:
  Andrei Tuputcyn (https://github.com/andr83)
  Vitaly Puzrin (https://github.com/puzrin)
  Friedel Ziegelmayer (https://github.com/dignifiedquire)
  Kirill Efimov (https://github.com/Kirill89)
  Jean-loup Gailly
  Mark Adler
License Copyright:
===

(The MIT License)

Copyright (C) 2014-2017 by Vitaly Puzrin and Andrei Tuputcyn

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## PrimeVue 4.5.5 (MIT), with @primeuix/styled 0.7.4, @primeuix/styles 2.0.3 and @primeuix/utils 0.6.4 (MIT)

Only DataTable and Column are used (unstyled), behind `ui/src/admin/AdminGrid.vue`. PrimeVue 5 is licensed commercially (licence key); 4.5.5 is the last MIT line.

```
The MIT License (MIT)

Copyright (c) 2018-2025 PrimeTek

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## LHC-Forms (lforms) 44.3.0 (NLM/LHNCBC licence, BSD-based), vendored in `ui/public/vendor/lforms-44.3.0/`

The built web component (`lhc-forms.js`, `assets/lib/zone.min.js`, `fhir/R4/lformsFHIR.min.js`, `styles.css` and its two images), unchanged
from the npm package `lforms@44.3.0` (`sha512-FDQi0CktJY3eqMIvaM2VTbge6Lw2pQ0SWNw5Nt7JpTa7YEWIr9JnGn3iD4hZdxbugQ1MjwtA21M4e8CRc9U3wQ==`). It is
loaded only on pages that show a form. The package's own licence is copied next to the files (`LICENSE.md`) and reproduced here. The
bundle also contains the libraries LHC-Forms is built from, as listed in its `package.json`: Angular 20 and zone.js (MIT, Google LLC),
ng-zorro-antd (MIT), RxJS (Apache-2.0), tslib (0BSD), jQuery (MIT, OpenJS Foundation), Moment.js (MIT), date-fns (MIT), fast-copy (MIT),
deep-equal (MIT), htmlparser2 (MIT), markdown-it (MIT), style-to-object (MIT), string-replace-async (MIT), fhirpath.js, ucum-lhc and
autocomplete-lhc (NLM/LHNCBC, licences as below).

```
Licensing and Copyright Notice and Terms of Use

Owner Notice: This software (including any associated website-service or
downloadable source (code) was developed by the Lister Hill National Center
for Biomedical Communications (LHNCBC), a research and development division
of the U.S. National Library of Medicine (NLM), with the permission and based
on the copyrighted content of the Regenstrief Institute.

This material may contain content from LOINC &#174; (http://loinc.org). The
LOINC table, LOINC codes, LOINC panels and forms file, LOINC linguistic variants
file, LOINC/RSNA Radiology Playbook, and LOINC/IEEE Medical Device Code Mapping
Table are copyright &#169; 1995-2016, Regenstrief Institute, Inc. and the
Logical Observation Identifiers Names and Codes (LOINC) Committee and is
available at no cost under the license at http://loinc.org/terms-of-use.
LOINC &#174; is a registered United States trademark of Regenstrief Institute, Inc.

If LOINC content is included, this software is distributed under the conditions
set forth at https://loinc.org/terms-of-use and the following terms and conditions.

If this product includes all or a portion of the UCUM table, UCUM codes, and
UCUM definitions or is derived from it, it is subject to a license from
Regenstrief Institute, Inc. and The UCUM Organization. Your use of the UCUM table,
UCUM codes, UCUM definitions also is subject to this license, a copy of which is
available at http://unitsofmeasure.org. The current complete UCUM table, UCUM
Specification are available for download at http://unitsofmeasure.org. The UCUM
table and UCUM codes are copyright &#169; 1995-2009, Regenstrief Institute, Inc.
and the Unified Codes for Units of Measures (UCUM) Organization. All rights reserved.

If UCUM content is included, this software is distributed under the conditions
set forth at http://unitsofmeasure.org/trac/wiki/TermsOfUse and the following
terms and conditions.

The following terms and conditions are based on the BSD open-source license.

If publishing research that used this software, please include a citation that
acknowledges it.

Redistribution and use in source and binary forms, with or without modification,
are permitted for commercial and non-commercial purposes and products alike,
provided that the following conditions are met:

  * Redistributions of source code shall retain the above Owner Notice, this
  list of conditions and the following disclaimer, and display them prominently.
  * Redistributions in binary form shall prominently reproduce the above Owner
  Notice, this list of conditions and the following disclaimer in the
  documentation and/or other materials provided with the distribution.
  * Neither the names of the National Library of Medicine (NLM), the Lister
  Hill National Center for Biomedical Communications (LHNCBC), the National
  Institutes of Health (NIH), nor the names of any of the software contributors
  may be used to endorse or promote products derived from this software without
  specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE OWNER AND CONTRIBUTORS "AS IS" AND ANY EXPRESS
OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT
SHALL THE OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR
BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER
IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.

THE UCUM TABLE (IN ALL FORMATS), UCUM DEFINITIONS, AND SPECIFICATION ARE
PROVIDED "AS IS." ANY EXPRESS OR IMPLIED WARRANTIES ARE DISCLAIMED, INCLUDING,
BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A
PARTICULAR PURPOSE.
```

## SortableJS 1.15.7 (MIT)

```
MIT License

Copyright (c) 2019 All contributors to Sortable

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## qrcode-generator 2.0.4 (MIT), for the pairing QR code on "My devices" and the authenticator set-up QR code on "My profile"

No dependencies, no network access. "QR Code" is a registered trademark of DENSO WAVE INCORPORATED.

```
Copyright (c) 2009 Kazuhiko Arase

Licensed under the MIT license: http://www.opensource.org/licenses/mit-license.php

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Lucide icons (ISC), inlined paths

The icons of the open-source boxes on the About page (`server`, `database`, `workflow`, `image`, `component`, `zoom-in`, `clipboard-list`) are Lucide paths drawn inline, not the package.

```
ISC License

Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2022 as part of Feather (MIT).
All other copyright (c) for Lucide are held by Lucide Contributors 2022.

Permission to use, copy, modify, and/or distribute this software for any purpose with or without fee is hereby
granted, provided that the above copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE INCLUDING ALL
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT,
INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN
AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR
PERFORMANCE OF THIS SOFTWARE.
```

## Material icons (Google), Apache-2.0

The icons of the web UI and the mobile app (toolbar, menus, lists, dialogs) are Material icons, outlined style.

- Copyright Google LLC. Licence: Apache License 2.0 (the text is printed in this file, see "jsQR" below).
- Source: https://github.com/google/material-design-icons, taken from the npm package `@material-design-icons/svg` 0.14.15 (`outlined/<name>.svg`). The package is used once, by hand, to copy the paths; it is not a dependency of iPath.
- What is used: the path data of 57 icons, unmodified, in `ui/src/components/Icon.vue`. Only the surrounding markup (the `<svg>` element, its size and colour) is ours.
- The icons are not Google logos or product icons; no endorsement.

## Vue 3.5.44 (MIT): vue, @vue/runtime-dom, @vue/runtime-core, @vue/reactivity, @vue/shared

Added in PUBLIC1. The licence text and copyright line are those of the packages (all four `@vue/*` packages carry the identical file).

```
The MIT License (MIT)

Copyright (c) 2018-present, Yuxi (Evan) You

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## vue-router 4.6.4 (MIT), with @vue/devtools-api 6.6.4 (MIT)

Added in PUBLIC1. The first text is vue-router's own `LICENSE`.

```
The MIT License (MIT)

Copyright (c) 2019-present Eduardo San Martin Morote

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### @vue/devtools-api 6.6.4 (MIT)

The package (author Guillaume Chau) names MIT in its `package.json` (repository https://github.com/vuejs/vue-devtools, directory `packages/api`) and ships no licence file, and `packages/api` has none of its own. The text is the `LICENSE` at the repository root at the tag
`v6.6.4` (whose `packages/api/package.json` is this package at version 6.6.4), verified; the copyright holder it names is Evan You.

```
The MIT License (MIT)

Copyright (c) 2014-present Evan You

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## vue-i18n 11.4.14 (MIT), with @intlify/core-base, @intlify/message-compiler and @intlify/shared 11.4.14 (MIT)

Added in PUBLIC1. The four packages carry the identical licence file.

```
The MIT License (MIT)

Copyright (c) 2020 kazuya kawaguchi

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## @primevue/core 4.5.5 and @primevue/icons 4.5.5 (MIT)

Added in PUBLIC1. They belong to PrimeVue above (same licence text, Copyright (c) 2018-2025 PrimeTek, per the files of both packages).

## DOMPurify 3.4.17 ((MPL-2.0 OR Apache-2.0)), the HTML sanitizer of the UI and the app

Added in PUBLIC1. Author per package metadata: Dr.-Ing. Mario Heiderich, Cure53. The package is dual-licensed (`MPL-2.0 OR Apache-2.0`); iPath uses it under the
Apache License 2.0, whose text is printed in this file (see jsQR below). The package's own `LICENSE` (Apache-2.0) and `LICENSE-MPL` files carry no copyright line.

## markdown-it 15.0.3 (MIT), with mdurl 2.1.0, linkify-it 6.1.0 (MIT), uc.micro 3.0.0 and punycode.js 2.3.1 (MIT) and entities 8.1.0 (BSD-2-Clause)

Added in PUBLIC1. The licence files of the packages, unchanged. Copyright lines: markdown-it, Vitaly Puzrin and Alex Kocharin (2014); mdurl, the same (2015);
linkify-it, Vitaly Puzrin (2015); uc.micro and punycode.js, Mathias Bynens; entities, Felix Böhm.

### markdown-it

```
Copyright (c) 2014 Vitaly Puzrin, Alex Kocharin.

Permission is hereby granted, free of charge, to any person
obtaining a copy of this software and associated documentation
files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use,
copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following
conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES
OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT
HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR
OTHER DEALINGS IN THE SOFTWARE.
```

### mdurl (also states the licence of the Joyent node.js `url` code that `parse()` is based on)

```
Copyright (c) 2015 Vitaly Puzrin, Alex Kocharin.

Permission is hereby granted, free of charge, to any person
obtaining a copy of this software and associated documentation
files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use,
copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following
conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES
OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT
HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR
OTHER DEALINGS IN THE SOFTWARE.

--------------------------------------------------------------------------------

.parse() is based on Joyent's node.js `url` code:

Copyright Joyent, Inc. and other Node contributors. All rights reserved.
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to
deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or
sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
IN THE SOFTWARE.
```

### linkify-it

```
Copyright (c) 2015 Vitaly Puzrin.

Permission is hereby granted, free of charge, to any person
obtaining a copy of this software and associated documentation
files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use,
copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following
conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES
OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT
HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR
OTHER DEALINGS IN THE SOFTWARE.
```

### uc.micro

```
Copyright Mathias Bynens <https://mathiasbynens.be/>

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### punycode.js

```
Copyright Mathias Bynens <https://mathiasbynens.be/>

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### entities 8.1.0 (BSD-2-Clause)

```
Copyright (c) Felix Böhm
All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.

Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.

THIS IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS,
EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## ICD-O codes and titles (World Health Organization), loaded from the server's value-set folder

```
From K1c on, iPath ships no ICD-O data: the code lists and titles (ICD-O-3 and ICD-O-4, (c) World Health Organization) are read at startup from the
FHIR files in the folder named by `ValueSets:Folder`, which the operator keeps outside the repository. The server stores codes only. The two notices
below describe the earlier hand-written lists and are kept for the licence record; the files are gone.
```

## ICD-O-3 topography codes (World Health Organization), formerly in `ui/src/questionnaires/topography.ts`

```
The body-site codes (C00-C80) follow the International Classification of Diseases for Oncology, third edition
(ICD-O-3), © World Health Organization. The site names and the region names in iPath are short English labels for about 80 sites, subsites
and 15 regions (many equal or shorten the WHO titles); they are not a reproduction of the full classification. ICD-O-3 itself is published by WHO;
for the official codes and titles see https://www.who.int/standards/classifications/other-classifications/international-classification-of-diseases-for-oncology
```

## ICD-O-3 morphology codes (World Health Organization), formerly in `ui/src/questionnaires/morphology.ts`

```
The morphology codes (four digits, a slash and a behaviour digit, e.g. 8140/3) follow the International Classification of Diseases for
Oncology, third edition (ICD-O-3), (c) World Health Organization. The titles in iPath are short English labels for about sixty common
entities (many equal or shorten the WHO titles); they are not a reproduction of the full classification. The server stores the codes only.
ICD-O-3 itself is published by WHO; for the official codes and titles see
https://www.who.int/standards/classifications/other-classifications/international-classification-of-diseases-for-oncology
```

## The server's NuGet packages (the `iPath.Api` image and the experimental `iPath.Similarity` sidecar)

Added in PUBLIC1. The list is the resolved package graph of `src/iPath.Api` and `src/iPath.Similarity` after `dotnet restore` (SDK 10.0.404, `~/.nuget/packages`); licence expression and copyright are
copied from each package's `.nuspec`. A blank copyright cell means the nuspec states none. It includes build-time and analyzer packages that may not reach the published output (Roslyn, Mono.TextTemplating,
Humanizer, from `WolverineFx.RuntimeCompilation` and the EF Core design package); which of them are published was not checked. The standard texts of MIT, Apache-2.0 and BSD-3-Clause are printed elsewhere in this file;
the packages that ship their own licence file are named below.

**Microsoft packages (48):** `Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore*`, `Microsoft.Extensions.*`, `Microsoft.Data.Sqlite*`, `Microsoft.CodeAnalysis*`, `Microsoft.OpenApi`, `Microsoft.Bcl.*`, `Microsoft.Build.Framework`, `Microsoft.VisualStudio.SolutionPersistence`, `System.CodeDom`, `System.Composition*`, `System.Security.Cryptography.Pkcs`: MIT, "© Microsoft Corporation. All rights reserved." (nuspec). The .NET runtime of the base image is not covered here.

| Package | Version | Licence (nuspec) | Copyright (nuspec) | Used by |
|---|---|---|---|---|
| AngleSharp | 1.7.2 | MIT | Copyright 2013-2026, AngleSharp. | Api |
| AngleSharp.Css | 1.0.2 | MIT | (none stated; authors: AngleSharp.Css) | Api |
| AWSSDK.Core | 4.0.102.6 | Apache-2.0 | (none stated; authors: Amazon Web Services) | Api |
| AWSSDK.S3 | 4.0.103.4 | Apache-2.0 | (none stated; authors: Amazon Web Services) | Api |
| BouncyCastle.Cryptography | 2.7.0 | MIT | Copyright © Legion of the Bouncy Castle Inc. 2000-2026 | Api |
| Cronos | 0.11.0 | MIT | Copyright © 2016–2025 Hangfire OÜ. | Api |
| EFCore.NamingConventions | 10.0.1 | Apache-2.0 | Copyright 2023 © Shay Rojansky | Api |
| FastExpressionCompiler | 5.4.1 | MIT | Copyright © 2016-2026 Maksim Volkau | Api |
| Google.Apis | 1.78.0 | Apache-2.0 | Copyright 2021 Google LLC | Api |
| Google.Apis.Auth | 1.78.0 | Apache-2.0 | Copyright 2021 Google LLC | Api |
| Google.Apis.Core | 1.78.0 | Apache-2.0 | Copyright 2021 Google LLC | Api |
| Google.Apis.Drive.v3 | 1.78.0.4327 | Apache-2.0 | Copyright 2026 Google LLC | Api |
| HtmlSanitizer | 9.2.1039 | MIT | Copyright 2013-2026 Michael Ganss | Api |
| Humanizer.Core | 2.14.1 | MIT | Copyright (c) .NET Foundation and Contributors | Api |
| ImTools | 4.0.0 | MIT | Copyright © 2016-2022 Maksim Volkau | Api |
| JasperFx | 2.96.2 | MIT | (none stated; authors: Jeremy D. Miller,Jaedyn Tonee) | Api |
| JasperFx.Events | 2.96.2 | MIT | (none stated; authors: Jeremy D. Miller,Jaedyn Tonee) | Api |
| JasperFx.RuntimeCompiler | 5.0.1 | MIT | (none stated; authors: Jeremy D. Miller,Jaedyn Tonee) | Api |
| JasperFx.SourceGenerator | 2.96.2 | MIT | (none stated; authors: Jeremy D. Miller,Jaedyn Tonee) | Api |
| Magick.NET-Q8-AnyCPU | 14.17.2 | Apache-2.0 | Copyright 2013-2026 Dirk Lemstra | Api |
| Magick.NET.Core | 14.17.2 | Apache-2.0 | Copyright 2013-2026 Dirk Lemstra | Api |
| MailKit | 4.18.2 | MIT | .NET Foundation and Contributors | Api |
| MimeKit | 4.18.2 | MIT | .NET Foundation and Contributors | Api |
| Mono.TextTemplating | 3.0.0 | MIT | (none stated; authors: Mikayla Hutchinson) | Api |
| MySqlConnector | 2.6.2 | MIT | Copyright 2016–2026 Bradley Grainger | Api |
| NewId | 4.0.1 | Apache-2.0 | Copyright 2007-2019 Chris Patterson | Api |
| Newtonsoft.Json | 13.0.4 | MIT | Copyright © James Newton-King 2008 | Api |
| Npgsql | 10.0.4 | PostgreSQL | Copyright 2025 © The Npgsql Development Team | Api,Similarity |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL | Copyright 2025 © The Npgsql Development Team | Api |
| OpenTelemetry | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| OpenTelemetry.Api | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| OpenTelemetry.Api.ProviderBuilderExtensions | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| OpenTelemetry.Exporter.OpenTelemetryProtocol | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| OpenTelemetry.Extensions.Hosting | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| OpenTelemetry.Instrumentation.AspNetCore | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| OpenTelemetry.Instrumentation.Http | 1.20.1 | Apache-2.0 | Copyright The OpenTelemetry Authors | Api |
| Polly.Core | 8.4.2 | BSD-3-Clause | Copyright (c) 2024, App vNext | Similarity |
| Polly.Core | 8.6.5 | BSD-3-Clause | Copyright (c) 2015-2025, App vNext | Api |
| Polly.Extensions | 8.4.2 | BSD-3-Clause | Copyright (c) 2024, App vNext | Similarity |
| Polly.RateLimiting | 8.4.2 | BSD-3-Clause | Copyright (c) 2024, App vNext | Similarity |
| Serilog | 4.3.0 | Apache-2.0 | Copyright © Serilog Contributors | Api |
| Serilog.AspNetCore | 10.0.0 | Apache-2.0 | (none stated; authors: Microsoft,Serilog Contributors) | Api |
| Serilog.Extensions.Hosting | 10.0.0 | Apache-2.0 | (none stated; authors: Microsoft,Serilog Contributors) | Api |
| Serilog.Extensions.Logging | 10.0.0 | Apache-2.0 | (none stated; authors: Microsoft,Serilog Contributors) | Api |
| Serilog.Formatting.Compact | 3.0.0 | Apache-2.0 | (none stated; authors: Serilog Contributors) | Api |
| Serilog.Settings.Configuration | 10.0.0 | Apache-2.0 | (none stated; authors: Serilog Contributors) | Api |
| Serilog.Sinks.Console | 6.1.1 | Apache-2.0 | (none stated; authors: Serilog Contributors) | Api |
| Serilog.Sinks.Debug | 3.0.0 | Apache-2.0 | (none stated; authors: Serilog Contributors) | Api |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 | (none stated; authors: Serilog Contributors) | Api |
| Spectre.Console | 0.55.0 | MIT | Patrik Svensson, Phil Scott, Nils Andresen, Cédric Luthi | Api |
| Spectre.Console.Ansi | 0.55.0 | MIT | Patrik Svensson, Phil Scott, Nils Andresen, Cédric Luthi | Api |
| sqlite-vec | 0.1.7-alpha.2.1 | MIT | (none stated; authors: Alex Garcia) | Similarity |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.13 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | Api,Similarity |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | Api,Similarity |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.13 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | Api,Similarity |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.13 | Apache-2.0 | Copyright 2014-2024 SourceGear, LLC | Api,Similarity |
| System.Linq.Dynamic.Core | 1.7.4 | Apache-2.0 | Copyright © ZZZ Projects | Api |
| Weasel.Core | 9.47.1 | MIT | (none stated; authors: Jeremy D. Miller,Babu Annamalai,Oskar Du) | Api |
| Weasel.EntityFrameworkCore | 9.47.1 | MIT | (none stated; authors: Jeremy D. Miller,Babu Annamalai,Oskar Du) | Api |
| WolverineFx | 6.59.1 | MIT | (none stated; authors: Jeremy D. Miller,Babu Annamalai,Jaedyn T) | Api |
| WolverineFx.EntityFrameworkCore | 6.59.1 | MIT | (none stated; authors: Jeremy D. Miller, Mark Warpool) | Api |
| WolverineFx.RDBMS | 6.59.1 | MIT | (none stated; authors: Jeremy D. Miller,Babu Annamalai,Jaedyn T) | Api |
| WolverineFx.RuntimeCompilation | 6.59.1 | MIT | (none stated; authors: Jeremy D. Miller,Babu Annamalai,Jaedyn T) | Api |

#### Licence and notice files that the packages ship

These texts are copied unchanged from the package folders (line endings normalised to LF; BOM removed).

**BouncyCastle.Cryptography 2.7.0 (MIT)**, package file `LICENSE.md`:

```
MIT License (https://opensource.org/licenses/MIT)

Copyright (c) 2000-2026 The Legion of the Bouncy Castle Inc. (https://www.bouncycastle.org).
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sub license, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions: The above copyright notice and this
permission notice shall be included in all copies or substantial portions of the Software.

**THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.**
```

**Cronos 0.11.0 (MIT)**, package file `LICENSE` (the nuspec says "Copyright © 2016–2025 Hangfire OÜ."):

```
The MIT License (MIT)

Copyright (c) 2017 Hangfire OÜ

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

**FastExpressionCompiler 5.4.1 (MIT)**, package file `LICENSE/LICENSE`:

```
The MIT License (MIT)

Copyright (c) 2016-2026 Maksim Volkau

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

**ImTools 4.0.0 (MIT)**, package file `LICENSE.txt`:

```
MIT License

Copyright (c) 2017 Maksim Volkau

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

**Mono.TextTemplating 3.0.0 (MIT)**, package file `LICENSE.txt/LICENSE`:

```
Mono.TextTemplating is licensed under the MIT license:

Copyright (c) 2009-2011 Novell, Inc. (http://www.novell.com)
Copyright (c) 2011-2016 Xamarin Inc. (http://www.xamarin.com)
Copyright (c) Microsoft Corp. (http://www.microsoft.com)
Copyright (c) The contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

**Newtonsoft.Json 13.0.4 (MIT)**, package file `LICENSE.md` (the nuspec says "Copyright © James Newton-King 2008"):

```
The MIT License (MIT)

Copyright (c) 2007 James Newton-King

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

**Polly.Core 8.6.5 (BSD-3-Clause)**, package file `LICENSE` (Polly.Core 8.4.2, used by the experimental sidecar, ships no licence file; it is the same BSD-3-Clause licence with the nuspec line "Copyright (c) 2024, App vNext"):

```
BSD 3-Clause License

Copyright (c) 2015-2025, App vNext

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

**OpenTelemetry packages 1.20.1 (Apache-2.0)** (OpenTelemetry, .Api, .Api.ProviderBuilderExtensions, .Exporter.OpenTelemetryProtocol, .Extensions.Hosting, .Instrumentation.AspNetCore, .Instrumentation.Http): each package carries `LICENSE.TXT`, the Apache License 2.0
(the same text as printed elsewhere in this file, plus its appendix; "Copyright The OpenTelemetry Authors" in the nuspecs). The first five also carry `THIRD-PARTY-NOTICES.TXT` (identical in all of them), which reads:

```
OpenTelemetry .NET uses third-party libraries or other resources that may be
distributed under licenses different than the OpenTelemetry .NET software.

The attached notices are provided for information only.

License notice for .NET
-------------------------------

The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

License notice for gRPC for .NET (https://github.com/grpc/grpc-dotnet)
----------------------------------------------------------------------------------------------

Copyright 2019 The gRPC Authors

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```

**Magick.NET-Q8-AnyCPU 14.17.2 (Apache-2.0)** (with Magick.NET.Core 14.17.2, same licence and "Copyright 2013-2026 Dirk Lemstra" in the nuspec) bundles native ImageMagick 7.1.2-32 (ImageMagick License) and the libraries it is built from. The package's `Notice.txt` (428,101 bytes, in the package root; SHA-256 `38037a04466c03f8698907dc1b79e6e6d7813c9cf021439b4547cf99469df751`) carries the notices of all of them (Magick.NET itself, ImageMagick, and 37 bundled libraries such as aom, cairo, freetype, glib, libheif, libjpeg-turbo, libpng, libtiff, libwebp, libxml2, zlib, zstd). It is reproduced unchanged in **[licenses/Magick.NET-Notice.txt](licenses/Magick.NET-Notice.txt)** (not inlined here because of its size; `.gitattributes` keeps it byte for byte) and travels with every binary distribution: the publish of `iPath.Api` copies `THIRD-PARTY-NOTICES.md` and the `licenses/` folder next to `iPath.Api.dll` (target `IncludeLicenceNotices` in `src/iPath.Api/iPath.Api.csproj`; the `Dockerfile` copies both into its build stage). The NuGet package itself does not copy `Notice.txt` to the publish output.

**Npgsql 10.0.4 and Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4 (PostgreSQL licence)**: the packages ship no licence file (their nuspecs say "Copyright 2025 © The Npgsql Development Team"). The text is the `LICENSE` of the repository at the tag
`v10.0.4`, which is also the commit each package names in its nuspec (github.com/npgsql/npgsql, commit a445c040bf90b22e8921c4a079549c6ce154c9e3, and github.com/npgsql/efcore.pg, commit fe1109ecf52646ed6fc718a9a233353ef2e7baf9);
fetched verbatim. The `LICENSE` of `efcore.pg` is the same text with the first line "Copyright (c) 2002-2021, Npgsql".

```
Copyright (c) 2002-2025, Npgsql

Permission to use, copy, modify, and distribute this software and its
documentation for any purpose, without fee, and without a written agreement
is hereby granted, provided that the above copyright notice and this
paragraph and the following two paragraphs appear in all copies.

IN NO EVENT SHALL NPGSQL BE LIABLE TO ANY PARTY FOR DIRECT, INDIRECT,
SPECIAL, INCIDENTAL, OR CONSEQUENTIAL DAMAGES, INCLUDING LOST PROFITS,
ARISING OUT OF THE USE OF THIS SOFTWARE AND ITS DOCUMENTATION, EVEN IF
Npgsql HAS BEEN ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

NPGSQL SPECIFICALLY DISCLAIMS ANY WARRANTIES, INCLUDING, BUT NOT LIMITED
TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR
PURPOSE. THE SOFTWARE PROVIDED HEREUNDER IS ON AN "AS IS" BASIS, AND Npgsql
HAS NO OBLIGATIONS TO PROVIDE MAINTENANCE, SUPPORT, UPDATES, ENHANCEMENTS,
OR MODIFICATIONS.
```

**Test-only packages are not listed** (xunit.v3, NSubstitute, FluentAssertions 7.x (Apache-2.0), Testcontainers, Microsoft.AspNetCore.Mvc.Testing, and so on).

## The mobile app (apps/mobile), shipped in the Android APK

Four parts reach the app's web bundle or its Android project besides what `ui/` already lists (Vue, vue-router, vue-i18n, OpenSeadragon, geotiff-tilesource, DOMPurify, markdown-it):

### jsQR 1.4.0 (Apache-2.0), the QR decoder of the in-app scanner (no Google scanner)

Copyright Cosmo Wolfe. Licensed under the Apache License 2.0; the licence text of the package:

```
Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "{}"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright {yyyy} {name of copyright owner}

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```

### Capacitor 8.6.2 (MIT): @capacitor/core, @capacitor/android

```
MIT License

Copyright (c) 2017-present Drifty Co.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### @capacitor/app 8.1.2 (MIT), app lifecycle events (Android)

Its `LICENSE` names another copyright line than the two packages above, so it has its own entry:

```
Copyright 2020-present Ionic
https://ionic.io

MIT License

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### @aparajita/capacitor-secure-storage 8.0.1 (MIT), Keystore (Android) and Keychain (iOS) storage for the device token

```
Copyright 2020-present Aparajita Fishman

MIT License

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### @capacitor-community/sqlite 8.1.1 (MIT), the encrypted offline database of the app (Android and iOS)

```
MIT License

Copyright (c) 2020-2024 Quéau Jean Pierre

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### SQLCipher for Android (net.zetetic:sqlcipher-android 4.17.0), pulled in by @capacitor-community/sqlite (Android)

SQLCipher Community Edition by Zetetic LLC, "available under a BSD-style license" (the licence named in the artifact's pom: https://www.zetetic.net/sqlcipher/license/). The artifact is an AAR with the Java
classes `net.zetetic.database.*` and the native library `libsqlcipher.so` for arm64-v8a, armeabi-v7a, x86 and x86_64. Zetetic's licence page states that the Community Edition "requires attribution and
reproduction of license grants in the application interface and/or materials", in "an about or licensing screen in the application, in the product documentation on a website linked from the application, but
[in] a user accessible location". The text below is that page's `SQLCIPHER_COMMUNITY_EDITION_LICENSE.txt` (https://www.zetetic.net/sqlcipher/license/SQLCIPHER_COMMUNITY_EDITION_LICENSE.txt, fetched verbatim).
The `LICENSE` files of the source at the tag v4.17.0 carry the same terms with the copyright line "Copyright (c) 2008-2023, ZETETIC LLC" (github.com/sqlcipher/sqlcipher-android, the Android wrapper) and
"Copyright (c) 2025, ZETETIC LLC" (github.com/sqlcipher/sqlcipher, the core at the commit the tag pins).

```
Copyright (c) 2008-2026, ZETETIC, LLC
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:
    * Redistributions of source code must retain the above copyright
      notice, this list of conditions and the following disclaimer.
    * Redistributions in binary form must reproduce the above copyright
      notice, this list of conditions and the following disclaimer in the
      documentation and/or other materials provided with the distribution.
    * Neither the name of the ZETETIC LLC nor the
      names of its contributors may be used to endorse or promote products
      derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY ZETETIC LLC ''AS IS'' AND ANY
EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL ZETETIC LLC BE LIABLE FOR ANY
DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

What `libsqlcipher.so` contains besides SQLCipher (checked in the library of the AAR: the embedded source paths and its dynamic dependencies, which are only libc, libm, libdl and liblog; no OpenSSL is linked):

- **SQLite** (version string 3.53.3 in the library): public domain. "The author disclaims copyright to this source code. In place of a legal notice, here is a blessing: May you do good and not evil.
  May you find forgiveness for yourself and forgive others. May you share freely, never taking more than you give." (SQLite's own wording; the SQLCipher repository's `SQLITE_LICENSE.md` repeats it.)
- **LibTomCrypt** (the crypto provider of this build: AES, SHA-1/2, HMAC, PBKDF2 sources are in the library), from the SQLCipher fork github.com/sqlcipher/libtomcrypt at the commit pinned by the tag
  (476a9579ae94f32b9ea9e2747bfb04b302370259). Its `LICENSE` file, verbatim:

```
LibTomCrypt is licensed under DUAL licensing terms.

Choose and use the license of your needs.

[LICENSE #1]

LibTomCrypt is public domain.  As should all quality software be.

Tom St Denis

[/LICENSE #1]

[LICENSE #2]

            DO WHAT THE FUCK YOU WANT TO PUBLIC LICENSE
                    Version 2, December 2004

 Copyright (C) 2004 Sam Hocevar <sam@hocevar.net>

 Everyone is permitted to copy and distribute verbatim or modified
 copies of this license document, and changing it is allowed as long
 as the name is changed.

            DO WHAT THE FUCK YOU WANT TO PUBLIC LICENSE
   TERMS AND CONDITIONS FOR COPYING, DISTRIBUTION AND MODIFICATION

  0. You just DO WHAT THE FUCK YOU WANT TO. 

[/LICENSE #2]
```

The iOS build (later) uses the SQLCipher pod of the same plugin; its notices are to be checked when that build exists.

Also in the Android build of the plugin (Apache-2.0, AndroidX): androidx.security:security-crypto, androidx.room, androidx.biometric, androidx.sqlite; versions and texts in the section on the Android libraries resolved by Gradle below.

### @aparajita/capacitor-biometric-auth 10.0.0 (MIT), the optional app lock

Its Android build uses androidx.biometric 1.1.0, androidx.appcompat and com.google.android.material 1.13.0 (Apache-2.0).

```
Copyright 2020-present Aparajita Fishman

MIT License

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### @capacitor/filesystem 8.1.5 (MIT), the encrypted image files

```
MIT License

Copyright (c) 2025 Ionic

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### @capacitor/local-notifications 8.3.1 (MIT), system notifications while the app runs

```
Copyright 2020-present Ionic
https://ionic.io

MIT License

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### @capacitor/push-notifications 8.1.3 (MIT), the push registration token of the app (PUSH1)

```
Copyright 2020-present Ionic
https://ionic.io

MIT License

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

**Push (PUSH1):** the plugin pulls `com.google.firebase:firebase-messaging:25.0.1` and its transitive Firebase and Google Play services modules into every release APK, with or without `google-services.json`; the app now also declares `firebase-messaging` itself. The Gradle plugin `com.google.gms:google-services:4.4.4` (Apache-2.0) is used at build time only and is not in the APK. The list was regenerated for PUSH1 (78 to 120 modules; the 42 new ones are in the tables below). **Seven of the new modules are not open source:** their poms name the "Android Software Development Kit License" (https://developer.android.com/studio/terms.html), see "Google Play services modules under the Android SDK Licence" below. The server needs no new package for push (it signs the OAuth assertion with the framework's own RSA and calls Google over HTTP).

### Android libraries resolved by Gradle for the release APK (Apache-2.0, BSD-3-Clause, and the Android SDK Licence for seven Google Play services modules)

The list below is the output of `./gradlew :app:dependencies --configuration releaseRuntimeClasspath` for `apps/mobile/android` (Gradle 8.14.3, Android Gradle Plugin 8.13.0, after `npm ci`, with the Gradle
cache of the APK build image): 120 Maven modules, whose versions are the ones the build resolves (not the ones a library asks for). The licence of each module is the one named in its `.pom`; the texts
are taken from the artifacts where they carry one and otherwise from the upstream repository at the matching tag (named per entry). The capacitor plugins themselves (MIT) have their own entries above.
Test-only artifacts (junit, espresso) are not in the APK and not listed.

**Apache License 2.0, the text of the AndroidX artifacts.** Every Apache-2.0 module below is licensed under this text. It is the file `META-INF/androidx/core/core/LICENSE.txt` of `core-1.17.0.aar`
(byte-identical in the AARs of activity, activity-ktx, coordinatorlayout, core-ktx, core-splashscreen, core-viewtree, dynamicanimation, graphics-shapes, profileinstaller and webkit), and it is also the
`META-INF/LICENSE` of `gradle-wrapper.jar` (see the end of this section):

```

                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS
```

#### AndroidX (Apache-2.0), copyright The Android Open Source Project

The poms name "The Android Open Source Project" as organization and developer. `androidx.security:security-crypto` 1.1.0-alpha06 is an alpha release (it wraps the key in the Android Keystore).

| Module | Version |
|---|---|
| `androidx.activity:activity` | 1.11.0 |
| `androidx.activity:activity-ktx` | 1.11.0 |
| `androidx.annotation:annotation` | 1.8.1 |
| `androidx.annotation:annotation-experimental` | 1.4.1 |
| `androidx.annotation:annotation-jvm` | 1.8.1 |
| `androidx.appcompat:appcompat` | 1.7.1 |
| `androidx.appcompat:appcompat-resources` | 1.7.1 |
| `androidx.arch.core:core-common` | 2.2.0 |
| `androidx.arch.core:core-runtime` | 2.2.0 |
| `androidx.biometric:biometric` | 1.1.0 |
| `androidx.cardview:cardview` | 1.0.0 |
| `androidx.collection:collection` | 1.4.2 |
| `androidx.collection:collection-jvm` | 1.4.2 |
| `androidx.concurrent:concurrent-futures` | 1.1.0 |
| `androidx.constraintlayout:constraintlayout` | 2.1.0 |
| `androidx.constraintlayout:constraintlayout-core` | 1.0.0 |
| `androidx.coordinatorlayout:coordinatorlayout` | 1.3.0 |
| `androidx.core:core` | 1.17.0 |
| `androidx.core:core-ktx` | 1.17.0 |
| `androidx.core:core-splashscreen` | 1.2.0 |
| `androidx.core:core-viewtree` | 1.0.0 |
| `androidx.cursoradapter:cursoradapter` | 1.0.0 |
| `androidx.customview:customview` | 1.1.0 |
| `androidx.datastore:datastore` | 1.1.7 |
| `androidx.datastore:datastore-android` | 1.1.7 |
| `androidx.datastore:datastore-core` | 1.1.7 |
| `androidx.datastore:datastore-core-android` | 1.1.7 |
| `androidx.datastore:datastore-core-okio` | 1.1.7 |
| `androidx.datastore:datastore-core-okio-jvm` | 1.1.7 |
| `androidx.datastore:datastore-preferences` | 1.1.7 |
| `androidx.datastore:datastore-preferences-android` | 1.1.7 |
| `androidx.datastore:datastore-preferences-core` | 1.1.7 |
| `androidx.datastore:datastore-preferences-core-android` | 1.1.7 |
| `androidx.datastore:datastore-preferences-proto` | 1.1.7 |
| `androidx.documentfile:documentfile` | 1.0.0 |
| `androidx.drawerlayout:drawerlayout` | 1.1.1 |
| `androidx.dynamicanimation:dynamicanimation` | 1.1.0 |
| `androidx.emoji2:emoji2` | 1.3.0 |
| `androidx.emoji2:emoji2-views-helper` | 1.3.0 |
| `androidx.fragment:fragment` | 1.8.9 |
| `androidx.graphics:graphics-shapes` | 1.0.1 |
| `androidx.graphics:graphics-shapes-android` | 1.0.1 |
| `androidx.interpolator:interpolator` | 1.0.0 |
| `androidx.legacy:legacy-support-core-utils` | 1.0.0 |
| `androidx.lifecycle:lifecycle-common` | 2.6.2 |
| `androidx.lifecycle:lifecycle-livedata` | 2.6.2 |
| `androidx.lifecycle:lifecycle-livedata-core` | 2.6.2 |
| `androidx.lifecycle:lifecycle-process` | 2.6.2 |
| `androidx.lifecycle:lifecycle-runtime` | 2.6.2 |
| `androidx.lifecycle:lifecycle-runtime-ktx` | 2.6.2 |
| `androidx.lifecycle:lifecycle-viewmodel` | 2.6.2 |
| `androidx.lifecycle:lifecycle-viewmodel-ktx` | 2.6.2 |
| `androidx.lifecycle:lifecycle-viewmodel-savedstate` | 2.6.2 |
| `androidx.loader:loader` | 1.0.0 |
| `androidx.localbroadcastmanager:localbroadcastmanager` | 1.0.0 |
| `androidx.print:print` | 1.0.0 |
| `androidx.profileinstaller:profileinstaller` | 1.4.0 |
| `androidx.recyclerview:recyclerview` | 1.2.1 |
| `androidx.resourceinspection:resourceinspection-annotation` | 1.0.1 |
| `androidx.room:room-common` | 2.6.1 |
| `androidx.room:room-runtime` | 2.6.1 |
| `androidx.savedstate:savedstate` | 1.2.1 |
| `androidx.savedstate:savedstate-ktx` | 1.2.1 |
| `androidx.security:security-crypto` | 1.1.0-alpha06 |
| `androidx.sqlite:sqlite` | 2.4.0 |
| `androidx.sqlite:sqlite-framework` | 2.4.0 |
| `androidx.startup:startup-runtime` | 1.1.1 |
| `androidx.tracing:tracing` | 1.2.0 |
| `androidx.transition:transition` | 1.5.0 |
| `androidx.vectordrawable:vectordrawable` | 1.1.0 |
| `androidx.vectordrawable:vectordrawable-animated` | 1.1.0 |
| `androidx.versionedparcelable:versionedparcelable` | 1.1.1 |
| `androidx.viewpager2:viewpager2` | 1.0.0 |
| `androidx.viewpager:viewpager` | 1.0.0 |
| `androidx.webkit:webkit` | 1.14.0 |

`androidx.datastore:datastore-preferences-external-protobuf` 1.1.7 (repackaged protobuf-lite inside DataStore, from the Android Open Source Project): its pom names **BSD-3-Clause**, not Apache-2.0. The licence text and the copyright line of that repackaged code have not been checked in the artifact yet; the text of the BSD-3-Clause licence of the protobuf runtime (Copyright 2008 Google Inc.) is given for the shaded copy in Tink below and applies in the same form. Open item before a public release.

#### Material Components for Android 1.13.0 (Apache-2.0)

`com.google.android.material:material` 1.13.0: licence Apache-2.0 in the pom, developer "The Android Open Source Project", project https://github.com/material-components/material-components-android.
Licence text: the Apache License 2.0 above.

#### Google libraries (Apache-2.0)

| Module | Version | Copyright (from the sources of that version) |
|---|---|---|
| `com.google.crypto.tink:tink-android` | 1.8.0 | Copyright Google Inc. (e.g. "Copyright 2017 Google Inc."), https://github.com/tink-crypto/tink-java |
| `com.google.code.gson:gson` | 2.8.9 | Copyright (C) 2008 Google Inc. |
| `com.google.errorprone:error_prone_annotations` | 2.26.0 | Copyright 2015 The Error Prone Authors. |
| `com.google.guava:listenablefuture` | 1.0 | Copyright (C) 2007 The Guava Authors (its own pom names no licence; its parent `guava-parent` 26.0-android names "The Apache Software License, Version 2.0") |
| `com.google.android.datatransport:transport-api` | 3.1.0 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.android.datatransport:transport-backend-cct` | 3.1.9 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.android.datatransport:transport-runtime` | 3.1.9 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-annotations` | 17.0.0 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-common` | 22.0.1 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-components` | 19.0.0 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-datatransport` | 18.2.0 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-encoders`, `firebase-encoders-json`, `firebase-encoders-proto` | 17.0.0 / 18.0.0 / 16.0.0 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-installations` | 18.0.0 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-installations-interop` | 17.1.1 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked) |
| `com.google.firebase:firebase-messaging` | 25.0.1 | Google LLC (the pom names the project github.com/firebase/firebase-android-sdk; the copyright line in the sources of that version has not been checked); Firebase Cloud Messaging client, used by the push notification service of the app |

Licence text: the Apache License 2.0 above. `tink-android` is pulled in by `androidx.security:security-crypto` (and brings `gson`); the resolved dependency tree has **no separate protobuf-javalite**: Tink's jar
carries its own shaded copy of the protobuf lite runtime (package `com.google.crypto.tink.shaded.protobuf`, 361 entries in the jar), built from protobuf-javalite 3.19.6 according to the build files of
tink-java at the tag v1.8.0 (`com.google.protobuf:protobuf-javalite:3.19.6`). The licence of that protobuf code is BSD-3-Clause, `LICENSE` of github.com/protocolbuffers/protobuf at the tag v3.19.6, verbatim:

```
Copyright 2008 Google Inc.  All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

    * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
    * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
    * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Code generated by the Protocol Buffer compiler is owned by the owner
of the input file used when generating it.  This code is not
standalone and requires a support library to be linked with it.  This
support library is itself covered by the above license.
```

#### JetBrains libraries (Apache-2.0)

| Module | Version | Copyright |
|---|---|---|
| `org.jetbrains.kotlin:kotlin-stdlib` | 2.2.20 | Copyright 2010-2024 JetBrains s.r.o. and Kotlin Programming Language contributors (header of the sources of that version) |
| `org.jetbrains.kotlin:kotlin-stdlib-jdk7`, `kotlin-stdlib-jdk8` | 1.8.22 | the same holder (empty compatibility artifacts that point to kotlin-stdlib) |
| `org.jetbrains.kotlin:kotlin-bom` | 1.8.22 | a bill of materials, no code |
| `org.jetbrains.kotlinx:kotlinx-coroutines-core`, `-core-jvm`, `-android` (and `kotlinx-coroutines-bom`) | 1.10.2 | Copyright 2000-2020 JetBrains s.r.o. and Kotlin Programming Language contributors (`LICENSE.txt` at the tag 1.10.2 of github.com/Kotlin/kotlinx.coroutines) |
| `org.jetbrains.kotlin:kotlin-android-extensions-runtime`, `kotlin-parcelize-runtime` | 1.9.22 | JetBrains s.r.o. (pom: Kotlin Team, JetBrains; copyright line in the sources not checked) |
| `org.jetbrains.kotlinx:kotlinx-coroutines-play-services` | 1.10.2 | the same holder as kotlinx-coroutines-core |
| `org.jetbrains:annotations` | 23.0.0 | Copyright 2000-2021 JetBrains s.r.o. (header of the sources of that version) |

Licence text: the Apache License 2.0 above.

#### Square and JSR-330 (Apache-2.0)

| Module | Version | Copyright |
|---|---|---|
| `com.squareup.okio:okio`, `okio-jvm` | 3.4.0 | Square, Inc. (pom developer; github.com/square/okio; copyright line in the sources not checked), pulled in by DataStore |
| `javax.inject:javax.inject` | 1 | the JSR-330 (atinject) authors, pom names Apache-2.0, code.google.com/p/atinject; copyright line not checked |

Licence text: the Apache License 2.0 above.

#### Google Play services modules under the Android SDK Licence (proprietary, not open source)

These seven modules come with `firebase-messaging` (they let the app register with Google's push service). Their poms name the **Android Software Development Kit License**, https://developer.android.com/studio/terms.html, a Google licence that is **not** an open-source licence. Its terms (what an app may include, redistribute or change) are Google's and are not carried in this file; they have not been reviewed by the project. Because iPath is published as open source, the project decides before the first public release whether the published app keeps push (and with it these modules) or builds a variant without them; building without `google-services.json` does not remove them (the code is in every release APK, push is only off).

| Module | Version |
|---|---|
| `com.google.android.gms:play-services-base` | 18.1.0 |
| `com.google.android.gms:play-services-basement` | 18.3.0 |
| `com.google.android.gms:play-services-cloud-messaging` | 17.2.0 |
| `com.google.android.gms:play-services-stats` | 17.0.2 |
| `com.google.android.gms:play-services-tasks` | 18.1.0 |
| `com.google.firebase:firebase-iid-interop` | 17.1.0 |
| `com.google.firebase:firebase-measurement-connector` | 19.0.0 |

#### JSpecify 1.0.0 (Apache-2.0)

`org.jspecify:jspecify` 1.0.0: Copyright 2018-2020 The JSpecify Authors (header of the sources of that version); licence text: the Apache License 2.0 above.

#### Ionic ion-android-filesystem 1.1.1 (MIT)

`io.ionic.libs:ionfilesystem-android` 1: the file access library of `@capacitor/filesystem` (Android). Its pom names only the URL of its licence file
(https://github.com/ionic-team/ion-android-filesystem/blob/main/LICENSE) and "Ionic" as developer. The text below is that `LICENSE` at the tag 1.1.1:

```
MIT License

Copyright (c) 2025 Ionic

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

#### Apache Cordova Android framework 14.0.1 (Apache-2.0)

`org.apache.cordova:framework` 14.0.1, used by Capacitor's Cordova compatibility layer (`capacitor-cordova-android-plugins`). Licence text: the Apache License 2.0 above. The project's `NOTICE`
at the tag 14.0.1 (https://github.com/apache/cordova-android), which Apache-2.0 section 4(d) asks to be carried along:

```
Apache Cordova
Copyright 2015-2020 The Apache Software Foundation

This product includes software developed at
The Apache Software Foundation (http://www.apache.org/).
```

#### gradle-wrapper.jar (Apache-2.0), a binary in the repository, not part of the APK

`apps/mobile/android/gradle/wrapper/gradle-wrapper.jar` is the Gradle Wrapper (Gradle 8.14.3 is the distribution named in `gradle-wrapper.properties`), part of the Gradle build tool (manifest: "Implementation-Title: Gradle Wrapper"; no copyright line is stated in the jar). The jar carries its licence
as `META-INF/LICENSE`: the Apache License 2.0, in the same text as reproduced at the top of this section (the files differ only by one trailing empty line). The wrapper jar is a build tool; it is not packaged into the APK.

### sql.js 1.17.0 (MIT), development and tests only (in-memory SQLite of the browser stand-in), not part of the APK

```
MIT license
===========

Copyright (c) 2017 sql.js authors (see AUTHORS)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.



# Some portions of the Makefile taken from:
Copyright 2017 Ryusei Yamaguchi

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Slide converter (`apps/slide-converter`)

The converter is its own application, released apart from the server (MIT, like this repository). It has two kinds of third-party software.

**Inside the converter's installer** (code that travels with it):

- **Photino.NET 4.0.16** and **Photino.Native** (Apache-2.0), https://github.com/tryphotino/photino.NET: the window around the HTML page. The Apache-2.0 text is at https://www.apache.org/licenses/LICENSE-2.0.
- **WebView2Loader.dll** (Microsoft, from the Microsoft Edge WebView2 SDK, delivered inside Photino.Native for Windows): the small loader that finds the WebView2 runtime of the PC. Terms: the Microsoft WebView2 SDK licence (https://aka.ms/webview2). It is redistributed here only inside Photino.Native's Windows package; read the licence that comes with the WebView2 SDK before you redistribute an installer. The WebView2 runtime itself is not shipped: the PC has it or the app points to Microsoft's download page.
- **Velopack 1.2.161** (MIT, © Velopack Ltd), https://github.com/velopack/velopack: installer and update hooks.
- **System.Security.Cryptography.ProtectedData 10.0.15** (MIT, © .NET Foundation and Contributors), https://github.com/dotnet/runtime: Windows DPAPI, keeps the upload link protected for the current user while an upload is open (CONV3).
- **The .NET runtime** (MIT, © .NET Foundation and contributors), self-contained in the installer, as for the other .NET parts of iPath.
- **A standard sRGB colour profile** (480 bytes of data, `src/SlideConverter.Core/Dicom/srgb.icc`), written by **Little CMS** (MIT, https://www.littlecms.com): the converter writes it into every DICOM file (the scanner's own colour profile is not carried). No Little CMS code is in the converter.

**Downloaded by the user's own PC at first start, not part of this repository and not part of the installer.** The converter starts each of them as a separate program and talks to it by command line and files only; the exact files, sizes and SHA-256 checksums are pinned in `apps/slide-converter/src/SlideConverter.App/engines.json`.
The converter's setup screen shows the licence and the source of each part. Nothing below is linked into the converter.

| Part | Version | Licence | Source |
|---|---|---|---|
| libvips (Windows build "vips-dev-x64-all") | 8.19.0 | LGPL-2.1-or-later | https://github.com/libvips/libvips, build: https://github.com/libvips/build-win64-mxe |
| OpenSlide (inside that build) | 4.0.1 | LGPL-2.1 | https://github.com/openslide/openslide |
| fftw (inside that build, not used by the converter) | n/a | **GPL-2.0-or-later** | https://www.fftw.org |
| Bio-Formats (`bioformats_package.jar`) | 8.5.0 | **GPL-2.0** | https://github.com/ome/bioformats |
| Eclipse Temurin JRE (Java 21, Windows x64) | 21.0.13.1+2 | GPL-2.0 with Classpath Exception | https://adoptium.net |

The two GPL entries are why the pieces are downloaded and run as separate programs instead of being bundled. **This reading is the maintainers' own, not legal advice**; ask a lawyer if you redistribute the converter together with these parts.
The "all" bundle of libvips holds many more libraries than those named here, **and some of them may be GPL as fftw is (for example poppler, if it is in the bundle); that was not checked**. The converter runs the bundle as a separate program only and never links it, but the list above is therefore not complete for that download.
The packages that libvips, OpenSlide and Bio-Formats themselves contain have their own notices inside those downloads.
