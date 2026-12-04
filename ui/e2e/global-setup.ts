import { execFileSync } from 'node:child_process';
import { e2e } from './ports.mjs';

const container = e2e.mailpitHttpPort === 8025 ? 'ipath-mailpit-e2e' : `ipath-mailpit-e2e-${e2e.mailpitHttpPort}`;

async function mailpitUp(): Promise<boolean> {
  try {
    return (await fetch(`${e2e.mailpitUrl}/api/v1/info`, { signal: AbortSignal.timeout(2_000) })).ok;
  } catch {
    return false;
  }
}

// Uses a running Mailpit (e.g. the one dev.ps1 started); otherwise starts one with Podman and removes it afterwards.
export default async function globalSetup() {
  if (await mailpitUp()) {
    return undefined;
  }

  // Loopback only: Mailpit shows every confirm link to whoever can reach it.
  execFileSync('podman', ['run', '-d', '--rm', '--name', container, '-p', `127.0.0.1:${e2e.mailpitSmtpPort}:1025`, '-p', `127.0.0.1:${e2e.mailpitHttpPort}:8025`,
    'docker.io/axllent/mailpit:v1.32.0'], { stdio: 'ignore' });
  const deadline = Date.now() + 30_000;
  while (!(await mailpitUp())) {
    if (Date.now() > deadline) {
      throw new Error(`Mailpit did not start on port ${e2e.mailpitHttpPort} within 30 s.`);
    }
    await new Promise((r) => setTimeout(r, 500));
  }

  return () => {
    execFileSync('podman', ['rm', '-f', container], { stdio: 'ignore' });
  };
}
