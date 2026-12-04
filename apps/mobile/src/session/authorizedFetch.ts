// A safety net for calls the app does not make itself: geotiff-tilesource 2.3.2 reads a pyramid TIFF twice at open and passes the request
// headers to only one of the two reads (the other would reach the server without the device token and be answered 401). Every fetch to the
// paired server's own address that has no Authorization header gets the device token's; a fetch to any other address is never touched, so the
// token cannot leave for another host. Calls that set the header themselves are left as they are.
export interface FetchHost {
  fetch: typeof fetch;
}

export function installAuthorizedFetch(host: FetchHost, server: () => string | null, headers: () => Record<string, string>): () => void {
  const original = host.fetch.bind(host);

  host.fetch = (input: RequestInfo | URL, init?: RequestInit) => {
    const base = server();
    const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    if (!base || !url.startsWith(`${base}/`)) return original(input, init);

    const merged = new Headers(init?.headers ?? (typeof input === 'object' && 'headers' in input ? input.headers : undefined));
    if (merged.has('Authorization')) return original(input, init);
    for (const [name, value] of Object.entries(headers())) merged.set(name, value);
    return original(input, { ...init, headers: merged, credentials: 'omit', redirect: 'error' });
  };

  return () => {
    host.fetch = original;
  };
}
