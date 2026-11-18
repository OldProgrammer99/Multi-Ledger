import { useState, type FormEvent } from 'react';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import { ErrorBanner, Field, Loading, PageHeader, Panel } from '../components/ui';
import { useAction, useAsync } from '../hooks';

/** Clients (who the organization bills) and vendors (who it buys from) share one screen. */
interface Party { id: string; name: string; email: string | null; phone: string | null; isActive: boolean; address: string | null }
interface Form { name: string; email: string; phone: string; address: string; isActive: boolean }

const config = {
  clients: { title: 'Clients', singular: 'client', addressKey: 'billingAddress', addressLabel: 'Billing address' },
  vendors: { title: 'Vendors', singular: 'vendor', addressKey: 'address', addressLabel: 'Address' },
} as const;

export default function PartiesPage({ kind }: { kind: keyof typeof config }) {
  const cfg = config[kind];
  const { canWrite } = useAuth();
  const [search, setSearch] = useState('');
  const [includeInactive, setIncludeInactive] = useState(false);
  const list = useAsync(async () => {
    const rows = await api.get<Record<string, unknown>[]>(`/${kind}${qs({ search, includeInactive })}`);
    return rows.map((r) => ({ ...r, address: (r[cfg.addressKey] as string | null) ?? null }) as Party);
  }, [kind, search, includeInactive]);
  const [editing, setEditing] = useState<{ id: string | null; form: Form } | null>(null);
  const action = useAction();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (!editing) return;
    const { address, ...rest } = editing.form;
    const body = { ...rest, [cfg.addressKey]: address };
    const ok = await action.run(() => (editing.id ? api.put(`/${kind}/${editing.id}`, body) : api.post(`/${kind}`, body)));
    if (ok) { setEditing(null); list.reload(); }
  };

  const remove = async (p: Party) => {
    if (!confirm(`Delete ${cfg.singular} "${p.name}"?`)) return;
    if (await action.run(() => api.del(`/${kind}/${p.id}`))) list.reload();
  };

  const set = (k: keyof Form, v: string | boolean) => setEditing((s) => (s ? { ...s, form: { ...s.form, [k]: v } } : s));
  const blank: Form = { name: '', email: '', phone: '', address: '', isActive: true };

  return (
    <>
      <PageHeader title={cfg.title}>
        <input placeholder="Search…" value={search} onChange={(e) => setSearch(e.target.value)} style={{ width: 200 }} />
        <label className="muted"><input type="checkbox" style={{ width: 'auto' }} checked={includeInactive} onChange={(e) => setIncludeInactive(e.target.checked)} /> Show inactive</label>
        {canWrite && <button onClick={() => setEditing({ id: null, form: blank })}>New {cfg.singular}</button>}
      </PageHeader>
      <ErrorBanner message={action.error ?? list.error} />

      {editing && (
        <Panel title={editing.id ? `Edit ${cfg.singular}` : `New ${cfg.singular}`} onClose={() => setEditing(null)}>
          <form onSubmit={(e) => void save(e)}>
            <div className="form-grid">
              <Field label="Name"><input value={editing.form.name} onChange={(e) => set('name', e.target.value)} required maxLength={200} /></Field>
              <Field label="Email"><input type="email" value={editing.form.email} onChange={(e) => set('email', e.target.value)} /></Field>
              <Field label="Phone"><input value={editing.form.phone} onChange={(e) => set('phone', e.target.value)} /></Field>
              <Field label={cfg.addressLabel}><input value={editing.form.address} onChange={(e) => set('address', e.target.value)} /></Field>
            </div>
            <label><input type="checkbox" style={{ width: 'auto' }} checked={editing.form.isActive} onChange={(e) => set('isActive', e.target.checked)} /> Active</label>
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
          <thead><tr><th>Name</th><th>Email</th><th>Phone</th><th>Status</th><th /></tr></thead>
          <tbody>
            {list.data?.map((p) => (
              <tr key={p.id}>
                <td>{p.name}</td>
                <td>{p.email}</td>
                <td>{p.phone}</td>
                <td>{p.isActive ? 'Active' : <span className="muted">Inactive</span>}</td>
                <td className="num">
                  {canWrite && (
                    <>
                      <button className="link" onClick={() => setEditing({ id: p.id, form: {
                        name: p.name, email: p.email ?? '', phone: p.phone ?? '', address: p.address ?? '', isActive: p.isActive } })}>Edit</button>
                      <button className="link danger" onClick={() => void remove(p)}>Delete</button>
                    </>
                  )}
                </td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={5} className="muted">No {kind} yet.</td></tr>}
          </tbody>
        </table>
      </div>
    </>
  );
}
