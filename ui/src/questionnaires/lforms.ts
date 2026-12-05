import type { FhirQuestionnaire, QuestionnaireResponse } from './fhir';

// LHC-Forms 44.3.0, vendored unchanged in public/vendor (see THIRD-PARTY-NOTICES.md): no CDN, no sibling folder. Loaded only when
// a page shows a form, as plain scripts in this order (zone.js must patch the browser before the Angular element starts), then
// polled until lformsFHIR has added LForms.FHIR.R4. Once loaded, zone.js stays patched into the page's timers and events.
const base = `${import.meta.env.BASE_URL}vendor/lforms-44.3.0/`;
const readyTimeoutMs = 15_000;

export interface LFormsApi {
  Util: {
    addFormToPage(form: FhirQuestionnaire | unknown, element: string | HTMLElement, options?: Record<string, unknown>): Promise<void>;
    getFormFHIRData(type: 'QuestionnaireResponse', version: 'R4', element: string | HTMLElement): QuestionnaireResponse;
    convertFHIRQuestionnaireToLForms(questionnaire: FhirQuestionnaire, version: 'R4'): unknown;
    mergeFHIRDataIntoLForms(type: 'QuestionnaireResponse', data: QuestionnaireResponse, form: unknown, version: 'R4'): unknown;
  };
  FHIR?: { R4?: unknown };
  // The class behind every form on the page (LHC-Forms 44.3.0 exports it); its prototype is where the skip logic's coding comparison lives.
  LFormsData?: { prototype?: object };
}

declare global {
  interface Window {
    LForms?: LFormsApi;
  }
}

let loading: Promise<LFormsApi> | null = null;

export function loadLForms(): Promise<LFormsApi> {
  loading ??= load().catch((error: unknown) => {
    loading = null;
    throw error;
  });
  return loading;
}

async function load(): Promise<LFormsApi> {
  addStyles(`${base}styles.css`);
  await addScript(`${base}assets/lib/zone.min.js`);
  await addScript(`${base}lhc-forms.js`);
  await addScript(`${base}fhir/R4/lformsFHIR.min.js`);
  const deadline = Date.now() + readyTimeoutMs;
  while (!window.LForms?.Util || !window.LForms.FHIR?.R4) {
    if (Date.now() > deadline) throw new Error('LHC-Forms did not finish loading.');
    await new Promise((resolve) => setTimeout(resolve, 100));
  }

  guardLFormsData(window.LForms);
  return window.LForms;
}

function addStyles(href: string) {
  if (document.querySelector(`link[data-lforms]`)) return;
  const link = document.createElement('link');
  link.rel = 'stylesheet';
  link.href = href;
  link.dataset.lforms = '';
  document.head.append(link);
}

function addScript(src: string): Promise<void> {
  const existing = document.querySelector<HTMLScriptElement>(`script[src="${src}"]`);
  if (existing?.dataset.loaded) return Promise.resolve();
  return new Promise((resolve, reject) => {
    const script = existing ?? document.createElement('script');
    script.addEventListener('load', () => {
      script.dataset.loaded = '1';
      resolve();
    }, { once: true });
    script.addEventListener('error', () => reject(new Error(`Could not load ${src}`)), { once: true });
    if (!existing) {
      script.src = src;
      document.body.append(script);
    }
  });
}

type CodingOwner = { _codingsEqual?: (a: unknown, b: unknown) => boolean; __ipathCodingGuard?: boolean };

// LHC-Forms 44.3.0 compares codings without a null check (_codingsEqual dereferences .system). Whenever a skip-logic condition has no usable
// trigger value (an enableWhen answerString on a choice item converts to a trigger whose value is null) and its source item holds an answer,
// the comparison throws. That happens while the form is first drawn once stored answers are merged in, and while a multi-select answer with
// sub-items settles; the form then does not appear, or its dependent items never open. A null equals no trigger, so false is the right answer;
// the next real change evaluates again. Ported from iPath.NET lhcformsJsInterop.js. Patches the function on `owner` once.
export function guardCodingsEqual(owner: CodingOwner | null | undefined): boolean {
  if (!owner || typeof owner._codingsEqual !== 'function') return false;
  if (owner.__ipathCodingGuard) return true;
  const original = owner._codingsEqual;
  owner._codingsEqual = function guarded(this: unknown, a: unknown, b: unknown) {
    return a == null || b == null ? false : original.call(this, a, b);
  };
  owner.__ipathCodingGuard = true;
  return true;
}

// The patch goes on the class every form is built from, as soon as LHC-Forms is loaded: before the first form is drawn (the form's own element
// does not exist yet while its first skip-logic pass runs, so the patch cannot wait for it). False when this LHC-Forms does not offer the class.
export function guardLFormsData(lforms: Pick<LFormsApi, 'LFormsData'> | undefined): boolean {
  return guardCodingsEqual(lforms?.LFormsData?.prototype as CodingOwner | undefined);
}

// Fallback for an LHC-Forms that does not export the class: patch the form object of an element that is already on the page.
export async function guardCodingComparison(host: HTMLElement, attempts = 20): Promise<boolean> {
  for (let i = 0; i < attempts; i++) {
    const element = host.querySelector('wc-lhc-form') as (Element & { lhcFormData?: object }) | null;
    const form = element?.lhcFormData;
    if (form) {
      const owner = (Object.prototype.hasOwnProperty.call(form, '_codingsEqual') ? form : Object.getPrototypeOf(form)) as CodingOwner;
      return guardCodingsEqual(owner);
    }

    await new Promise((resolve) => setTimeout(resolve, 100));
  }

  return false;
}
