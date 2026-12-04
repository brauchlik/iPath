import { ref } from 'vue';
import { setPictureDiagnostics, type PictureDiagnostics, type PictureProblem } from '@ui/api/transport';

// Test builds only (MOB7B): services.ts imports this file only where __DEBUG_TOOLS__ is true, so the production bundle has neither this code nor its words.
// A picture that cannot be shown says why on its tile, and the settings screen keeps the last reason. The words name a class and a status code and nothing
// else: no address, path, id or token.
export const describePictureProblem = (problem: PictureProblem): string => {
  switch (problem.reason) {
    case 'noAddress': return 'no address';
    case 'address': return 'address refused';
    case 'http': return `HTTP ${problem.status ?? '?'}`;
    case 'cache': return 'cache';
    case 'notAPicture': return 'not a picture';
    case 'other': return 'error';
    default: return 'network error';
  }
};

// The reason of the last attempt, and the number of attempts when there was a retry: "HTTP 504, 2 attempts".
export const describeAttempts = (problem: PictureProblem, attempts: number): string => (attempts > 1 ? `${describePictureProblem(problem)}, ${attempts} attempts` : describePictureProblem(problem));

export const lastPictureError = ref<string | null>(null);

export function installPictureDiagnostics(): void {
  const diagnostics: PictureDiagnostics = {
    record: (problem) => { lastPictureError.value = describePictureProblem(problem); },
    describe: describeAttempts,
  };
  setPictureDiagnostics(diagnostics);
}
