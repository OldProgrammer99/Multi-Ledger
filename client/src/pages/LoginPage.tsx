import { useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '../auth';
import { ErrorBanner, Field } from '../components/ui';
import { useAction } from '../hooks';

export default function LoginPage() {
  const { login } = useAuth();
  const [tenantSlug, setTenantSlug] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const { busy, error, run } = useAction();

  const submit = (e: FormEvent) => {
    e.preventDefault();
    void run(() => login(tenantSlug.trim(), email.trim(), password));
  };

  return (
    <div className="auth-page">
      <form className="auth-card" onSubmit={submit}>
        <h1>MultiLedger</h1>
        <p className="muted" style={{ textAlign: 'center', margin: 0 }}>Sign in to your organization</p>
        <ErrorBanner message={error} />
        <Field label="Organization ID">
          <input value={tenantSlug} onChange={(e) => setTenantSlug(e.target.value)} required autoComplete="organization" placeholder="e.g. acme-co" />
        </Field>
        <Field label="Email">
          <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} required autoComplete="username" />
        </Field>
        <Field label="Password">
          <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} required autoComplete="current-password" />
        </Field>
        <button type="submit" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
        <p className="muted" style={{ textAlign: 'center', margin: 0 }}>
          Have a registration code? <Link to="/register">Create an organization</Link>
        </p>
      </form>
    </div>
  );
}
