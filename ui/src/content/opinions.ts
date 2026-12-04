import type { CaseComment } from '../api/types';

// The hint of a blind case (D1): the others' locked opinions stay hidden until the caller's own opinion is locked.
// With an opinion of their own that is not locked yet, the hint says to lock it; without any, to give one. Null: nothing
// hidden (the caller sees every locked opinion already, or there is none).
export function hiddenHintKey(comments: readonly CaseComment[], hiddenCount: number): string | null {
  if (hiddenCount <= 0) {
    return null;
  }

  const ownUnlocked = comments.some((c) => c.canLock);
  return ownUnlocked ? 'shell.case.opinionsHiddenUntilLocked' : 'shell.case.opinionsHiddenUntilGiven';
}
