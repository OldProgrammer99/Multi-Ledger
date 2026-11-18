import { useState } from 'react';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import DocumentForm, { newDocument, type DocumentFormValue } from '../components/DocumentForm';
import PaymentForm from '../components/PaymentForm';
import { ErrorBanner, Loading, PageHeader, Panel, StatusBadge } from '../components/ui';
import { formatDate, formatMoney, humanize } from '../format';
import { useAction, useAsync } from '../hooks';
import type { InvoiceDto, InvoiceStatus } from '../types';

const statuses: InvoiceStatus[] = ['Draft', 'Issued', 'PartiallyPaid', 'Paid', 'Void'];

export default function InvoicesPage() {
  const { canWrite } = useAuth();
  const [status, setStatus] = useState('');
  const list = useAsync(() => api.get<InvoiceDto[]>(`/invoices${qs({ status })}`), [status]);
  const [editing, setEditing] = useState<{ id: string | null; value: DocumentFormValue } | null>(null);
  const [paying, setPaying] = useState<InvoiceDto | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const action = useAction();

  const save = async (v: DocumentFormValue) => {
    const body = { clientId: v.partyId, issueDate: v.issueDate, dueDate: v.secondDate, notes: v.notes || null, taxRate: v.taxRate,
      lines: v.lines, estimateId: v.estimateId || null };
    const ok = await action.run(() => (editing?.id ? api.put(`/invoices/${editing.id}`, body) : api.post('/invoices', body)));
    if (ok) { setEditing(null); list.reload(); }
  };

  const issue = async (i: InvoiceDto) => {
    if (!confirm(`Issue invoice #${i.number} for ${formatMoney(i.total)}? This posts it to the general ledger and it can no longer be edited.`)) return;
    if (await action.run(() => api.post(`/invoices/${i.id}/issue`))) list.reload();
  };

  const voidInvoice = async (i: InvoiceDto) => {
    if (!confirm(`Void invoice #${i.number}? Any ledger postings will be reversed.`)) return;
    if (await action.run(() => api.post(`/invoices/${i.id}/void`))) list.reload();
  };

  const remove = async (i: InvoiceDto) => {
    if (!confirm(`Delete draft invoice #${i.number}?`)) return;
    if (await action.run(() => api.del(`/invoices/${i.id}`))) list.reload();
  };

  const edit = (i: InvoiceDto) => setEditing({
    id: i.id,
    value: { partyId: i.clientId, issueDate: i.issueDate, secondDate: i.dueDate, notes: i.notes ?? '', taxRate: i.taxRate,
      estimateId: i.estimateId ?? '', accountId: '',
      lines: i.lines.map(({ description, quantity, unitPrice }) => ({ description, quantity, unitPrice })) },
  });

  return (
    <>
      <PageHeader title="Invoices">
        <select value={status} onChange={(e) => setStatus(e.target.value)} style={{ width: 170 }} aria-label="Filter by status">
          <option value="">All statuses</option>
          {statuses.map((s) => <option key={s} value={s}>{humanize(s)}</option>)}
        </select>
        {canWrite && <button onClick={() => setEditing({ id: null, value: newDocument(30) })}>New invoice</button>}
      </PageHeader>
      {notice && <div className="notice">{notice}</div>}
      <ErrorBanner message={editing ? null : action.error ?? list.error} />

      {editing && (
        <Panel title={editing.id ? 'Edit invoice' : 'New invoice'} onClose={() => setEditing(null)}>
          <DocumentForm kind="invoice" initial={editing.value}
            busy={action.busy} error={action.error} onSubmit={(v) => void save(v)} onCancel={() => setEditing(null)} />
        </Panel>
      )}

      {paying && (
        <PaymentForm direction="Incoming" invoice={paying} onClose={() => setPaying(null)}
          onRecorded={(p) => { setPaying(null); setNotice(`Payment #${p.number} of ${formatMoney(p.amount)} recorded.`); list.reload(); }} />
      )}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>#</th><th>Client</th><th>Estimate</th><th>Issued</th><th>Due</th><th>Status</th><th className="num">Total</th><th className="num">Balance</th><th /></tr></thead>
          <tbody>
            {list.data?.map((i) => (
              <tr key={i.id}>
                <td>INV-{i.number}</td>
                <td>{i.clientName}</td>
                <td>{i.estimateNumber ? `EST-${i.estimateNumber}` : <span className="muted">—</span>}</td>
                <td>{formatDate(i.issueDate)}</td>
                <td>{formatDate(i.dueDate)}</td>
                <td><StatusBadge status={i.status} /></td>
                <td className="num">{formatMoney(i.total)}</td>
                <td className="num">{formatMoney(i.balanceDue)}</td>
                <td className="num">
                  {canWrite && (
                    <>
                      {i.status === 'Draft' && <button className="link" onClick={() => edit(i)}>Edit</button>}
                      {i.status === 'Draft' && <button className="link" onClick={() => void issue(i)}>Issue</button>}
                      {(i.status === 'Issued' || i.status === 'PartiallyPaid') && <button className="link" onClick={() => { setNotice(null); setPaying(i); }}>Record payment</button>}
                      {(i.status === 'Draft' || i.status === 'Issued') && <button className="link danger" onClick={() => void voidInvoice(i)}>Void</button>}
                      {i.status === 'Draft' && <button className="link danger" onClick={() => void remove(i)}>Delete</button>}
                    </>
                  )}
                </td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={9} className="muted">No invoices.</td></tr>}
          </tbody>
        </table>
      </div>
    </>
  );
}
