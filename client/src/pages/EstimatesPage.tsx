import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import DocumentForm, { newDocument, type DocumentFormValue } from '../components/DocumentForm';
import { ErrorBanner, Loading, PageHeader, Panel, StatusBadge } from '../components/ui';
import { formatDate, formatMoney } from '../format';
import { useAction, useAsync } from '../hooks';
import type { EstimateDto, EstimateStatus } from '../types';

const statuses: EstimateStatus[] = ['Draft', 'Sent', 'Accepted', 'Rejected', 'Converted'];

export default function EstimatesPage() {
  const { canWrite } = useAuth();
  const navigate = useNavigate();
  const [status, setStatus] = useState('');
  const list = useAsync(() => api.get<EstimateDto[]>(`/estimates${qs({ status })}`), [status]);
  const [editing, setEditing] = useState<{ id: string | null; value: DocumentFormValue } | null>(null);
  const action = useAction();

  const save = async (v: DocumentFormValue) => {
    const body = { clientId: v.partyId, issueDate: v.issueDate, expiryDate: v.secondDate || null, notes: v.notes || null, taxRate: v.taxRate, lines: v.lines };
    const ok = await action.run(() => (editing?.id ? api.put(`/estimates/${editing.id}`, body) : api.post('/estimates', body)));
    if (ok) { setEditing(null); list.reload(); }
  };

  const act = async (e: EstimateDto, verb: 'send' | 'accept' | 'reject') => {
    if (await action.run(() => api.post(`/estimates/${e.id}/${verb}`))) list.reload();
  };

  const convert = async (e: EstimateDto) => {
    if (!confirm(`Convert estimate #${e.number} into a draft invoice?`)) return;
    if (await action.run(() => api.post(`/estimates/${e.id}/convert`))) navigate('/invoices');
  };

  const remove = async (e: EstimateDto) => {
    if (!confirm(`Delete estimate #${e.number}?`)) return;
    if (await action.run(() => api.del(`/estimates/${e.id}`))) list.reload();
  };

  const edit = (e: EstimateDto) => setEditing({
    id: e.id,
    value: { partyId: e.clientId, issueDate: e.issueDate, secondDate: e.expiryDate ?? '', notes: e.notes ?? '', taxRate: e.taxRate, estimateId: '', accountId: '',
      lines: e.lines.map(({ description, quantity, unitPrice }) => ({ description, quantity, unitPrice })) },
  });

  return (
    <>
      <PageHeader title="Estimates">
        <select value={status} onChange={(e) => setStatus(e.target.value)} style={{ width: 160 }} aria-label="Filter by status">
          <option value="">All statuses</option>
          {statuses.map((s) => <option key={s}>{s}</option>)}
        </select>
        {canWrite && <button onClick={() => setEditing({ id: null, value: newDocument(30) })}>New estimate</button>}
      </PageHeader>
      <ErrorBanner message={editing ? null : action.error ?? list.error} />

      {editing && (
        <Panel title={editing.id ? 'Edit estimate' : 'New estimate'} onClose={() => setEditing(null)}>
          <DocumentForm kind="estimate" initial={editing.value}
            busy={action.busy} error={action.error} onSubmit={(v) => void save(v)} onCancel={() => setEditing(null)} />
        </Panel>
      )}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>#</th><th>Client</th><th>Date</th><th>Expires</th><th>Status</th><th className="num">Total</th><th /></tr></thead>
          <tbody>
            {list.data?.map((e) => (
              <tr key={e.id}>
                <td>EST-{e.number}</td>
                <td>{e.clientName}</td>
                <td>{formatDate(e.issueDate)}</td>
                <td>{formatDate(e.expiryDate)}</td>
                <td><StatusBadge status={e.status} /></td>
                <td className="num">{formatMoney(e.total)}</td>
                <td className="num">
                  {canWrite && (
                    <>
                      {(e.status === 'Draft' || e.status === 'Sent') && <button className="link" onClick={() => edit(e)}>Edit</button>}
                      {e.status === 'Draft' && <button className="link" onClick={() => void act(e, 'send')}>Mark sent</button>}
                      {(e.status === 'Draft' || e.status === 'Sent') && <button className="link" onClick={() => void act(e, 'accept')}>Accept</button>}
                      {(e.status === 'Draft' || e.status === 'Sent') && <button className="link danger" onClick={() => void act(e, 'reject')}>Reject</button>}
                      {['Draft', 'Sent', 'Accepted'].includes(e.status) && <button className="link" onClick={() => void convert(e)}>Convert to invoice</button>}
                      {e.status === 'Draft' && <button className="link danger" onClick={() => void remove(e)}>Delete</button>}
                    </>
                  )}
                </td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={7} className="muted">No estimates.</td></tr>}
          </tbody>
        </table>
      </div>
    </>
  );
}

