// The end-to-end run uses its own ports, so it can run next to dev.ps1 (5173 / 5080). Mailpit is shared (1025 / 8025)
// unless IPATH_E2E_MAILPIT_SMTP_PORT / IPATH_E2E_MAILPIT_HTTP_PORT name others: then the run starts its own Mailpit there
// and never reads or fills the one dev.ps1 runs (D1). IPATH_E2E_API_PORT / IPATH_E2E_UI_PORT move the pair, so two runs
// (two worktrees) can go at the same time.
function port(name, fallback) {
  const value = process.env[name];
  if (value === undefined || value === '') {
    return fallback;
  }
  const parsed = Number(value);
  if (!Number.isInteger(parsed) || parsed < 1 || parsed > 65535) {
    throw new Error(`${name} must be a port number, not "${value}".`);
  }
  return parsed;
}

const apiPort = port('IPATH_E2E_API_PORT', 5090);
const uiPort = port('IPATH_E2E_UI_PORT', 5183);
const mailpitSmtpPort = port('IPATH_E2E_MAILPIT_SMTP_PORT', 1025);
const mailpitHttpPort = port('IPATH_E2E_MAILPIT_HTTP_PORT', 8025);

export const e2e = {
  uiPort,
  apiPort,
  uiUrl: `http://localhost:${uiPort}`,
  apiUrl: `http://localhost:${apiPort}`,
  // 127.0.0.1: Podman's IPv6 port forward on localhost accepts connections but never answers.
  mailpitSmtpPort,
  mailpitHttpPort,
  mailpitUrl: `http://127.0.0.1:${mailpitHttpPort}`,
};
