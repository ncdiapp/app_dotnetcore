import { store, RootState } from '../redux/store';

export const getHeaders = () => {
        const userContext = (store.getState() as RootState).userSession.userContext;

    const headers = new Headers();
    headers.append('Content-Type', 'application/json');

    if (userContext?.SessionId) {
        const sid = String(userContext.SessionId);
        headers.append('CurrentUserSessionId', sid);
        // Cookie fallback for SessionValidationFilter when a caller mishandles Headers (e.g. object spread).
        try {
            document.cookie = `CurrentUserSessionId=${sid}; path=/`;
        } catch { /* ignore */ }
    }

    return headers;
}

/** Login session used when an API config CurrentUserSessionId is null or blank. */
export function getLoginSessionId(): string {
    const fromStore = (store.getState() as RootState).userSession.userContext?.SessionId;
    if (fromStore) return String(fromStore);
    try {
        return localStorage.getItem('sessionId') || '';
    } catch {
        return '';
    }
}

/**
 * Headers for an API test call.
 * A null or blank CurrentUserSessionId in config keeps the current login session.
 * A non-blank config value is sent instead.
 */
export function buildApiTestHeaders(configHeaders?: Record<string, unknown> | null): Headers {
    const headers = new Headers(getHeaders());
    let configSession = '';
    let hasSessionKey = false;
    Object.entries(configHeaders ?? {}).forEach(([key, value]) => {
        if (key.toLowerCase() === 'currentusersessionid') {
            hasSessionKey = true;
            configSession = value == null ? '' : String(value).trim();
            return;
        }
        if (value == null || String(value).trim() === '') return;
        headers.set(key, String(value));
    });
    const sessionId = !hasSessionKey || configSession === '' ? getLoginSessionId() : configSession;
    if (sessionId) {
        headers.set('CurrentUserSessionId', sessionId);
        document.cookie = `CurrentUserSessionId=${sessionId}; path=/`;
    }
    return headers;
}


export const getHeadersWithAuth = (authValue?: string) => {
    if (authValue) {
        return {
            'Authorization': authValue,
        };
    }
}

/**
 * Parse a fetch Response as JSON.
 * ASP.NET often returns 204 / empty body for null — response.json() then throws
 * "Unexpected end of JSON input" with no URL. This returns null for empty bodies
 * and includes status + URL on parse errors so Messages can show which API failed.
 */
export async function readResponseJson<T = any>(response: Response): Promise<T | null> {
    if (response.status === 204) return null;
    const text = await response.text();
    if (!text || !text.trim()) return null;
    try {
        return JSON.parse(text) as T;
    } catch (e) {
        const url = response.url || '(unknown url)';
        const snippet = text.length > 180 ? `${text.slice(0, 180)}…` : text;
        throw new Error(
            `Invalid JSON (${response.status}) from ${url}: ${(e as Error)?.message || String(e)}. Body: ${snippet}`,
        );
    }
}

/** Patch Response.json so empty/invalid JSON errors include the request URL (global diagnostics). */
export function installResponseJsonDiagnostics(): void {
    if (typeof Response === 'undefined') return;
    const proto = Response.prototype as Response & { __appaiJsonPatched?: boolean };
    if (proto.__appaiJsonPatched) return;
    const originalJson = proto.json;
    proto.json = async function appaiJson(this: Response) {
        try {
            return await originalJson.call(this);
        } catch (e) {
            const msg = (e as Error)?.message || String(e);
            if (/Unexpected end of JSON|JSON\.parse|is not valid JSON/i.test(msg)) {
                const url = this.url || '(unknown url)';
                throw new Error(`${msg} [${this.status}] ${url}`);
            }
            throw e;
        }
    };
    proto.__appaiJsonPatched = true;
}