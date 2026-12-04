import type { Platform } from './types';

// navigator.onLine is the phone's own opinion (no network at all); a captive portal or a dead server still looks online, so the requests decide.
export const browserNetwork: Platform['network'] = {
  online: () => typeof navigator === 'undefined' || navigator.onLine !== false,
  onChange(listener) {
    const up = () => listener(true);
    const down = () => listener(false);
    window.addEventListener('online', up);
    window.addEventListener('offline', down);
    return () => {
      window.removeEventListener('online', up);
      window.removeEventListener('offline', down);
    };
  },
};
