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

// LHC-Forms 44.3.0 still compares codings without a null check (_codingsEqual dereferences .system). While a multi-select answer
// with sub-items settles, the value can briefly hold a null, the skip logic throws and the dependent items never open. A null equals
// no trigger, so false is the right answer; the next real change evaluates again. Ported from iPath.NET lhcformsJsInterop.js.
export async function guardCodingComparison(host: HTMLElement, attempts = 20): Promise<boolean> {
  for (let i = 0; i < attempts; i++) {
    const element = host.querySelector('wc-lhc-form') as (Element & { lhcFormData?: object }) | null;
    const form = element?.lhcFormData;
    if (form) {
      const owner = (Object.prototype.hasOwnProperty.call(form, '_codingsEqual') ? form : Object.getPrototypeOf(form)) as {
        _codingsEqual?: (a: unknown, b: unknown) => boolean;
        __ipathCodingGuard?: boolean;
      };
      if (typeof owner?._codingsEqual !== 'function') return false;
      if (owner.__ipathCodingGuard) return true;
      const original = owner._codingsEqual;
      owner._codingsEqual = function guarded(this: unknown, a: unknown, b: unknown) {
        return a == null || b == null ? false : original.call(this, a, b);
      };
      owner.__ipathCodingGuard = true;
      return true;
    }

    await new Promise((resolve) => setTimeout(resolve, 100));
  }

  return false;
}
