// The most important open-source projects iPath stands on, in ONE place (ABOUT1, cut to a few boxes in ABOUT2): the About page shows them, and the
// app screen "Open-source licences" (#79) can reuse the same list or show the full notices. Data only, no logic. Names and licences are not
// translated; the line "what we use it for" is an i18n key. The complete list of every package, with the licence texts, is THIRD-PARTY-NOTICES.md.
// Licence and project link come from the package metadata (nuspec, package.json), from THIRD-PARTY-NOTICES.md and, for the two platform projects
// that are no package (.NET, PostgreSQL), from the licence page of the project itself (github.com/dotnet/runtime LICENSE.TXT, postgresql.org/about/licence).
// `packages` names the package-manager packages a box stands for (tests/unit/openSource.test.ts checks they exist in Directory.Packages.props,
// ui/package.json or apps/mobile/package.json); a box that is no package has none. `icon` is a name of OpenSourceIcon.vue.
// `logo` (ABOUT3, optional) is the file name of the project's own logo in src/assets/oss/. A logo is here only when the project's own page allows it to
// identify the project in a credits list, or the owner of iPath decided to show it (source and terms: THIRD-PARTY-NOTICES.md, "Project logos"); every other box keeps `icon`.
// `logoNatural`: a small raster logo (OpenSeadragon, 70x80) is shown at its own size or smaller, never enlarged, instead of the 50 px of the others.

export type OpenSourceIconName = 'server' | 'database' | 'workflow' | 'component' | 'zoom-in' | 'clipboard-list';

export interface OpenSourceEntry {
  name: string;
  licence: string;
  url: string;
  use: string;
  icon: OpenSourceIconName;
  logo?: string;
  logoNatural?: boolean;
  packages: readonly string[];
}

export const openSourceEntries: readonly OpenSourceEntry[] = [
  { name: '.NET / ASP.NET Core', licence: 'MIT', url: 'https://dotnet.microsoft.com/', use: 'shell.about.oss.use.dotnet', icon: 'server', logo: 'dotnet.svg', packages: [] },
  { name: 'PostgreSQL', licence: 'PostgreSQL licence', url: 'https://www.postgresql.org/', use: 'shell.about.oss.use.postgresql', icon: 'database', logo: 'postgresql.svg', packages: [] },
  { name: 'Wolverine', licence: 'MIT', url: 'https://github.com/jasperfx/wolverine', use: 'shell.about.oss.use.wolverine', icon: 'workflow', logo: 'wolverine.png', packages: ['WolverineFx', 'WolverineFx.EntityFrameworkCore', 'WolverineFx.RuntimeCompilation'] },
  { name: 'Vue', licence: 'MIT', url: 'https://vuejs.org/', use: 'shell.about.oss.use.vue', icon: 'component', logo: 'vue.svg', packages: ['vue'] },
  { name: 'OpenSeadragon', licence: 'BSD-3-Clause', url: 'https://openseadragon.github.io/', use: 'shell.about.oss.use.openseadragon', icon: 'zoom-in', logo: 'openseadragon.png', logoNatural: true, packages: ['openseadragon'] },
  { name: 'LHC-Forms', licence: 'NLM/LHNCBC licence (BSD-based)', url: 'https://github.com/lhncbc/lforms', use: 'shell.about.oss.use.lforms', icon: 'clipboard-list', packages: [] },
];
