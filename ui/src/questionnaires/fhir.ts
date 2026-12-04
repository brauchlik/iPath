// The parts of FHIR R4 Questionnaire and QuestionnaireResponse that the admin pages and the text helper read.
export interface FhirCoding {
  system?: string;
  code?: string;
  display?: string;
}

export interface QuestionnaireItem {
  linkId: string;
  text?: string;
  type?: string;
  repeats?: boolean;
  item?: QuestionnaireItem[];
}

export interface FhirQuestionnaire {
  resourceType: 'Questionnaire';
  id?: string;
  title?: string;
  item?: QuestionnaireItem[];
  [key: string]: unknown;
}

export interface ResponseAnswer {
  valueString?: string;
  valueBoolean?: boolean;
  valueInteger?: number;
  valueDecimal?: number;
  valueDate?: string;
  valueDateTime?: string;
  valueTime?: string;
  valueUri?: string;
  valueCoding?: FhirCoding;
  valueQuantity?: { value?: number; unit?: string; code?: string };
  valueAttachment?: { title?: string; url?: string };
  valueReference?: { display?: string; reference?: string };
  item?: ResponseItem[];
}

export interface ResponseItem {
  linkId: string;
  text?: string;
  answer?: ResponseAnswer[];
  item?: ResponseItem[];
}

export interface QuestionnaireResponse {
  resourceType?: 'QuestionnaireResponse';
  item?: ResponseItem[];
}

// Every item of the form, depth first, groups included.
export function allItems(questionnaire: Pick<FhirQuestionnaire, 'item'> | null | undefined): QuestionnaireItem[] {
  const out: QuestionnaireItem[] = [];
  const walk = (items: QuestionnaireItem[] | undefined) => {
    for (const item of items ?? []) {
      out.push(item);
      walk(item.item);
    }
  };
  walk(questionnaire?.item);
  return out;
}
