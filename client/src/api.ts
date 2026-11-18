import type { AuthResponse } from './types';

const SESSION_KEY = 'multiledger.session';

/**
 * The session (JWT + user + tenant) is kept in sessionStorage so it is scoped to the browser tab
 * and cleared when the tab closes. The tenant is never sent separately: the server derives it
 * exclusively from the signed token.
 */
export const sessionStore = {
  get(): AuthResponse | null {
    const raw = sessionStorage.getItem(SESSION_KEY);
    if (!raw) return null;
    try {
      const s = JSON.parse(raw) as AuthResponse;
      if (new Date(s.expiresUtc).getTime() <= Date.now()) {
        sessionStorage.removeItem(SESSION_KEY);
        return null;
      }
      return s;
    } catch {
      sessionStorage.removeItem(SESSION_KEY);
      return null;
    }
  },
  set(s: AuthResponse) {
    sessionStorage.setItem(SESSION_KEY, JSON.stringify(s));
  },
  clear() {
    sessionStorage.removeItem(SESSION_KEY);
  },
};

export const UNAUTHORIZED_EVENT = 'multiledger:unauthorized';

export class ApiError extends Error {
  readonly status: number;
  readonly data: unknown;
  constructor(message: string, status: number, data: unknown) {
    super(message);
    this.status = status;
    this.data = data;
  }
}

function headers(json: boolean): HeadersInit {
  const h: Record<string, string> = { Accept: 'application/json' };
  if (json) h['Content-Type'] = 'application/json';
  const token = sessionStore.get()?.token;
  if (token) h.Authorization = `Bearer ${token}`;
  return h;
}

async function handleError(res: Response): Promise<never> {
  let data: unknown = null;
  try {
    data = await res.json();
  } catch {
    /* non-JSON body */
  }
  if (res.status === 401 && sessionStore.get()) {
    sessionStore.clear();
    window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
  }
  const title = (data as { title?: string } | null)?.title;
  const message =
    title ??
    (res.status === 403 ? 'You do not have permission to do that.' :
     res.status === 429 ? 'Too many attempts. Please wait a minute and try again.' :
     `Request failed (${res.status})`);
  throw new ApiError(message, res.status, data);
}

export async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const res = await fetch(`/api${path}`, {
    method,
    headers: headers(body !== undefined),
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!res.ok) return handleError(res);
  if (res.status === 204) return undefined as T;
  return (await res.json()) as T;
}

export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body ?? {}),
  put: <T>(path: string, body: unknown) => request<T>('PUT', path, body),
  del: (path: string) => request<void>('DELETE', path),
};

/** Builds a query string, skipping empty values. */
export function qs(params: Record<string, string | number | boolean | null | undefined>): string {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') p.set(k, String(v));
  const s = p.toString();
  return s ? `?${s}` : '';
}

/** Downloads a file from an authenticated endpoint. */
export async function download(path: string): Promise<void> {
  const res = await fetch(`/api${path}`, { headers: headers(false) });
  if (!res.ok) return handleError(res);
  const blob = await res.blob();
  const disposition = res.headers.get('Content-Disposition') ?? '';
  const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
  const fileName = match ? decodeURIComponent(match[1]) : 'export';
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}
