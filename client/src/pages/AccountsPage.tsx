import { useState, type FormEvent } from 'react';
import { api } from '../api';
import { useAuth } from '../auth';
import { ErrorBanner, Field, Loading, PageHeader, Panel } from '../components/ui';
import { humanize } from '../format';
import { useAction, useAsync } from '../hooks';
import type { AccountDto, AccountType } from '../types';

const types: AccountType[] = ['Asset', 'Liability', 'Equity', 'Revenue', 'Expense'];
interface Form { code: string; name: string; type: AccountType; description: string; isActive: boolean }

export default function AccountsPage() {
  const { canWrite } = useAuth();
  const list = useAsync(() => api.get<AccountDto[]>('/accounts'));
  const [editing, setEditing] = useState<{ id: string | null; system: boolean; form: Form } | null>(null);
  const action = useAction();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (!editing) return;
    const body = { ...editing.form, description: editing.form.description || null };
    const ok = await action.run(() => (editing.id ? api.put(`/accounts/${editing.id}`, body) : api.post('/accounts', body)));
    if (ok) { setEditing(null); list.reload(); }
  };

  const set = <K extends keyof Form>(k: K, v: Form[K]) => setEditing((s) => (s ? { ...s, form: { ...s.form, [k]: v } } : s));

  return (
    <>
      <PageHeader title="Chart of Accounts">
        {canWrite && <button onClick={() => setEditing({ id: null, system: false, form: { code: '', name: '', type: 'Expense', description: '', isActive: true } })}>New account</button>}
      </PageHeader>
      <ErrorBanner message={action.error ?? list.error} />

      {editing && (
        <Panel title={editing.id ? 'Edit account' : 'New account'} onClose={() => setEditing(null)}>
          <form onSubmit={(e) => void save(e)}>
            <div className="form-grid">
              <Field label="Code"><input value={editing.form.code} onChange={(e) => set('code', e.target.value)} required maxLength={20} /></Field>
              <Field label="Name"><input value={editing.form.name} onChange={(e) => set('name', e.target.value)} required /></Field>
              <Field label="Type">
                <select value={editing.form.type} onChange={(e) => set('type', e.target.value as AccountType)} disabled={editing.system}>
                  {types.map((t) => <option key={t}>{t}</option>)}
                </select>
              </Field>
              <Field label="Description"><input value={editing.form.description} onChange={(e) => set('description', e.target.value)} /></Field>
            </div>
            {!editing.system && <label><input type="checkbox" style={{ width: 'auto' }} checked={editing.form.isActive} onChange={(e) => set('isActive', e.target.checked)} /> Active</label>}
            <div className="form-actions">
              <button type="submit" disabled={action.busy}>Save</button>
              <button type="button" className="secondary" onClick={() => setEditing(null)}>Cancel</button>
            </div>
          </form>
        </Panel>
      )}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>Code</th><th>Name</th><th>Type</th><th>System use</th><th>Status</th><th /></tr></thead>
          <tbody>
            {list.data?.map((a) => (
              <tr key={a.id}>
                <td>{a.code}</td>
                <td>{a.name}</td>
                <td>{a.type}</td>
                <td className="muted">{a.systemTag !== 'None' ? humanize(a.systemTag) : ''}</td>
                <td>{a.isActive ? 'Active' : <span className="muted">Inactive</span>}</td>
                <td className="num">
                  {canWrite && (
                    <button className="link" onClick={() => setEditing({
                      id: a.id, system: a.systemTag !== 'None',
                      form: { code: a.code, name: a.name, type: a.type, description: a.description ?? '', isActive: a.isActive },
                    })}>Edit</button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}
