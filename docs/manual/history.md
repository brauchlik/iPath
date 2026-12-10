# A short history of iPath

> **Draft.** Lines marked `TODO (Kurt)` are open questions. The facts up to 2006 come from the PhD thesis listed at the end. The later years are only outlined.

iPath is more than twenty years old. This page tells where it comes from. You do not need it to use iPath.

## Before iPath: point to point (1990s)

In the mid 1990s the Department of Pathology at the University of Basel (Switzerland) worked on telepathology. A pathologist in a small hospital could show a frozen section to a colleague far away. These systems linked two places only. Each place needed special hardware and special software.

## 2000 and 2001: an open platform on the web

In 2000 the team decided to replace the point-to-point system. The new system should work in a normal web browser. Any interested pathologist should be able to join, without buying or installing anything special. No product on the market did this.

The first server was an old desktop PC at the end of 2000. In 2001 the software was released to everyone as **free, open source software**. It was called **iPath**, short for *Internet Pathology Suite*. The first version was a set of PHP pages. It was a proof of concept.

## 2001 to 2006: from Basel to the world

In 2001 a hospital on the **Solomon Islands** asked for help with pathology diagnoses. The Internet there was slow and often down. The team did not build a second, simpler system for such places. They used the same platform for all partners. Soon other projects joined:

- Cambodia (2001): telepathology for a hospital.
- South Africa, Transkei (from 2002): teledermatology.
- Ukraine (from 2003): consultations in perinatal medicine. iPath was translated into Ukrainian in 2004. A separate server went online in Ukraine in 2006.

The idea stayed the same all the time: **a closed group of people who present cases and comment on them**. A moderator lets people join a group. Experts write their opinion as comments, and everyone in the group can follow the discussion. The web was the main way in. A simple email interface helped where the Internet was weak.

The platform also moved to a bigger server in 2002. By April 2006 the server in Basel had over 1,200 registered users in over 100 groups. They had shared more than 8,000 cases with more than 55,000 images and more than 14,000 comments.

## 2005 and 2006: iPath 2

The first version had grown slow. Its data and its screens were mixed in the code. In early 2005 the team started a **new version, iPath 2**. It has a clear programming interface and independent modules, so that other people can add features without touching the core. It runs on MySQL or PostgreSQL. The user interface was available in about ten languages.

The work was part of a PhD thesis at the University of Basel, finished in 2006.

## After 2006: a network of groups

The iPath 2 software went on running and growing. The platform became a network of communities and groups, and it was used for far more than pathology. By the 2020s the network describes itself as active in about 32 countries, for consultation, teaching and research.

Teaching stayed a main use. Since 2016, for example, a weekly teaching session combined a group call with an iPath presentation. Trainees from several countries took part. There were three kinds of sessions: a lecture on one topic, a discussion of prepared cases, and a quiz. Tumor boards also began to meet as video conferences, with the cases already in iPath before the meeting. New projects continued, for example telecytology for a mission hospital in Tanzania, from 2017.

A group of long-standing users and consultants started a non-profit company, the **iPath Telemedicine Network gGmbH** (Germany), so that the service would continue in the future. The company that had hosted the platform until then announced that it would stop hosting it.

In January 2023 the network announced the next step. The iPath 2 software (last version 2.1.15) could not be updated any more and had to be written again. The announcement describes **iPath 3.0**, a new version with a new hosting partner. The groups were asked to agree to the move.

TODO (Kurt): Please check these paragraphs. They come from the public website of the network (News, "What is iPath", and "Update iPath 3.0" of 29 January 2023). Please add what you want the manual to say about: who ran the servers between 2006 and 2023, the SourceForge years, and what the network and its hosting partner decided afterwards. I did not write about the terms of the cooperation agreement (use of group data), because it is not mine to describe.

The iPath 2 code was developed further as well. Its changelog ends with support for PHP 8 (version 2.2.0).

## The new iPath

The platform you are reading about is a **new implementation**. It keeps the groups, the cases and the comments. It adds things that were not possible in 2006:

- whole slide images, with the [Slide Converter](slide-converter.md),
- questionnaires,
- a modern web application and an app for Android phones (see [The mobile app](user/mobile-app.md)).

TODO (Kurt): Please say in one or two sentences how the new iPath relates to "iPath 3.0" of the network, why you started it and when. Also confirm the licence name that you want the manual to state.

## Sources

- The public website of the iPath Telemedicine Network (pages "What is iPath" and "How iPath works", the teaching and project posts of 2017, and the news post "Update iPath 3.0" of 29 January 2023).
- K. Brauchli, *Telemedicine for improving access to health care in resource-constrained areas: from individual diagnosis to strengthening health systems*. Inaugural dissertation, University of Basel, 2006. Open access in the university's repository (edoc), DOI 10.5451/unibas-004379854.
- K. Brauchli and M. Oberholzer, "The iPath telemedicine platform", *Journal of Telemedicine and Telecare* 11 (Suppl 2), 2005, pages S3 to S7.
