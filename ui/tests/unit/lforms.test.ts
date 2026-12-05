// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { guardCodingComparison, guardCodingsEqual, guardLFormsData } from '../../src/questionnaires/lforms';

// EDITQ2: LHC-Forms 44.3.0's coding comparison throws on a null trigger. jsdom cannot run LHC-Forms, so this covers the patch itself; that the patch
// is in place before the first form is drawn (and that a form with stored answers then draws) was only shown in a real browser.
const original = function (this: unknown, a: { system?: string; code?: string }, b: { system?: string; code?: string }) {
  return a.system === b.system && a.code === b.code;
};

describe('the coding comparison guard', () => {
  it('nullOnEitherSide_IsNoMatch_InsteadOfThrowing', () => {
    const owner = { _codingsEqual: original as (a: unknown, b: unknown) => boolean };
    expect(() => owner._codingsEqual(null, { code: 'a' })).toThrow(TypeError);

    expect(guardCodingsEqual(owner)).toBe(true);
    expect(owner._codingsEqual(null, { code: 'a' })).toBe(false);
    expect(owner._codingsEqual({ code: 'a' }, undefined)).toBe(false);
  });

  it('realCodings_AreStillCompared', () => {
    const owner = { _codingsEqual: original as (a: unknown, b: unknown) => boolean };
    guardCodingsEqual(owner);

    expect(owner._codingsEqual({ system: 's', code: 'a' }, { system: 's', code: 'a' })).toBe(true);
    expect(owner._codingsEqual({ system: 's', code: 'a' }, { system: 's', code: 'b' })).toBe(false);
  });

  it('patchedTwice_WrapsOnce', () => {
    const owner = { _codingsEqual: original as (a: unknown, b: unknown) => boolean };
    guardCodingsEqual(owner);
    const first = owner._codingsEqual;

    expect(guardCodingsEqual(owner)).toBe(true);
    expect(owner._codingsEqual).toBe(first);
  });

  it('nothingToPatch_IsFalse', () => {
    expect(guardCodingsEqual(null)).toBe(false);
    expect(guardCodingsEqual({})).toBe(false);
    expect(guardLFormsData(undefined)).toBe(false);
    expect(guardLFormsData({})).toBe(false);
  });
});

describe('the guard on the class every form is built from', () => {
  it('patchesThePrototype_SoAFormNotYetOnThePageIsCovered', () => {
    const prototype = { _codingsEqual: original as (a: unknown, b: unknown) => boolean };
    const lforms = { LFormsData: { prototype } };

    expect(guardLFormsData(lforms)).toBe(true);
    expect(prototype._codingsEqual(null, { code: 'a' })).toBe(false);
  });
});

describe('the fallback on a form that is already on the page', () => {
  it('patchesTheFormObjectOfTheElement', async () => {
    const host = document.createElement('div');
    const element = document.createElement('wc-lhc-form') as HTMLElement & { lhcFormData?: object };
    const proto = { _codingsEqual: original as (a: unknown, b: unknown) => boolean };
    element.lhcFormData = Object.create(proto) as object;
    host.append(element);

    expect(await guardCodingComparison(host, 2)).toBe(true);
    expect(proto._codingsEqual(null, {})).toBe(false);
  });

  it('noElement_GivesUpAfterTheAttempts', async () => {
    expect(await guardCodingComparison(document.createElement('div'), 1)).toBe(false);
  });
});
