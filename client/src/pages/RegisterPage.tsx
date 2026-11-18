import { useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '../auth';
import { ErrorBanner, Field } from '../components/ui';
import { useAction } from '../hooks';

const toSlug = (s: string) => s.toLowerCase().trim().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);

export default function RegisterPage() {
  const { register } = useAuth();
  const [form, setForm] = useState({ organizationName: '', slug: '', adminName: '', adminEmail: '', password: '', confirm: '', registrationCode: '' });
  const [slugTouched, setSlugTouched] = useState(false);
  const { busy, error, setError, run } = useAction();

  const set = (k: keyof typeof form, v: string) =>
    setForm((f) => ({ ...f, [k]: v, ...(k === 'organizationName' && !slugTouched ? { slug: toSlug(v) } : {}) }));

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (form.password !== form.confirm) {
      setError('Passwords do not match.');
      return;
    }
    const { confirm: _confirm, ...input } = form;
    void run(() => register(input));
  };

  return (
    <div className="auth-page">
      <form className="auth-card" onSubmit={submit}>
        <h1>Create organization</h1>
        <ErrorBanner message={error} />
        <Field label="Registration code (from the site owner)">
          <input type="password" value={form.registrationCode} onChange={(e) => set('registrationCode', e.target.value)} autoComplete="off" />
        </Field>
        <Field label="Organization name">
          <input value={form.organizationName} onChange={(e) => set('organizationName', e.target.value)} required maxLength={200} />
        </Field>
        <Field label="Organization ID (used to sign in)">
          <input value={form.slug} onChange={(e) => { setSlugTouched(true); set('slug', e.target.value.toLowerCase()); }}
            required pattern="[a-z0-9][a-z0-9\-]{1,38}[a-z0-9]" title="3-40 lowercase letters, digits or hyphens" />
        </Field>
        <Field label="Your name">
          <input value={form.adminName} onChange={(e) => set('adminName', e.target.value)} required />
        </Field>
        <Field label="Email">
          <input type="email" value={form.adminEmail} onChange={(e) => set('adminEmail', e.target.value)} required autoComplete="username" />
        </Field>
        <Field label="Password (10+ characters, letters and digits)">
          <input type="password" value={form.password} onChange={(e) => set('password', e.target.value)} required minLength={10} autoComplete="new-password" />
        </Field>
        <Field label="Confirm password">
          <input type="password" value={form.confirm} onChange={(e) => set('confirm', e.target.value)} required autoComplete="new-password" />
        </Field>
        <button type="submit" disabled={busy}>{busy ? 'Creating…' : 'Create organization'}</button>
        <p className="muted" style={{ textAlign: 'center', margin: 0 }}>
          Already have an account? <Link to="/login">Sign in</Link>
        </p>
      </form>
    </div>
  );
}
