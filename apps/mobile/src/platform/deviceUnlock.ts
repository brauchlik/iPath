import { BiometricAuth } from '@aparajita/capacitor-biometric-auth';
import type { DeviceUnlock } from './types';

// The phone's own unlock for the optional app lock: fingerprint or face, falling back to the phone's PIN, pattern or password
// (allowDeviceCredential). The app never sees a secret; it gets yes or no.
export const capacitorDeviceUnlock: DeviceUnlock = {
  async available() {
    try {
      const result = await BiometricAuth.checkBiometry();
      return result.isAvailable || result.deviceIsSecure;
    } catch {
      return false;
    }
  },
  async authenticate(reason) {
    try {
      await BiometricAuth.authenticate({ reason, allowDeviceCredential: true, androidTitle: 'iPath', cancelTitle: 'Cancel' });
      return true;
    } catch {
      return false;
    }
  },
};
