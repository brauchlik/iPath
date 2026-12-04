import { afterEach, describe, expect, it } from 'vitest';
import { pictureDiagnostics, setPictureDiagnostics, type PictureProblem } from '@ui/api/transport';
import { describeAttempts, describePictureProblem, installPictureDiagnostics, lastPictureError } from '../../src/diagnostics/pictureDiagnostics';

afterEach(() => {
  setPictureDiagnostics(null);
  lastPictureError.value = null;
});

describe('picture diagnostics of the test builds', () => {
  it.each([
    [{ reason: 'noAddress', status: null }, 'no address'],
    [{ reason: 'address', status: null }, 'address refused'],
    [{ reason: 'http', status: 403 }, 'HTTP 403'],
    [{ reason: 'network', status: null }, 'network error'],
    [{ reason: 'cache', status: null }, 'cache'],
    [{ reason: 'notAPicture', status: null }, 'not a picture'],
    [{ reason: 'other', status: null }, 'error'],
  ] as [PictureProblem, string][])('describe_%j_Is_%s', (problem, text) => {
    expect(describePictureProblem(problem)).toBe(text);
  });

  it('describeAttempts_NamesTheNumberOfAttemptsOnlyAfterARetry', () => {
    expect(describeAttempts({ reason: 'http', status: 504 }, 2)).toBe('HTTP 504, 2 attempts');
    expect(describeAttempts({ reason: 'address', status: null }, 1)).toBe('address refused');
  });

  it('record_KeepsTheLastReason_AndNothingElse', () => {
    expect(pictureDiagnostics()).toBeNull();
    installPictureDiagnostics();
    pictureDiagnostics()?.record({ reason: 'http', status: 502 });
    expect(lastPictureError.value).toBe('HTTP 502');
  });
});
