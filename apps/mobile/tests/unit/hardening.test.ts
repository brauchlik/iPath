import { execFileSync } from 'node:child_process';
import { readdirSync, readFileSync, existsSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { configureTransport, fetchObjectUrl } from '@ui/api/transport';
import config from '../../capacitor.config';
import { redeemCode } from '../../src/session/redeem';

const root = fileURLToPath(new URL('../..', import.meta.url));

afterEach(() => configureTransport({}));

describe('Capacitor and Android configuration (security review 1, 11)', () => {
  it('config_LoggingIsOff_AndTheWebViewIsNotInspectable', () => {
    expect(config.loggingBehavior).toBe('none');
    expect(config.android?.webContentsDebuggingEnabled).toBe(false);
    expect(config.server?.cleartext).toBe(false);
  });

  it('manifest_NoFileProvider_NoBackup_ExtractionRulesExcludeEverything', () => {
    const manifest = readFileSync(join(root, 'android/app/src/main/AndroidManifest.xml'), 'utf8');
    expect(manifest).not.toContain('FileProvider');
    expect(manifest).toContain('android:allowBackup="false"');
    expect(manifest).toContain('android:dataExtractionRules="@xml/data_extraction_rules"');
    expect(existsSync(join(root, 'android/app/src/main/res/xml/file_paths.xml'))).toBe(false);
    const rules = readFileSync(join(root, 'android/app/src/main/res/xml/data_extraction_rules.xml'), 'utf8');
    for (const domain of ['root', 'file', 'database', 'sharedpref', 'external']) expect(rules).toContain(`<exclude domain="${domain}" />`);
    expect(rules).not.toContain('<include');
    expect(existsSync(join(root, 'android/app/src/androidTest'))).toBe(false);
    expect(existsSync(join(root, 'android/app/src/test'))).toBe(false);
  });

  // MOB8: the local-notifications plugin brings a boot receiver, a sound provider and alarm permissions the app does not use; the app's manifest removes them and keeps the one permission it asks for.
  it('manifest_LocalNotifications_OnlyThePostPermission_NoScheduleNoBootNoProvider', () => {
    const manifest = readFileSync(join(root, 'android/app/src/main/AndroidManifest.xml'), 'utf8');
    expect(manifest).toContain('<uses-permission android:name="android.permission.POST_NOTIFICATIONS" />');
    for (const permission of ['RECEIVE_BOOT_COMPLETED', 'SCHEDULE_EXACT_ALARM']) {
      expect(manifest).toContain(`<uses-permission android:name="android.permission.${permission}" tools:node="remove" />`);
    }

    // PUSH1: Firebase messaging holds a wake lock while it hands a message to the app's service, so WAKE_LOCK is no longer removed.
    expect(manifest).not.toContain('android.permission.WAKE_LOCK" tools:node="remove"');

    expect(manifest).toContain('LocalNotificationRestoreReceiver" tools:node="remove"');
    expect(manifest).toContain('LocalNotificationsAssetProvider" tools:node="remove"');
  });

  // PUSH1: push with the app closed. The plugin's own service is replaced by the app's, which shows a generic notification for a data-only message (kind only, never content).
  it('manifest_PushService_TheAppsOwnReplacesThePluginsAndShowsOnlyAGenericText', () => {
    const manifest = readFileSync(join(root, 'android/app/src/main/AndroidManifest.xml'), 'utf8');
    expect(manifest).toContain('com.capacitorjs.plugins.pushnotifications.MessagingService" tools:node="remove"');
    expect(manifest).toContain('<service android:name=".IPathMessagingService" android:exported="false">');
    expect(manifest).toContain('com.google.firebase.MESSAGING_EVENT');
    // Firebase never starts by itself: no token request at app start unless the pushOn gate called register() (which turns auto-init on).
    expect(manifest).toContain('<meta-data android:name="firebase_messaging_auto_init_enabled" android:value="false" />');
    expect(manifest).toContain('<meta-data android:name="firebase_analytics_collection_enabled" android:value="false" />');
    const service = readFileSync(join(root, 'android/app/src/main/java/org/ipathnetwork/app/IPathMessagingService.java'), 'utf8');
    // Only the kind is read from the message; the notification's words are the string resources, so nothing of the message's content can reach a lock screen.
    expect(service).toContain('data.get("kind")');
    expect(service).not.toMatch(/data\.get\("(?!kind")/);
    expect(service).not.toContain('getNotification()');
    expect(service).toContain('VISIBILITY_PRIVATE');
    const strings = readFileSync(join(root, 'android/app/src/main/res/values/push_strings.xml'), 'utf8');
    expect(strings).toContain('New task in iPath');
    expect(strings).toContain('New activity in iPath');
  });

  // PUSH1 build contract: google-services.json is never committed. It is applied only when the file exists, and git must ignore it wherever the build puts it.
  it('googleServices_IsIgnoredByGit_AppliedOnlyWhenTheFileExists_AndNotInTheRepository', () => {
    const run = (path: string) => {
      try {
        execFileSync('git', ['check-ignore', '-q', path], { cwd: root });
        return true;
      } catch (error) {
        if ((error as { status?: number }).status === 1) return false;
        throw error;
      }
    };
    expect(run('android/app/google-services.json')).toBe(true);
    expect(run('google-services.json')).toBe(true);
    const tracked = execFileSync('git', ['ls-files', '--', ':(top,glob)**/google-services.json'], { cwd: root, encoding: 'utf8' }).trim();
    expect(tracked).toBe('');
    const gradle = readFileSync(join(root, 'android/app/build.gradle'), 'utf8');
    expect(gradle).toContain("def googleServicesFile = file('google-services.json')");
    expect(gradle).toMatch(/if \(googleServicesFile\.isFile\(\) && googleServicesFile\.length\(\) > 0\) \{\s+apply plugin: 'com\.google\.gms\.google-services'/);
    expect(readFileSync(join(root, 'android/build.gradle'), 'utf8')).toContain("classpath 'com.google.gms:google-services:");
  });

  it('config_TheOfflineDatabaseIsAlwaysEncrypted_NoPlainFallback', () => {
    const sqlite = (config.plugins as Record<string, Record<string, unknown>>).CapacitorSQLite ?? {};
    expect(sqlite.androidIsEncryption).toBe(true);
    expect(sqlite.iosIsEncryption).toBe(true);
    const source = readFileSync(join(root, 'src/platform/sqliteDatabase.ts'), 'utf8');
    expect(source).toContain("createConnection(name, true, 'secret'");
    expect(source).not.toContain('no-encryption');
  });

  it('main_ReleaseBuildsAreSecureFromScreenshotsAndTheRecentAppsThumbnail', () => {
    const activity = readFileSync(join(root, 'android/app/src/main/java/org/ipathnetwork/app/MainActivity.java'), 'utf8');
    expect(activity).toContain('FLAG_SECURE');
    expect(activity).toContain('FLAG_DEBUGGABLE');
  });

  it('release_GradleRefusesAReleaseMadeFromAnyWebBuildButProduction', () => {
    const gradle = readFileSync(join(root, 'android/app/build.gradle'), 'utf8');
    expect(gradle).toContain('preReleaseBuild');
    expect(gradle).toContain("kind != 'production'");
    const scripts = (JSON.parse(readFileSync(join(root, 'package.json'), 'utf8')) as { scripts: Record<string, string> }).scripts;
    expect(scripts['apk:release']).toContain('build:release');
    expect(scripts['apk:debug']).toContain('build:debug');
    expect(scripts['build:release']).toContain('--mode production');
    expect(readFileSync(join(root, 'vite.config.ts'), 'utf8')).toContain('build-kind.txt');
  });

  it('settings_TheTestFieldsAreImportedOnlyWhereTheTestFlagIsTrue_SoTheProductionBundleLacksThem', () => {
    const screen = readFileSync(join(root, 'src/screens/SettingsScreen.vue'), 'utf8');
    expect(screen).toContain("__DEBUG_TOOLS__ ? defineAsyncComponent(() => import('../components/DebugSettings.vue')) : null");
    expect(screen).not.toContain("from '../components/DebugSettings.vue'");
    const manager = readFileSync(join(root, 'src/offline/manager.ts'), 'utf8');
    expect(manager).toContain('__DEBUG_TOOLS__ && wipeMinutesOverride.value !== null');
    expect(manager).toContain('if (!__DEBUG_TOOLS__) return;');
  });

  it('pictures_TheReasonLineOnATileIsInstalledOnlyWhereTheTestFlagIsTrue_SoTheProductionBundleLacksIt', () => {
    const services = readFileSync(join(root, 'src/services.ts'), 'utf8');
    expect(services).toContain("if (__DEBUG_TOOLS__) (await import('./diagnostics/pictureDiagnostics')).installPictureDiagnostics();");
    // Nothing outside the test branch (and DebugSettings, itself imported only there) may name the module: a static import would put its words into every build.
    const importers = readdirSync(join(root, 'src'), { recursive: true, encoding: 'utf8' })
      .filter((name) => /\.(ts|vue)$/.test(name) && !name.startsWith('diagnostics'))
      .filter((name) => /diagnostics\/pictureDiagnostics/.test(readFileSync(join(root, 'src', name), 'utf8')))
      .map((name) => name.replaceAll('\\', '/'));
    expect(importers.sort()).toEqual(['components/DebugSettings.vue', 'services.ts']);
    expect(readFileSync(join(root, '../../ui/src/api/transport.ts'), 'utf8')).not.toMatch(/__DEBUG_TOOLS__|address refused|network error/);
  });

  // MOB7B review B1: a folder named "debug" is ignored by the repository's .gitignore (`[Dd]ebug/`), so a module there was never committed and a clean checkout could not build.
  // Every file of the app's sources, tests and specs must be one git would take (nothing in them is ignored), and must be tracked or staged.
  it('sources_NoFileOfTheAppIsIgnoredByGit_SoACleanCheckoutBuilds', () => {
    const listed = (dir: string): string[] => readdirSync(join(root, dir), { recursive: true, encoding: 'utf8' })
      .filter((name) => /\.(ts|vue|mjs|css|json)$/.test(name) && !name.includes('node_modules') && !name.split(/[\\/]/).includes('.run'))
      .map((name) => `apps/mobile/${dir}/${name.replaceAll('\\', '/')}`);
    const files = [...listed('src'), ...listed('tests'), ...listed('e2e')];
    const run = (...args: string[]) => {
      try {
        return execFileSync('git', args, { cwd: root, input: files.join('\n'), encoding: 'utf8' });
      } catch (error) {
        // git check-ignore exits 1 when nothing is ignored.
        if ((error as { status?: number }).status === 1) return '';
        throw error;
      }
    };
    expect(run('check-ignore', '--stdin').split('\n').filter(Boolean)).toEqual([]);
    expect(files).toContain('apps/mobile/src/diagnostics/pictureDiagnostics.ts');
  });

  it('wipe_TheNativeFallbackDeletesTheDatabaseFileWithoutOpeningIt', () => {
    const plugin = readFileSync(join(root, 'android/app/src/main/java/org/ipathnetwork/app/DatabaseWipePlugin.java'), 'utf8');
    expect(plugin).toContain('deleteDatabase(name)');
    expect(readFileSync(join(root, 'android/app/src/main/java/org/ipathnetwork/app/MainActivity.java'), 'utf8')).toContain('registerPlugin(DatabaseWipePlugin.class)');
    expect(readFileSync(join(root, 'src/platform/sqliteDatabase.ts'), 'utf8')).toContain("registerPlugin<");
  });

  it('source_CaseContentNeverGoesToTheWebViewsStorage', () => {
    const files = (dir: string): string[] => readdirSync(dir).flatMap((name) => {
      const path = join(dir, name);
      return statSync(path).isDirectory() ? files(path) : /\.(ts|vue)$/.test(name) ? [path] : [];
    });
    // i18n.ts keeps the chosen language there and nothing else; comment lines do not count.
    const code = (file: string) => readFileSync(file, 'utf8').split(/\r?\n/).filter((line) => !line.trim().startsWith('//')).join(' ');
    const offenders = files(join(root, 'src')).filter((file) => !file.endsWith('i18n.ts') && /\b(localStorage|sessionStorage|indexedDB|document\.cookie)\b/.test(code(file)));
    expect(offenders).toEqual([]);
  });

  it('source_NeverWritesToTheConsole', () => {
    const files = (dir: string): string[] => readdirSync(dir).flatMap((name) => {
      const path = join(dir, name);
      return statSync(path).isDirectory() ? files(path) : /\.(ts|vue)$/.test(name) ? [path] : [];
    });
    const offenders = files(join(root, 'src')).filter((file) => /\bconsole\./.test(readFileSync(file, 'utf8')));
    expect(offenders).toEqual([]);
  });
});

describe('token-carrying requests (security review 6, 12)', () => {
  it('fetchObjectUrl_PathOutsideTheApi_IsRefusedBeforeAnyRequest', async () => {
    const fetcher = vi.fn();
    vi.stubGlobal('fetch', fetcher);
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({ Authorization: 'Bearer ipd_x' }) });

    await expect(fetchObjectUrl('.evil.example/x')).rejects.toThrow();
    await expect(fetchObjectUrl('//evil.example/api/x')).rejects.toThrow();

    expect(fetcher).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });

  it('fetchObjectUrl_ApiPath_CarriesTheHeader_NoRedirect_NoCache', async () => {
    const seen: { url: string; init: RequestInit }[] = [];
    vi.stubGlobal('fetch', (url: string, init: RequestInit) => {
      seen.push({ url, init });
      return Promise.resolve(new Response(new Uint8Array([1]), { status: 200, headers: { 'Content-Type': 'image/png' } }));
    });
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:x' }));
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({ Authorization: 'Bearer ipd_x' }) });

    await fetchObjectUrl('/api/images/1/thumbnails/small');

    expect(seen[0]?.url).toBe('https://ipath.example.test/api/images/1/thumbnails/small');
    expect(seen[0]?.init).toMatchObject({ credentials: 'omit', redirect: 'error', cache: 'no-store', headers: { Authorization: 'Bearer ipd_x' } });
    vi.unstubAllGlobals();
  });

  it('redeem_RefusesRedirects', async () => {
    let init: RequestInit | undefined;
    const fetcher = ((_: string, i: RequestInit) => {
      init = i;
      return Promise.resolve(new Response('{}', { status: 400 }));
    }) as unknown as typeof fetch;

    await redeemCode('https://ipath.example.test', 'ABCD2345', 'P', fetcher);

    expect(init?.redirect).toBe('error');
  });
});
