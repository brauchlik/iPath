import DOMPurify from 'dompurify';

// N11: an uploaded Questionnaire is admin content that every case author will see, so LhcForm renders only a cleaned copy.
//
// HTML: `rendering-xhtml` (the only HTML LHC-Forms shows) keeps text formatting, lists, tables and links to http(s) or mailto. No
// script, style, img, iframe, object, embed, form, svg or math; no attribute other than href, colspan and rowspan (no event handler,
// no style, so no url() loads; no class or id).
//
// Extensions: an ALLOWLIST of what LHC-Forms 44.3.0 needs to draw and check a form (Q2 review B1). Everything else is dropped, above
// all every loader: terminology servers (both spellings and the `terminology-server` alias), "externally defined" search URLs,
// launch contexts and source queries, observation extraction, CSS and Markdown. A new LHC-Forms version that reads a new extension
// gets nothing until it is added here (the sweep test lists every URL the bundle knows).
//
// Expressions (Q2 review B2): kept only as FHIRPath (`text/fhirpath`) without a `reference`; `application/x-fhir-query` and any other
// language fills answers into a URL that LHC-Forms fetches, so the whole extension is dropped (calculated, initial, answer, enableWhen,
// variable, target constraints).
//
// Item fields that would fetch: `answerValueSet` stays only when it points into the form (`#contained`); attachment urls only http(s).
const sd = 'http://hl7.org/fhir/StructureDefinition/';
const sdc = 'http://hl7.org/fhir/uv/sdc/StructureDefinition/sdc-questionnaire-';
const xhtml = `${sd}rendering-xhtml`;

const allowed = new Set([
  `${sd}entryFormat`, `${sd}itemWeight`, `${sd}maxDecimalPlaces`, `${sd}maxSize`, `${sd}maxValue`, `${sd}mimeType`, `${sd}minLength`,
  `${sd}minValue`, `${sd}ordinalValue`, `${sd}regex`, `${sd}questionnaire-answerRepeats`, `${sd}questionnaire-choiceOrientation`,
  `${sd}questionnaire-hidden`, `${sd}questionnaire-itemControl`, `${sd}questionnaire-maxOccurs`, `${sd}questionnaire-minOccurs`,
  `${sd}questionnaire-optionPrefix`, `${sd}questionnaire-ordinalValue`, `${sd}questionnaire-unit`, `${sd}questionnaire-unitOption`,
  'http://fhir.org/guides/argonaut-questionnaire/StructureDefinition/extension-score',
  'http://hl7.org/fhir/5.0/StructureDefinition/extension-ValueSet.expansion.contains.property',
  'http://hl7.org/fhir/5.0/StructureDefinition/extension-ValueSet.expansion.property',
  `${sdc}columnCount`, `${sdc}openLabel`, `${sdc}unitOpen`, `${sdc}unitSupplementalSystem`,
  xhtml,
]);

// Allowed only while every expression in them is plain FHIRPath.
const expressions = new Set([
  `${sd}variable`, `${sd}questionnaire-initialExpression`, `${sd}targetConstraint`,
  `${sdc}calculatedExpression`, `${sdc}initialExpression`, `${sdc}answerExpression`, `${sdc}enableWhenExpression`,
]);

export const allowedExtensions: ReadonlySet<string> = new Set([...allowed, ...expressions]);

const webOrMail = /^(?:https?:|mailto:)/i;
const web = /^https?:\/\//i;
const absolute = /^[a-z][a-z0-9+.-]*:/i;

const tags = ['b', 'strong', 'i', 'em', 'u', 's', 'sub', 'sup', 'small', 'br', 'p', 'div', 'span', 'ul', 'ol', 'li',
  'table', 'thead', 'tbody', 'tr', 'th', 'td', 'a', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'blockquote', 'code', 'pre', 'hr'];

export function sanitizeXhtml(html: string): string {
  return DOMPurify.sanitize(html, {
    ALLOWED_TAGS: tags,
    ALLOWED_ATTR: ['href', 'colspan', 'rowspan'],
    ALLOWED_URI_REGEXP: webOrMail,
    ALLOW_DATA_ATTR: false,
    ALLOW_ARIA_ATTR: false,
  });
}

type Json = null | boolean | number | string | Json[] | { [key: string]: Json };
type JsonObject = { [key: string]: Json };

const isObject = (value: Json | undefined): value is JsonObject => typeof value === 'object' && value !== null && !Array.isArray(value);

// A cleaned deep copy; the input is not changed.
export function sanitizeQuestionnaire<T>(questionnaire: T): T {
  return clean(questionnaire as Json, false) as T;
}

// nested: inside an allowed extension, whose sub-extensions have relative urls ("key", "expression").
function clean(value: Json, nested: boolean): Json {
  if (Array.isArray(value)) return value.map((v) => clean(v, nested));
  if (!isObject(value)) return value;
  const out: JsonObject = {};
  for (const [key, child] of Object.entries(value)) {
    // "__proto__" as an own JSON key would set the copy's prototype instead of a property (Q2 review S3).
    if (key === '__proto__') continue;
    const cleaned = (key === 'extension' || key === 'modifierExtension') && Array.isArray(child) ? cleanExtensions(child, nested) : clean(child, nested);
    Object.defineProperty(out, key, { value: cleaned, enumerable: true, writable: true, configurable: true });
  }

  if (typeof out.answerValueSet === 'string' && !out.answerValueSet.startsWith('#')) delete out.answerValueSet;

  // An attachment (an initial answer, an answer option) is shown as a link: its url must be a web address.
  for (const key of ['valueAttachment', 'initialAttachment']) {
    const attachment = out[key];
    if (isObject(attachment) && 'url' in attachment && !(typeof attachment.url === 'string' && web.test(attachment.url))) {
      delete attachment.url;
    }
  }

  return out;
}

function onlyFhirPath(value: Json): boolean {
  if (Array.isArray(value)) return value.every(onlyFhirPath);
  if (!isObject(value)) return true;
  for (const [key, child] of Object.entries(value)) {
    if (key === 'valueExpression') {
      if (!isObject(child) || child.language !== 'text/fhirpath' || 'reference' in child) return false;
    } else if (!onlyFhirPath(child)) {
      return false;
    }
  }

  return true;
}

function cleanExtensions(list: Json[], nested: boolean): Json[] {
  const kept: Json[] = [];
  for (const entry of list) {
    if (!isObject(entry)) continue;
    const url = typeof entry.url === 'string' ? entry.url : '';
    const relative = url !== '' && !absolute.test(url);
    if (!(allowedExtensions.has(url) || (nested && relative))) continue;
    if (!onlyFhirPath(entry)) continue;
    if (url === xhtml) {
      if (typeof entry.valueString === 'string') kept.push({ url, valueString: sanitizeXhtml(entry.valueString) });
      continue;
    }

    kept.push(clean(entry, true));
  }

  return kept;
}
