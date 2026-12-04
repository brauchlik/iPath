// Private ports of the app's smoke tests: a stand-in server and the built app. Never the dev ports (5080, 5173, 5190, 5283).
export const ports = { stub: 5391, app: 5392 };
export const stubUrl = `http://127.0.0.1:${ports.stub}`;
export const appUrl = `http://127.0.0.1:${ports.app}`;
