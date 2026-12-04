// Builds the APK from the synced Android project: `node scripts/build-apk.mjs debug` or `release`. Use `npm run apk:debug` / `npm run apk:release`, which build the
// matching web build first (debug: the "debugapk" mode with the tester settings; release: the production build) and sync it.
// Needs JDK 21 (JAVA_HOME) and the Android SDK: android/local.properties (sdk.dir=<Android SDK path>, git-ignored: never commit a path) or the ANDROID_HOME
// environment variable (the build container sets it, see scripts/apk-container.sh).
// The debug APK is signed with the SDK's own debug key only. There is no release key in this repository and none is created here: a release build is unsigned.
// The web build in the project must be the one asked for: the marker file build-kind.txt of the synced assets is checked here, and Gradle checks it again for release.
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const kind = process.argv[2];
if (kind !== 'debug' && kind !== 'release') {
  console.error('usage: node scripts/build-apk.mjs debug|release');
  process.exit(1);
}

const android = resolve(join(fileURLToPath(import.meta.url), '..', '..', 'android'));
if (!existsSync(join(android, 'local.properties')) && !process.env.ANDROID_HOME && !process.env.ANDROID_SDK_ROOT) {
  console.error('The Android SDK is not set: create android/local.properties with one line, sdk.dir=<path of the Android SDK> (forward slashes), or set ANDROID_HOME.');
  process.exit(1);
}

const marker = join(android, 'app', 'src', 'main', 'assets', 'public', 'build-kind.txt');
const built = existsSync(marker) ? readFileSync(marker, 'utf8').trim() : '(no marker: run the matching npm script)';
const wanted = kind === 'debug' ? 'debugapk' : 'production';
if (built !== wanted) {
  console.error(`The synced web build is "${built}", a ${kind} APK needs "${wanted}". Use npm run apk:${kind}.`);
  process.exit(1);
}

const javaHome = process.env.JAVA_HOME;
const java = javaHome ? join(javaHome, 'bin', 'java') : 'java';
const version = spawnSync(java, ['-version'], { encoding: 'utf8' }).stderr ?? '';
if (!/version "21\./.test(version)) {
  console.error(`JDK 21 is needed (JAVA_HOME points to: ${javaHome ?? 'nothing'}). Found: ${version.split('\n')[0] ?? 'no java'}`);
  process.exit(1);
}

const wrapper = join(android, process.platform === 'win32' ? 'gradlew.bat' : 'gradlew');
execFileSync(wrapper, [kind === 'debug' ? 'assembleDebug' : 'assembleRelease'], { cwd: android, stdio: 'inherit', shell: process.platform === 'win32' });
console.log(`APK: ${join(android, 'app', 'build', 'outputs', 'apk', kind, kind === 'debug' ? 'app-debug.apk' : 'app-release-unsigned.apk')}`);
