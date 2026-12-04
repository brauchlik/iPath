import { request } from './http';

// MOB1 (api-for-ui.md, "Devices"). The code and the server address come back in the body, never in a URL.
export interface PairingCode {
  code: string;
  expiresOn: string;
  expiresInSeconds: number;
  server: string;
  pairingUri: string;
}

export interface DeviceRow {
  id: string;
  name: string;
  pairedOn: string;
  lastUsedOn: string | null;
  expired: boolean;
}

export const createPairingCode = () => request<PairingCode>('POST', '/api/devices/pairing-codes');

export const listDevices = () => request<DeviceRow[]>('GET', '/api/devices');

export const removeDevice = (id: string) => request<void>('DELETE', `/api/devices/${id}`);
