import { describe, expect, it } from 'vitest';
import { converterLaunchUrl, isWindowsBrowser } from '../../src/content/converterLaunch';

// SCHEME1: the address that opens the Slide Converter holds the whole upload link, percent-encoded, so it round-trips and the ticket never appears as a path or query of its own.
describe('converterLaunchUrl', () => {
  it('holdsTheUploadLink_PercentEncoded_AndRoundTrips', () => {
    const link = 'https://ipath.example.org/upload#ipu_abc-DEF_123';
    const url = converterLaunchUrl(link);

    expect(url.startsWith('ipath-wsi://open?link=')).toBe(true);
    expect(url).not.toContain('#');
    expect(new URL(url).searchParams.get('link')).toBe(link);
  });
});

describe('isWindowsBrowser', () => {
  it.each([
    ['Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126 Safari/537.36', true],
    ['Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Safari/605.1.15', false],
    ['Mozilla/5.0 (X11; Linux x86_64) Gecko/20100101 Firefox/126.0', false],
    ['Mozilla/5.0 (Linux; Android 14) Chrome/126 Mobile Safari/537.36', false],
  ])('%s', (agent, expected) => expect(isWindowsBrowser(agent)).toBe(expected));
});
