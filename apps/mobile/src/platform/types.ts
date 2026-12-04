// The native parts of the app behind one small interface. Everything above it is web code that runs the same on Android, iOS and (later) a
// desktop shell; a later desktop app brings its own implementation. Only things that exist on Android and iOS belong here.
export interface SecureStorage {
  get: (key: string) => Promise<string | null>;
  set: (key: string, value: string) => Promise<void>;
  remove: (key: string) => Promise<void>;
}

export type ScanFailure = 'denied' | 'unavailable';

export class ScanError extends Error {
  constructor(readonly reason: ScanFailure) {
    super(reason);
    this.name = 'ScanError';
  }
}

export interface QrScanHandle {
  stop: () => void;
}

// The camera preview runs in the app's own screen (the given <video>); no Google scanner, no Google Play services.
export interface QrScanner {
  start: (video: HTMLVideoElement, onText: (text: string) => void) => Promise<QrScanHandle>;
}

export interface Lifecycle {
  // true: the app is in front, false: it went to the background. Returns the function that stops listening.
  onActiveChange: (listener: (active: boolean) => void) => () => void;
}

export type SqlValue = string | number | null;

export interface SqlStatement {
  sql: string;
  params?: SqlValue[];
}

// The offline copy's database (M3). SQL-level on purpose: the store logic above it is written once and tested against an in-memory SQLite
// (sql.js); the phone brings SQLCipher (@capacitor-community/sqlite). `batch` is one transaction: all statements or none.
export interface LocalDatabase {
  query: <T = Record<string, SqlValue>>(sql: string, params?: SqlValue[]) => Promise<T[]>;
  batch: (statements: SqlStatement[]) => Promise<void>;
  close: () => Promise<void>;
}

export interface DatabaseHost {
  // Opens the database, creating it (and its key) on first use. Rejects when it cannot be opened (the key is gone): the caller decides what that means.
  open: () => Promise<LocalDatabase>;
  // Deletes the database file and its key. The next open() starts empty.
  destroy: () => Promise<void>;
}

// Opaque bytes in the app's private folder (images). The store above encrypts what it writes; this only keeps files by name.
export interface FileStore {
  write: (name: string, bytes: Uint8Array) => Promise<void>;
  read: (name: string) => Promise<Uint8Array | null>;
  remove: (name: string) => Promise<void>;
  removeAll: () => Promise<void>;
  list: () => Promise<string[]>;
}

// The phone's own unlock (fingerprint, face, PIN or pattern). `available` is false when the phone has no screen lock at all.
export interface DeviceUnlock {
  available: () => Promise<boolean>;
  authenticate: (reason: string) => Promise<boolean>;
}

export type NoticePermission = 'granted' | 'denied' | 'prompt' | 'unsupported';

// One system notification: only what the caller composes (the app words it by kind and count, never with case text).
export interface LocalNotice {
  // The same id replaces the notification that is already shown.
  id: number;
  title: string;
  body: string;
  // The one Android channel's name (the phone lists it in the app's notification settings).
  channelName: string;
}

// Local system notifications (MOB8): shown by the app while it runs. `permission` never asks; `requestPermission` may show the phone's dialog (Android 13+).
export interface LocalNotifier {
  permission: () => Promise<NoticePermission>;
  requestPermission: () => Promise<NoticePermission>;
  show: (notice: LocalNotice) => Promise<void>;
  // Removes the app's notifications that are still in the shade (the person has come back to the app).
  clear: () => Promise<void>;
  // The person tapped a notification. Returns the function that stops listening.
  onTap: (listener: () => void) => () => void;
}

// Push with the app closed (PUSH1, Firebase Cloud Messaging), optional: the phone's registration token. `register` asks Firebase for it (the token arrives through `onToken`, again
// when Firebase renews it) and rejects when this build has no Firebase (built without google-services.json). Nothing here shows a notification: a data message is shown by the
// app's own native service, by kind only (android/.../IPathMessagingService.java), and this module is never asked about content.
export interface PushRegistrar {
  register: () => Promise<void>;
  // Gives the token back to Firebase: the phone has none afterwards.
  unregister: () => Promise<void>;
  // Returns the function that stops listening.
  onToken: (listener: (token: string) => void) => () => void;
}

export interface Platform {
  readonly name: 'android' | 'ios' | 'web';
  readonly deviceName: string;
  readonly secureStorage: SecureStorage;
  readonly qrScanner: QrScanner;
  readonly lifecycle: Lifecycle;
  readonly database: DatabaseHost;
  readonly files: FileStore;
  readonly deviceUnlock: DeviceUnlock;
  readonly notifier: LocalNotifier;
  readonly push: PushRegistrar;
  // The phone says it is online (navigator.onLine / the network plugin); a hint, never proof: requests decide.
  readonly network: { online: () => boolean; onChange: (listener: (online: boolean) => void) => () => void };
}
