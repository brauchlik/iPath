import { describe, expect, it, vi } from 'vitest';
import { consumeLinkParams, takeLinkFragment } from '../../src/account/linkFragment';

const userId = '01a19164-7391-77ca-bb94-be89f47efc70';
const token = 'CfDJ8Ezo%2BEbf25s0ny%3D%3D';

function fakeHistory() {
  return { state: { position: 1 }, replaceState: vi.fn() };
}

describe('takeLinkFragment', () => {
  it('takeLinkFragment_ConfirmLink_RemovesTheFragmentAndKeepsTheParameters', () => {
    const history = fakeHistory();

    takeLinkFragment({ pathname: '/account/confirm-email', search: '', hash: `#userId=${userId}&token=${token}` }, history);

    expect(history.replaceState).toHaveBeenCalledOnce();
    expect(history.replaceState).toHaveBeenCalledWith({ position: 1 }, '', '/account/confirm-email');
    expect(consumeLinkParams()).toEqual({ userId, token: decodeURIComponent(token) });
  });

  it('takeLinkFragment_Consumed_SecondReadGetsNothing', () => {
    takeLinkFragment({ pathname: '/account/confirm-email', search: '', hash: `#userId=${userId}&token=x` }, fakeHistory());

    consumeLinkParams();

    expect(consumeLinkParams()).toBeNull();
  });

  it('takeLinkFragment_UserIdNotAGuid_RemovesTheFragmentButGivesNothing', () => {
    const history = fakeHistory();

    takeLinkFragment({ pathname: '/account/confirm-email', search: '', hash: '#userId=42&token=abc' }, history);

    expect(history.replaceState).toHaveBeenCalledWith({ position: 1 }, '', '/account/confirm-email');
    expect(consumeLinkParams()).toBeNull();
  });

  it('takeLinkFragment_TokenOnAnotherPage_StillRemoved', () => {
    const history = fakeHistory();

    takeLinkFragment({ pathname: '/account/reset-password', search: '?a=1', hash: `#userId=${userId}&token=abc` }, history);

    expect(history.replaceState).toHaveBeenCalledWith({ position: 1 }, '', '/account/reset-password?a=1');
    consumeLinkParams();
  });

  it('takeLinkFragment_UploadLinkTicket_RemovedFromTheAddressAndNeverKept', () => {
    const history = fakeHistory();

    takeLinkFragment({ pathname: '/upload', search: '', hash: '#ipu_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG' }, history);

    expect(history.replaceState).toHaveBeenCalledOnce();
    expect(history.replaceState).toHaveBeenCalledWith({ position: 1 }, '', '/upload');
    expect(consumeLinkParams()).toBeNull();
  });

  it('takeLinkFragment_NoToken_LeavesTheAddressAlone', () => {
    const history = fakeHistory();

    takeLinkFragment({ pathname: '/', search: '', hash: '#news' }, history);

    expect(history.replaceState).not.toHaveBeenCalled();
    expect(consumeLinkParams()).toBeNull();
  });
});
