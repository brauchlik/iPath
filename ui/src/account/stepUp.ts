import { reactive } from 'vue';
import { onStepUp, type StepUpKind } from '../api/http';
import { getTwoFactor } from '../api/twoFactor';

// ADMIN2FA1: the one "enter your authenticator code" dialog, opened when a sensitive admin function answers 403 Admin.TwoFactorStepUpRequired (or the
// "set it up first" notice for Admin.TwoFactorRequired). The failed call waits for the answer and is repeated once when a code was verified. Calls
// that fail at the same time share one dialog.
export const stepUpState = reactive<{ open: boolean; kind: StepUpKind }>({ open: false, kind: 'verify' });

let waiting: Promise<boolean> | null = null;
let settle: ((ok: boolean) => void) | null = null;

export function requestStepUp(kind: StepUpKind): Promise<boolean> {
  if (waiting) return waiting;
  waiting = new Promise<boolean>((resolve) => {
    settle = resolve;
  });
  stepUpState.kind = kind;
  stepUpState.open = true;
  return waiting;
}

export function finishStepUp(ok: boolean): void {
  const done = settle;
  stepUpState.open = false;
  settle = null;
  waiting = null;
  done?.(ok);
}

onStepUp(requestStepUp);

// ADMIN2FA2: the check when a sensitive admin form or dialog OPENS (not when it is saved). Reads the status once and answers:
//   open    two-factor is on and this session has shown a code: the form opens as before;
//   setup   two-factor is not set up: the form is not shown, the caller says "set it up first" (link to the profile);
//   verify  two-factor is on but this session has no code yet: the code dialog opened first and was cancelled (a verified code gives "open").
// A status call that fails is no reason to lock the screen: the server still refuses the save (the late path of ADMIN2FA1 repeats it after a code).
export type TwoFactorGate = 'open' | 'setup' | 'verify';

export async function gateTwoFactor(): Promise<TwoFactorGate> {
  const status = await getTwoFactor();
  if (!status.ok) return 'open';
  if (!status.data.enabled) return 'setup';
  if (status.data.verified) return 'open';
  return (await requestStepUp('verify')) ? 'open' : 'verify';
}

// For a button that opens a form or dialog: true when it may open; for "not set up" the notice with the link to the profile is shown.
export async function ensureTwoFactor(): Promise<boolean> {
  const gate = await gateTwoFactor();
  if (gate === 'setup') await requestStepUp('setup');
  return gate === 'open';
}
