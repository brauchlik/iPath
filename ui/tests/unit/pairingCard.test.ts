// @vitest-environment jsdom
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, h, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import PairingCard from '../../src/components/PairingCard.vue';
import PairingQr from '../../src/components/PairingQr.vue';
import type { PairingCode } from '../../src/api/devices';

const mounted: { app: App; root: HTMLElement }[] = [];
const messages = { en: { devices: { expiresIn: 'Expires in {time}', expired: 'The code has expired.', server: 'Server', code: 'Code' } } };
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages });

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function mount(component: object, props: Record<string, unknown>): HTMLElement {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(component, props) });
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  return root;
}

const sample: PairingCode = {
  code: 'ABCD2345',
  expiresOn: '2026-01-15T09:35:00Z',
  expiresInSeconds: 300,
  server: 'https://ipath.example.org',
  pairingUri: 'ipath://pair?server=https%3A%2F%2Fipath.example.org&code=ABCD2345',
};

describe('PairingQr', () => {
  it('draws_TheTextAsOneSvgPath_AndADifferentTextAsAnotherOne', () => {
    const first = mount(PairingQr, { text: sample.pairingUri, label: 'QR' });
    const second = mount(PairingQr, { text: 'ipath://pair?server=other&code=ZZZZ2222', label: 'QR' });

    const path = (root: HTMLElement) => root.querySelector('path')!.getAttribute('d')!;
    expect(first.querySelector('svg')!.getAttribute('role')).toBe('img');
    expect(path(first).startsWith('M')).toBe(true);
    expect(path(first)).not.toBe(path(second));
    expect(first.querySelector('svg')!.getAttribute('viewBox')).toMatch(/^0 0 (\d+) \1$/);
  });
});

describe('PairingCard', () => {
  it('shows_ServerCodeInGroupsAndTheTimeLeft', () => {
    const root = mount(PairingCard, { pairing: sample, secondsLeft: 272 });

    expect(root.querySelector('[data-testid="pairing-server"]')!.textContent).toBe('https://ipath.example.org');
    expect(root.querySelector('[data-testid="pairing-code"]')!.textContent).toBe('ABCD 2345');
    expect(root.querySelector('[data-testid="pairing-countdown"]')!.textContent).toBe('Expires in 4:32');
    expect(root.querySelector('[data-testid="pairing-qr"]')).not.toBeNull();
  });

  it('expired_HidesTheQrAndTheCode', () => {
    const root = mount(PairingCard, { pairing: sample, secondsLeft: 0 });

    expect(root.querySelector('[data-testid="pairing-qr"]')).toBeNull();
    expect(root.querySelector('[data-testid="pairing-code"]')!.textContent).not.toContain('ABCD');
    expect(root.querySelector('[data-testid="pairing-expired"]')!.textContent).toBe('The code has expired.');
  });
});
