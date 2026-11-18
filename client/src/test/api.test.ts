import { describe, expect, it, vi } from 'vitest';
import { ApiError, api, qs, sessionStore, UNAUTHORIZED_EVENT } from '../api';
import type { AuthResponse } from '../types';

const session = (minutes = 60): AuthResponse => ({
  token: 'jwt-token',
  expiresUtc: new Date(Date.now() + minutes * 60_000).toISOString(),
  user: { id: 'u1', email: 'a@b.test', displayName: 'A', role: 'Admin', isActive: true, lastLoginUtc: null },
  tenant: { id: 't1', name: 'Acme', slug: 'acme' },
});

const jsonResponse = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('sessionStore', () => {
  it('round-trips a valid session', () => {
    sessionStore.set(session());
    expect(sessionStore.get()?.tenant.slug).toBe('acme');
  });

  it('discards expired sessions', () => {
    sessionStore.set(session(-1));
    expect(sessionStore.get()).toBeNull();
  });

  it('discards corrupt data', () => {
    sessionStorage.setItem('multiledger.session', '{not json');
    expect(sessionStore.get()).toBeNull();
  });
});

describe('api client', () => {
  it('sends the bearer token and never a tenant header', async () => {
    sessionStore.set(session());
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse(200, [{ id: 'c1' }]));
    vi.stubGlobal('fetch', fetchMock);

    const result = await api.get<{ id: string }[]>('/clients');

    expect(result).toEqual([{ id: 'c1' }]);
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('/api/clients');
    const headers = init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer jwt-token');
    expect(Object.keys(headers).some((h) => h.toLowerCase().includes('tenant'))).toBe(false);
  });

  it('throws ApiError with the problem title', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(400, { title: 'Journal entry is out of balance' })));
    const err = await api.post('/journal', {}).catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).status).toBe(400);
    expect((err as ApiError).message).toBe('Journal entry is out of balance');
  });

  it('clears the session and notifies the app on 401', async () => {
    sessionStore.set(session());
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(401, { title: 'Session expired' })));
    const listener = vi.fn();
    window.addEventListener(UNAUTHORIZED_EVENT, listener);

    await expect(api.get('/clients')).rejects.toBeInstanceOf(ApiError);

    expect(sessionStore.get()).toBeNull();
    expect(listener).toHaveBeenCalledOnce();
    window.removeEventListener(UNAUTHORIZED_EVENT, listener);
  });

  it('returns undefined for 204 responses', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 204 })));
    await expect(api.del('/clients/1')).resolves.toBeUndefined();
  });
});

describe('qs', () => {
  it('skips empty values and encodes the rest', () => {
    expect(qs({ a: 'x y', b: '', c: undefined, d: null, e: false, f: 0 })).toBe('?a=x+y&e=false&f=0');
    expect(qs({})).toBe('');
  });
});
