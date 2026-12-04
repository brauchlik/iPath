import type { GroupDetails } from '../api/types';
import { fakeMembershipAnswer } from './fakeMemberships';

export const fakeGroup: GroupDetails = {
  id: 'g-fake', name: 'Dermatopathology', communityId: 'c-fake', communityName: 'iPath', communitySlug: 'ipath', membershipMode: 'Own',
  access: { isMember: true, isModerator: true, canManage: true, canConfigure: true, canStartCase: true }, unreadCount: 3, totalCount: 12,
  moderators: [{ userId: 'u-ada', userName: 'Ada Lovelace' }],
  members: [
    { userId: 'u-ada', userName: 'Ada Lovelace' }, { userId: 'u-grace', userName: 'Grace Hopper' }, { userId: 'u-alan', userName: 'Alan Turing' },
  ],
  memberCount: 3, description: 'Skin biopsies and difficult melanocytic lesions.', blindOpinions: 'Optional', caseTemplate: null, hasGeneralForm: false, caseTypes: [], commentTypes: [], valueSets: { morphology: null, topography: null, effectiveMorphology: 'icdo-morpho', effectiveTopography: 'icdo-topo' }, version: 0,
};

const profile = {
  firstName: 'Grace', familyName: 'Hopper', initials: 'GH', specialisation: 'Dermatopathology', organisation: 'Example Hospital', phone: null,
  street: null, postalCode: '8000', city: 'Zurich', country: 'CH', title: 'Dr.', isConsultant: true, allowInAppMessages: true, version: '0',
};
const card = { userId: 'u-grace', name: 'Grace Hopper', title: 'Dr.', organisation: 'Example Hospital', place: 'Zurich', specialisation: 'Dermatopathology', canMessage: false };

// The catalog page replaces fetch while it is open, so the shared components that call the API show fake data and nothing
// reaches the server. Returns the function that puts the real fetch back.
export function installFakeApi(): () => void {
  const real = window.fetch;
  window.fetch = (input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.pathname : input.url;
    const method = init?.method ?? 'GET';
    const json = (body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    const answer = fakeMembershipAnswer(url, method, typeof init?.body === 'string' ? JSON.parse(init.body) : undefined);
    if (answer === null) return Promise.resolve(new Response(null, { status: 204 }));
    if (answer !== undefined) return json(answer);
    const fake = /^\/api\/(users\/[^/]+\/(card|profile)|groups\/)/.test(url);
    if (!fake) return real(input, init);
    if (url.endsWith('/card')) return json(card);
    if (url.endsWith('/profile')) return json(method === 'PUT' ? JSON.parse(String(init?.body)) : profile);
    return Promise.resolve(new Response(null, { status: 204 }));
  };
  return () => {
    window.fetch = real;
  };
}
