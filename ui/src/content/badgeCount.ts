// REVIEW3 (R18): a count badge never shows a long number. From 100 up it reads "99+" (the menu badges, the bell, the unread badge of My groups);
// the exact number stays in the tooltip when the server sent one. The server may send an exact count or one it capped itself: both work.
export const badgeCap = 99;

export const badgeText = (count: number): string => (count > badgeCap ? `${badgeCap}+` : String(count));

// The tooltip with the exact number, only when the badge is capped (a short number needs none).
export const badgeTitle = (count: number): string | undefined => (count > badgeCap ? String(count) : undefined);
