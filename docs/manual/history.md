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

## After 2006

TODO (Kurt): Please write two or three sentences about the years after the thesis: who ran the servers, the move of the project to SourceForge and what happened there, and the dates you want to name.

The iPath 2 code was developed further after 2006. Its changelog ends with support for PHP 8 (version 2.2.0).

## The new iPath

The platform you are reading about is a **new implementation**. It keeps the groups, the cases and the comments. It adds things that were not possible in 2006:

- whole slide images, with the [Slide Converter](slide-converter.md),
- questionnaires,
- a modern web application and an app for Android phones (see [The mobile app](user/mobile-app.md)).

TODO (Kurt): Please say in one sentence why you started the new version and when. Also confirm the licence name that you want the manual to state for the new iPath.

## Sources

- K. Brauchli, *Telemedicine for improving access to health care in resource-constrained areas: from individual diagnosis to strengthening health systems*. Inaugural dissertation, University of Basel, 2006. Open access in the university's repository (edoc), DOI 10.5451/unibas-004379854.
- K. Brauchli and M. Oberholzer, "The iPath telemedicine platform", *Journal of Telemedicine and Telecare* 11 (Suppl 2), 2005, pages S3 to S7.
