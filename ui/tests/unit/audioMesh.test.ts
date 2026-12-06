import { describe, expect, it } from 'vitest';
import { createAudioMesh, type PeerEvents, type PeerLike } from '../../src/rooms/audioMesh';

// AUDIO1: the mesh logic with a fake connection (no browser): who offers whom, glare avoided, candidates held until they can be used, cleanup.
class FakePeer implements PeerLike {
  log: string[] = [];
  closed = false;
  constructor(readonly id: string, readonly events: PeerEvents) {}
  createOffer = async () => { this.log.push('createOffer'); return `offer-of-${this.id}`; };
  acceptOffer = async (sdp: string) => { this.log.push(`acceptOffer:${sdp}`); return `answer-for-${this.id}`; };
  acceptAnswer = async (sdp: string) => { this.log.push(`acceptAnswer:${sdp}`); };
  addCandidate = async (c: string) => { this.log.push(`candidate:${c}`); };
  close = () => { this.closed = true; };
}

function setup() {
  const peers: FakePeer[] = [];
  const sent: string[] = [];
  const closedPeers: string[] = [];
  const failed: string[] = [];
  const streams: string[] = [];
  const mesh = createAudioMesh({
    newPeer: (id, events) => { const p = new FakePeer(id, events); peers.push(p); return p; },
    send: async (to, kind, data) => { sent.push(`${kind}>${to}:${data}`); },
    onStream: (id) => streams.push(id),
    onPeerClosed: (id) => closedPeers.push(id),
    onPeerFailed: (id) => failed.push(id),
  });
  const last = (id: string) => peers.filter((p) => p.id === id).at(-1)!;
  const settle = () => new Promise((r) => setTimeout(r, 0));
  return { mesh, peers, sent, closedPeers, failed, streams, last, settle };
}

describe('audioMesh', () => {
  it('connectTo_theNewcomer_offersToEveryMemberAlreadyInAndToNobodyElse', async () => {
    const t = setup();
    t.mesh.connectTo(['a', 'b']);
    await t.settle();
    expect(t.sent).toEqual(['offer>a:offer-of-a', 'offer>b:offer-of-b']);
    expect(t.mesh.peers()).toEqual(['a', 'b']);
  });

  it('connectTo_noOneIn_offersNothing', async () => {
    const t = setup();
    t.mesh.connectTo([]);
    await t.settle();
    expect(t.sent).toEqual([]);
  });

  it('handleSignal_anOffer_isAnsweredAndNeverOffersBack_noGlare', async () => {
    const t = setup();
    t.mesh.handleSignal({ from: 'n', kind: 'offer', data: 'sdp-n' });
    await t.settle();
    expect(t.last('n').log).toEqual(['acceptOffer:sdp-n']);
    expect(t.sent).toEqual(['answer>n:answer-for-n']);
    expect(t.last('n').log).not.toContain('createOffer');
  });

  it('handleSignal_anAnswer_completesTheOfferersConnection', async () => {
    const t = setup();
    t.mesh.connectTo(['a']);
    await t.settle();
    t.mesh.handleSignal({ from: 'a', kind: 'answer', data: 'sdp-a' });
    await t.settle();
    expect(t.last('a').log).toEqual(['createOffer', 'acceptAnswer:sdp-a']);
  });

  it('handleSignal_candidatesBeforeTheRemoteDescription_waitAndKeepTheirOrder', async () => {
    const t = setup();
    t.mesh.connectTo(['a']);
    await t.settle();
    t.mesh.handleSignal({ from: 'a', kind: 'candidate', data: 'c1' });
    t.mesh.handleSignal({ from: 'a', kind: 'candidate', data: 'c2' });
    await t.settle();
    expect(t.last('a').log).toEqual(['createOffer']);
    t.mesh.handleSignal({ from: 'a', kind: 'answer', data: 'sdp-a' });
    await t.settle();
    t.mesh.handleSignal({ from: 'a', kind: 'candidate', data: 'c3' });
    await t.settle();
    expect(t.last('a').log).toEqual(['createOffer', 'acceptAnswer:sdp-a', 'candidate:c1', 'candidate:c2', 'candidate:c3']);
  });

  it('handleSignal_aCandidateFromNobodyWeKnow_isIgnored', async () => {
    const t = setup();
    t.mesh.handleSignal({ from: 'x', kind: 'candidate', data: 'c' });
    t.mesh.handleSignal({ from: 'x', kind: 'answer', data: 'sdp' });
    await t.settle();
    expect(t.peers).toEqual([]);
  });

  it('localCandidates_waitUntilTheOfferHasGone_thenFollowInOrder', async () => {
    const t = setup();
    t.mesh.connectTo(['a']);
    t.last('a').events.onCandidate('c1');
    await t.settle();
    t.last('a').events.onCandidate('c2');
    await t.settle();
    expect(t.sent).toEqual(['offer>a:offer-of-a', 'candidate>a:c1', 'candidate>a:c2']);
  });

  it('handleSignal_anOfferFromAMemberWeHold_replacesTheOldConnection', async () => {
    const t = setup();
    t.mesh.handleSignal({ from: 'n', kind: 'offer', data: 'one' });
    await t.settle();
    const first = t.last('n');
    t.mesh.handleSignal({ from: 'n', kind: 'offer', data: 'two' });
    await t.settle();
    expect(first.closed).toBe(true);
    expect(t.last('n')).not.toBe(first);
    expect(t.mesh.peers()).toEqual(['n']);
    expect(t.closedPeers).toEqual([]);
  });

  it('syncMembers_aMemberSeenInTheAudioWhoLeft_isClosedAndTheirPlayerRemoved', async () => {
    const t = setup();
    t.mesh.connectTo(['a', 'b']);
    await t.settle();
    t.mesh.syncMembers(['a', 'b']);
    t.mesh.syncMembers(['a']);
    expect(t.last('b').closed).toBe(true);
    expect(t.last('a').closed).toBe(false);
    expect(t.closedPeers).toEqual(['b']);
    expect(t.mesh.peers()).toEqual(['a']);
  });

  it('syncMembers_aMemberNotYetSeen_isKept_aSnapshotMayBeBehindTheirOffer', async () => {
    const t = setup();
    t.mesh.handleSignal({ from: 'n', kind: 'offer', data: 'sdp' });
    await t.settle();
    t.mesh.syncMembers(['a']);
    expect(t.mesh.peers()).toEqual(['n']);
    t.mesh.syncMembers(['a', 'n']);
    t.mesh.syncMembers(['a']);
    expect(t.mesh.peers()).toEqual([]);
  });

  it('onState_failed_closesThatConnectionAndTellsThePage_withoutRetrying', async () => {
    const t = setup();
    t.mesh.connectTo(['a', 'b']);
    await t.settle();
    t.last('a').events.onState('failed');
    expect(t.failed).toEqual(['a']);
    expect(t.last('a').closed).toBe(true);
    expect(t.mesh.peers()).toEqual(['b']);
    expect(t.peers.filter((p) => p.id === 'a')).toHaveLength(1);
  });

  it('onStream_ofAClosedConnection_isNotPlayed', async () => {
    const t = setup();
    t.mesh.connectTo(['a']);
    await t.settle();
    const peer = t.last('a');
    peer.events.onStream({});
    t.mesh.syncMembers(['a']);
    t.mesh.syncMembers([]);
    peer.events.onStream({});
    expect(t.streams).toEqual(['a']);
  });

  it('close_endsEveryConnection_andIgnoresWhatComesAfter', async () => {
    const t = setup();
    t.mesh.connectTo(['a', 'b']);
    await t.settle();
    t.mesh.close();
    expect(t.peers.every((p) => p.closed)).toBe(true);
    expect(t.closedPeers.sort()).toEqual(['a', 'b']);
    t.mesh.handleSignal({ from: 'c', kind: 'offer', data: 'late' });
    t.mesh.connectTo(['d']);
    expect(t.mesh.peers()).toEqual([]);
  });
});
