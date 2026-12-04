import type { ApiResult } from '../api/http';
import { mismatchOf } from '../api/questionnaires';

// Mockup 16, checklist 8: a new version whose file has another FHIR id is refused first (409 Questionnaire.FhirIdMismatch); the
// dialog names both ids and "Import anyway" sends the same file again with importAnyway=true, which stores it under this id.
export type VersionStep =
  | { kind: 'added'; number: number; idRewritten: boolean }
  | { kind: 'mismatch'; fileId: string; fhirId: string }
  | { kind: 'failed'; result: ApiResult<unknown> };

export async function sendVersion(
  send: (importAnyway: boolean) => Promise<ApiResult<{ number: number; itemCount: number; idRewritten: boolean }>>,
  importAnyway = false,
): Promise<VersionStep> {
  const result = await send(importAnyway);
  if (result.ok) return { kind: 'added', number: result.data.number, idRewritten: result.data.idRewritten };
  const mismatch = importAnyway ? null : mismatchOf(result);
  return mismatch ? { kind: 'mismatch', ...mismatch } : { kind: 'failed', result };
}

// The id and title of a picked file, read in the browser to fill the New form (the server checks the file again on upload).
export async function peekQuestionnaire(file: Blob): Promise<{ id: string; title: string } | null> {
  try {
    const json = JSON.parse(await file.text()) as unknown;
    if (typeof json !== 'object' || json === null || (json as { resourceType?: unknown }).resourceType !== 'Questionnaire') return null;
    const { id, title } = json as { id?: unknown; title?: unknown };
    return { id: typeof id === 'string' ? id.toLowerCase() : '', title: typeof title === 'string' ? title : '' };
  } catch {
    return null;
  }
}
