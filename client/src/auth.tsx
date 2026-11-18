import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api, sessionStore, UNAUTHORIZED_EVENT } from './api';
import type { AuthResponse, UserRole } from './types';

export interface RegisterInput {
  organizationName: string;
  slug: string;
  adminEmail: string;
  adminName: string;
  password: string;
  /** Required by the server unless registration is open (local development). */
  registrationCode?: string;
}

interface AuthContextValue {
  session: AuthResponse | null;
  login: (tenantSlug: string, email: string, password: string) => Promise<void>;
  register: (input: RegisterInput) => Promise<void>;
  logout: () => void;
  hasRole: (...roles: UserRole[]) => boolean;
  canWrite: boolean;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<AuthResponse | null>(() => sessionStore.get());

  useEffect(() => {
    const onUnauthorized = () => setSession(null);
    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
  }, []);

  const accept = useCallback((s: AuthResponse) => {
    sessionStore.set(s);
    setSession(s);
  }, []);

  const login = useCallback(
    async (tenantSlug: string, email: string, password: string) =>
      accept(await api.post<AuthResponse>('/auth/login', { tenantSlug, email, password })),
    [accept],
  );

  const register = useCallback(
    async (input: RegisterInput) => accept(await api.post<AuthResponse>('/auth/register', input)),
    [accept],
  );

  const logout = useCallback(() => {
    sessionStore.clear();
    setSession(null);
  }, []);

  const value = useMemo<AuthContextValue>(() => {
    const hasRole = (...roles: UserRole[]) => !!session && roles.includes(session.user.role);
    return { session, login, register, logout, hasRole, canWrite: hasRole('Admin', 'Accountant') };
  }, [session, login, register, logout]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used inside <AuthProvider>');
  return ctx;
}
