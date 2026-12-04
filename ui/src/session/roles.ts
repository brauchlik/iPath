// Hides what the account cannot use; the server still decides every call (api-for-ui.md §1).
export function isDeveloper(me: { readonly account: { readonly roles: readonly string[] } } | null | undefined): boolean {
  return me?.account.roles.includes('Developer') ?? false;
}
