// The short commit a build shows in Settings (__APP_COMMIT__). The build container has no git folder, so scripts/apk-container.sh passes IPATH_BUILD_COMMIT (the short
// commit, with "-dirty" when the tree had changes); on the host the commit comes from git. A build never fails for lack of either: it says "unknown".
const shortHash = /^[0-9a-f]{4,40}(-dirty)?$/i;

export function resolveBuildCommit(fromEnvironment: string | undefined, fromGit: () => string): string {
  const given = fromEnvironment?.trim();
  if (given && shortHash.test(given)) return given;
  try {
    const found = fromGit().trim();
    return shortHash.test(found) ? found : 'unknown';
  } catch {
    return 'unknown';
  }
}
