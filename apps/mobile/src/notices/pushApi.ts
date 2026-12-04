import { request } from '@ui/api/http';

// The three calls of push registration (PUSH1). The server decides: with push off it answers "Push.Off" and stores nothing. The token travels in the body of the PUT only;
// it is never put in an address, a log line or a message.
export interface PushApi {
  // Does this server use push? null: it could not be asked (offline, refused): nothing is decided then.
  serverUsesPush: () => Promise<boolean | null>;
  putToken: (token: string) => Promise<'stored' | 'off' | 'failed'>;
  clearToken: () => Promise<void>;
}

export const pushApi: PushApi = {
  async serverUsesPush() {
    const result = await request<{ pushOn?: boolean | null }>('GET', '/api/devices/self');
    return result.ok ? result.data.pushOn === true : null;
  },
  async putToken(token) {
    const result = await request<unknown>('PUT', '/api/devices/self/push-token', { token });
    if (result.ok) return 'stored';
    return result.status === 409 && result.code === 'Push.Off' ? 'off' : 'failed';
  },
  async clearToken() {
    await request<unknown>('DELETE', '/api/devices/self/push-token');
  },
};
