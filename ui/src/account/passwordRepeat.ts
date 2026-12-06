// PWD1: forms that set a NEW password ask for it twice. This is UI only; the server still receives one password.
// The check runs on submit, after the password itself passed (an empty password has its own message); a repeat that is
// empty while the password is not counts as different.
export const passwordMismatchKey = 'account.password.mismatch';

export function repeatProblem(password: string, repeat: string): string {
  return password === repeat ? '' : passwordMismatchKey;
}
