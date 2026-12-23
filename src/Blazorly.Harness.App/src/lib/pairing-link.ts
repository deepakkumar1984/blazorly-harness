/**
 * Parse the pairing targets printed by `blazorly pair`:
 *   - a bare host, e.g. 192.168.1.20:5080
 *   - a web pairing URL, e.g. http://192.168.1.20:5080/?pair=123456
 *   - an app deep link, e.g. blazorly://pair?url=http%3A%2F%2F...&code=123456
 *
 * Hosts are normalized to a base URL so the auth endpoint is appended to the
 * origin instead of to the pairing page's query string.
 */
export interface PairingLink {
  baseUrl: string;
  pairingCode?: string;
  token?: string;
  name?: string;
}

function parseHttpUrl(raw: string): URL | null {
  try {
    const withScheme = /^[a-z][a-z0-9+.-]*:\/\//i.test(raw) ? raw : `http://${raw}`;
    const parsed = new URL(withScheme);
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;
    if (!parsed.hostname) return null;
    return parsed;
  } catch {
    return null;
  }
}

function cleanBaseUrl(url: URL): string {
  const path = url.pathname.replace(/\/+$/, '');
  return `${url.origin}${path === '/' ? '' : path}`;
}

export function parsePairingInput(raw: string): PairingLink | null {
  const value = raw.trim();
  if (!value) return null;

  if (/^blazorly:\/\//i.test(value)) {
    try {
      const link = new URL(value);
      if (link.hostname.toLowerCase() !== 'pair') return null;
      const remoteBase = link.searchParams.get('url');
      if (!remoteBase) return null;
      const parsedRemote = parseHttpUrl(remoteBase);
      if (!parsedRemote) return null;
      return {
        baseUrl: cleanBaseUrl(parsedRemote),
        pairingCode: link.searchParams.get('code') ?? undefined,
        token: link.searchParams.get('token') ?? undefined,
        name: link.searchParams.get('name') ?? undefined,
      };
    } catch {
      return null;
    }
  }

  const parsed = parseHttpUrl(value);
  if (!parsed) return null;

  // The desktop routes a blazorly://pair link through its own engine as a query
  // parameter. Accept that form too since users can copy it from the address bar.
  const nested = parsed.searchParams.get('pair_deeplink');
  if (nested) {
    const fromDeepLink = parsePairingInput(nested);
    if (fromDeepLink) return fromDeepLink;
  }

  return {
    baseUrl: cleanBaseUrl(parsed),
    pairingCode: parsed.searchParams.get('pair') ?? undefined,
    token: parsed.searchParams.get('token') ?? undefined,
  };
}
