// ACCT1: the country list of the profile. The ISO 3166-1 alpha-2 codes are listed here (249, plain code, no data file); the names come from the browser
// (`Intl.DisplayNames`) in the language of the page. What is stored stays a plain name, as the imported users have it (the old iPath's country list
// stored the English name): picking a country stores its English name. A value already stored is shown as it is, in the page's language when it is a
// known name or code, and is never rewritten unless the person picks another country.
const CODES = (
  'AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ '
  + 'DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT '
  + 'JE JM JO JP KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ '
  + 'NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ '
  + 'TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW'
).split(' ');

export interface CountryOption {
  code: string;
  // In the language of the page (what the person sees and types).
  name: string;
  // What is stored when it is picked.
  english: string;
}

export const COUNTRY_CODE_COUNT = CODES.length;

function names(locale: string): Intl.DisplayNames {
  return new Intl.DisplayNames([locale], { type: 'region' });
}

// The English name that is stored, fixed for the few countries whose `Intl.DisplayNames` output differs between engines and versions (so the stored value does
// not depend on the browser): the name the old iPath's country list used, or the short modern one. The other spellings still count as the same country when read.
const PINNED_ENGLISH: Readonly<Record<string, { english: string; aliases: readonly string[] }>> = {
  TR: { english: 'Turkey', aliases: ['Türkiye'] },
  CZ: { english: 'Czech Republic', aliases: ['Czechia'] },
  MM: { english: 'Myanmar', aliases: ['Myanmar (Burma)', 'Burma'] },
};

export function countryOptions(locale: string): CountryOption[] {
  const local = names(locale);
  const english = names('en');
  const collator = new Intl.Collator(locale);
  return CODES.map((code) => ({ code, name: local.of(code) ?? code, english: PINNED_ENGLISH[code]?.english ?? english.of(code) ?? code }))
    .sort((a, b) => collator.compare(a.name, b.name));
}

// Lower case and without accents, so "turkiye" finds "Türkiye" and a stored "SWITZERLAND" is still Switzerland.
const fold = (text: string): string => text.normalize('NFD').replace(/\p{M}/gu, '').trim().toLocaleLowerCase('en');

function find(text: string, options: readonly CountryOption[]): CountryOption | null {
  const key = fold(text);
  if (!key) return null;
  return options.find((o) => fold(o.name) === key)
    ?? options.find((o) => fold(o.english) === key)
    ?? options.find((o) => PINNED_ENGLISH[o.code]?.aliases.some((a) => fold(a) === key))
    ?? options.find((o) => o.code.toLowerCase() === key)
    ?? null;
}

// What the field shows for a stored value: the page-language name of a known country (stored as a name, in any of the two languages, or as a code), else the
// stored text itself.
export function displayCountry(stored: string | null | undefined, options: readonly CountryOption[]): string {
  if (!stored) return '';
  return find(stored, options)?.name ?? stored;
}

// What a typed text means: the country it names (a name in the page's language or in English, or a code), or null when it names none.
export function pickCountry(text: string, options: readonly CountryOption[]): CountryOption | null {
  return find(text, options);
}
