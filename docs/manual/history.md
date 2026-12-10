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

The iPath 2 code was developed further as well. Its changelog ends with support for PHP 8 (version 2.2.0).

## The iPath Telemedicine Network (from 2017)

The platform was first hosted at the University of Basel. After about ten years it moved to the server of a software company in Basel. The company gave the server space, the administration and the IT support for free. Then it decided to limit its help to the technical operation and hosting, and to stop looking after the users and the content.

A group of long-standing users and consultants therefore started a non-profit company, the **iPath Telemedicine Network gGmbH** (a German "gemeinnützige GmbH"). It was founded on **29 May 2017**. Its own [website](https://www.ipathnetwork.org/) went online in April 2018 ([news post](https://www.ipathnetwork.org/single-post/2018/04/16/2018-information-about-the-new-organizing-institution-wwwipathnetworkorg)).

The company gives the platform an independent legal body. It can take donations, and it looks after the users and groups. Its [aims](https://www.ipathnetwork.org/kopie-von-what-is-ipath) are:

- to run and maintain the iPath platform for diagnosis, research and exchange between medical fields,
- to support patient care in countries and regions with too few doctors, above all through consultations,
- to support the training of medical staff by electronic media,
- to take doctors from low-income countries into international research and societies.

What happened in these years:

- Volunteer pathologists of the network have supported hospitals in **Afghanistan** since 2010. In an interview in 2025 one of them reports about 25,000 cases from one city in fifteen years ([HCM Magazin](https://www.hcm-magazin.de/aktuelles/2025/25-jahre-telemedizin-auch-im-krisenkontext-1.html)). Other long-running groups are in Tanzania and Cambodia, and there are open forums for histopathology, cytology and other fields.
- **Teaching** goes on: case discussions, lectures and quizzes (see above).
- Articles about the network appeared in German journals, for example in the *Deutsche Medizinische Wochenschrift* (2018) and in a German pathology journal (2022, on telepathology in northern Afghanistan). The network lists its [publications](https://www.ipathnetwork.org/kopie-von-open-forum-links) on its website.
- Today the platform has about 6,000 active users in more than 250 groups. Most of them work in low-income countries.

TODO (Kurt): Please check this section. The facts come from the public pages of the network and from the two articles linked above. Please add or correct: the dates and the people who ran the servers between 2006 and 2017, the SourceForge years, what happened from 2023, and the numbers you want to name. I did not write about the contract with a new hosting partner, and I did not name any person.

## The new iPath

The platform you are reading about is a **new implementation**. It keeps the groups, the cases and the comments. It adds things that were not possible in 2006:

- whole slide images, with the [Slide Converter](slide-converter.md),
- questionnaires,
- a modern web application and an app for Android phones (see [The mobile app](user/mobile-app.md)).

TODO (Kurt): Please say in one or two sentences why you started the new iPath and when, and how it relates to the iPath network and its platform. Also confirm the licence name that you want the manual to state.

## Sources

- The public website of the iPath Telemedicine Network (pages "What is iPath" and "How iPath works", the teaching and project posts of 2017, the news post of 16 April 2018, the donation page with the aims of the company, and the publications page). Also an interview in HCM Magazin, 2025, and the statistics on the platform's own start page.
- K. Brauchli, *Telemedicine for improving access to health care in resource-constrained areas: from individual diagnosis to strengthening health systems*. Inaugural dissertation, University of Basel, 2006. Open access in the university's repository (edoc), DOI 10.5451/unibas-004379854.
- K. Brauchli and M. Oberholzer, "The iPath telemedicine platform", *Journal of Telemedicine and Telecare* 11 (Suppl 2), 2005, pages S3 to S7.
