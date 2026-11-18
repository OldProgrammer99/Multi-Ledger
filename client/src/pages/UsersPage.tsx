import { useState, type FormEvent } from 'react';
import { api } from '../api';
import { useAuth } from '../auth';
import { ErrorBanner, Field, Loading, PageHeader, Panel } from '../components/ui';
import { formatDate } from '../format';
import { useAction, useAsync } from '../hooks';
import type { UserDto, UserRole } from '../types';

const roles: UserRole[] = ['Admin', 'Accountant', 'Viewer'];
const MAX_USERS = 100;

export default function UsersPage() {
  const { session, hasRole } = useAuth();
  const list = useAsync(() => api.get<UserDto[]>('/users'));
  const [adding, setAdding] = useState(false);
  const [form, setForm] = useState({ email: '', displayName: '', password: '', role: 'Accountant' as UserRole });
  const action = useAction();

  if (!hasRole('Admin')) return <ErrorBanner message="Only administrators can manage users." />;

  const create = async (e: FormEvent) => {
    e.preventDefault();
    if (await action.run(() => api.post('/users', form))) {
      setAdding(false);
      setForm({ email: '', displayName: '', password: '', role: 'Accountant' });
      list.reload();
    }
  };

  const update = async (u: UserDto, patch: Partial<Pick<UserDto, 'role' | 'isActive'>>) => {
    const body = { displayName: u.displayName, role: patch.role ?? u.role, isActive: patch.isActive ?? u.isActive };
    if (await action.run(() => api.put(`/users/${u.id}`, body))) list.reload();
  };

  const resetPassword = async (u: UserDto) => {
    const pw = prompt(`New password for ${u.email} (10+ characters, letters and digits):`);
    if (!pw) return;
    if (await action.run(() => api.post(`/users/${u.id}/reset-password`, { newPassword: pw }))) alert('Password updated.');
  };

  const count = list.data?.length ?? 0;

  return (
    <>
      <PageHeader title="Users">
        <span className="muted">{count} of {MAX_USERS} users</span>
        <button onClick={() => setAdding(true)} disabled={count >= MAX_USERS}>Add user</button>
      </PageHeader>
      <ErrorBanner message={action.error ?? list.error} />

      {adding && (
        <Panel title="Add user" onClose={() => setAdding(false)}>
          <form onSubmit={(e) => void create(e)}>
            <div className="form-grid">
              <Field label="Name"><input value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} required /></Field>
              <Field label="Email"><input type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} required /></Field>
              <Field label="Initial password"><input type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} required minLength={10} autoComplete="new-password" /></Field>
              <Field label="Role">
                <select value={form.role} onChange={(e) => setForm({ ...form, role: e.target.value as UserRole })}>
                  {roles.map((r) => <option key={r}>{r}</option>)}
                </select>
              </Field>
            </div>
            <div className="form-actions">
              <button type="submit" disabled={action.busy}>Create user</button>
              <button type="button" className="secondary" onClick={() => setAdding(false)}>Cancel</button>
            </div>
          </form>
        </Panel>
      )}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>Name</th><th>Email</th><th>Role</th><th>Status</th><th>Last sign-in</th><th /></tr></thead>
          <tbody>
            {list.data?.map((u) => {
              const isSelf = u.id === session?.user.id;
              return (
                <tr key={u.id}>
                  <td>{u.displayName}{isSelf && <span className="badge">you</span>}</td>
                  <td>{u.email}</td>
                  <td>
                    <select value={u.role} onChange={(e) => void update(u, { role: e.target.value as UserRole })} aria-label={`Role for ${u.email}`} style={{ width: 140 }}>
                      {roles.map((r) => <option key={r}>{r}</option>)}
                    </select>
                  </td>
                  <td>{u.isActive ? 'Active' : <span className="muted">Inactive</span>}</td>
                  <td>{u.lastLoginUtc ? formatDate(u.lastLoginUtc) : <span className="muted">Never</span>}</td>
                  <td className="num">
                    {!isSelf && <button className="link" onClick={() => void update(u, { isActive: !u.isActive })}>{u.isActive ? 'Deactivate' : 'Activate'}</button>}
                    <button className="link" onClick={() => void resetPassword(u)}>Reset password</button>
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
    </>
  );
}
