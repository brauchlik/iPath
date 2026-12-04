import { useSession } from '@ui/session/useSession';
import { connection, manager } from '../services';
import { networkAdapter } from './network';
import { createOfflineData } from './offlineData';

export type { DataLayer } from './dataLayer';

// The screens' one data layer: the phone's copy first, the server behind it (offline/ and data/offlineData.ts).
export const data = createOfflineData(manager, networkAdapter, {
  accountId: () => useSession().me.value?.account.id ?? null,
  accountName: () => connection.pairing.value?.accountName ?? null,
});
