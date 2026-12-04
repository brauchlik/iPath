import type { CapacitorConfig } from '@capacitor/cli';

// The pages ship inside the app (webDir). androidScheme https gives the web view the origin https://localhost, which is what the server's
// Mobile:AllowedOrigins allows by default. No server address lives here: it comes from the pairing code.
const config: CapacitorConfig = {
  appId: 'org.ipathnetwork.app',
  appName: 'iPath',
  webDir: 'dist',
  server: { androidScheme: 'https', cleartext: false },
  // Capacitor logs every plugin call and result to the console (and logcat) in a debuggable build: the stored pairing, token included. Off, always.
  loggingBehavior: 'none',
  android: { allowMixedContent: false, webContentsDebuggingEnabled: false },
  plugins: {
    // The offline copy is always encrypted: with these switched off the plugin refuses to open an encrypted connection instead of opening a plain one.
    CapacitorSQLite: {
      androidIsEncryption: true,
      iosIsEncryption: true,
      iosDatabaseLocation: 'Library/CapacitorDatabase',
      androidBiometric: { biometricAuth: false },
      iosBiometric: { biometricAuth: false },
    },
  },
};

export default config;
