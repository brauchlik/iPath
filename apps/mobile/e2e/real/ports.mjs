// The real-server spec: the real Api on its own port, the app on the smoke tests' app port (../ports.mjs). The Api answers with addresses built from
// IPATH_REAL_PUBLIC (default: a made-up https host with a trailing slash); the spec routes that host to the Api, as the deployment's proxy does.
export const real = {
  apiPort: Number(process.env.IPATH_REAL_API_PORT ?? 5791),
  get apiUrl() {
    return `http://127.0.0.1:${this.apiPort}`;
  },
  appOrigin: 'http://127.0.0.1:5392',
  publicBase: process.env.IPATH_REAL_PUBLIC ?? 'https://ipath-public.test/',
};
