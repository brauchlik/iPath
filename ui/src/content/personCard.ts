import { shallowRef } from 'vue';

// userName: null when the server holds none it may show (a user name that looks like an address, and no full name): the UI says
// "iPath user" (personLabel).
export interface PersonRef {
  userId: string;
  userName: string | null;
}

export const ipathUserKey = 'shell.person.ipathUser';

// A user name that looks like an address is never drawn (N1b rule A1, NAMES1): the server sends display-safe names to everyone who is
// not an admin in an admin grid, and this is the second line wherever a person's name is shown.
export const shownUserName = (userName: string | null | undefined): string | null => (userName && !userName.includes('@') ? userName : null);

export interface OpenCard {
  person: PersonRef;
  // Where the focus returns when the card closes.
  trigger: HTMLElement | null;
}

// One card for the whole app: every name that opens it sets this, and the one dialog in the shell shows it.
export const openCard = shallowRef<OpenCard | null>(null);

export function showPersonCard(person: PersonRef, trigger: HTMLElement | null) {
  openCard.value = { person, trigger };
}

export function closePersonCard() {
  openCard.value = null;
}

// N1a: the case the page shows, for "About this case" in the card's message box; null outside a case.
export const cardCase = shallowRef<string | null>(null);

export function setCardCase(caseId: string | null) {
  cardCase.value = caseId;
}
