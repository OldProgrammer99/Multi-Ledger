import { useState } from 'react';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import DocumentForm, { newDocument, type DocumentFormValue } from '../components/DocumentForm';
import PaymentForm from '../components/PaymentForm';
import { ErrorBanner, Loading, PageHeader, Panel, StatusBadge } from '../components/ui';
import { formatDate, formatMoney, humanize } from '../format';
import { useAction, useAsync } from '../hooks';
import type { PurchaseOrderDto, PurchaseOrderStatus } from '../types';

const statuses: PurchaseOrderStatus[] = ['Draft', 'Issued', 'PartiallyPaid', 'Paid', 'Cancelled'];

export default function PurchaseOrdersPage() {
  const { canWrite } = useAuth();
  const [status, setStatus] = useState('');
  const list = useAsync(() => api.get<PurchaseOrderDto[]>(`/purchase-orders${qs({ status })}`), [status]);
  const [editing, setEditing] = useState<{ id: string | null; value: DocumentFormValue } | null>(null);
  const [paying, setPaying] = useState<PurchaseOrderDto | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const action = useAction();

  const save = async (v: DocumentFormValue) => {
    const body = {
      vendorId: v.partyId, estimateId: v.estimateId || null, expenseAccountId: v.accountId,
      orderDate: v.issueDate, expectedDate: v.secondDate || null, notes: v.notes || null, taxRate: v.taxRate, lines: v.lines,
    };
    const ok = await action.run(() => (editing?.id ? api.put(`/purchase-orders/${editing.id}`, body) : api.post('/purchase-orders', body)));
    if (ok) { setEditing(null); list.reload(); }
  };

  const act = async (p: PurchaseOrderDto, verb: 'issue' | 'cancel', question: string) => {
    if (!confirm(question)) return;
    if (await action.run(() => api.post(`/purchase-orders/${p.id}/${verb}`))) list.reload();
  };

  const remove = async (p: PurchaseOrderDto) => {
    if (!confirm(`Delete draft PO-${p.number}?`)) return;
    if (await action.run(() => api.del(`/purchase-orders/${p.id}`))) list.reload();
  };

  const edit = (p: PurchaseOrderDto) => setEditing({
    id: p.id,
    value: { partyId: p.vendorId, issueDate: p.orderDate, secondDate: p.expectedDate ?? '', notes: p.notes ?? '', taxRate: p.taxRate,
      estimateId: p.estimateId ?? '', accountId: p.expenseAccountId,
      lines: p.lines.map(({ description, quantity, unitPrice }) => ({ description, quantity, unitPrice })) },
  });

  return (
    <>
      <PageHeader title="Purchase Orders">
        <select value={status} onChange={(e) => setStatus(e.target.value)} style={{ width: 170 }} aria-label="Filter by status">
          <option value="">All statuses</option>
          {statuses.map((s) => <option key={s} value={s}>{humanize(s)}</option>)}
        </select>
        {canWrite && <button onClick={() => setEditing({ id: null, value: newDocument(14) })}>New purchase order</button>}
      </PageHeader>
      <p className="muted" style={{ marginTop: 0 }}>
        Purchase orders are commitments and don't post to the ledger. Payments made against them post to the order's account.
      </p>
      {notice && <div className="notice">{notice}</div>}
      <ErrorBanner message={editing ? null : action.error ?? list.error} />

      {editing && (
        <Panel title={editing.id ? 'Edit purchase order' : 'New purchase order'} onClose={() => setEditing(null)}>
          <DocumentForm kind="purchaseOrder" initial={editing.value}
            busy={action.busy} error={action.error} onSubmit={(v) => void save(v)} onCancel={() => setEditing(null)} />
        </Panel>
      )}

      {paying && (
        <PaymentForm direction="Outgoing" purchaseOrder={paying} onClose={() => setPaying(null)}
          onRecorded={(p) => { setPaying(null); setNotice(`Payment #${p.number} of ${formatMoney(p.amount)} recorded.`); list.reload(); }} />
      )}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>#</th><th>Vendor</th><th>Estimate</th><th>Account</th><th>Ordered</th><th>Expected</th><th>Status</th><th className="num">Total</th><th className="num">Balance</th><th /></tr></thead>
          <tbody>
            {list.data?.map((p) => (
              <tr key={p.id}>
                <td>PO-{p.number}</td>
                <td>{p.vendorName}</td>
                <td>{p.estimateNumber ? `EST-${p.estimateNumber}` : <span className="muted">—</span>}</td>
                <td>{p.expenseAccountCode}</td>
                <td>{formatDate(p.orderDate)}</td>
                <td>{formatDate(p.expectedDate)}</td>
                <td><StatusBadge status={p.status} /></td>
                <td className="num">{formatMoney(p.total)}</td>
                <td className="num">{formatMoney(p.balanceDue)}</td>
                <td className="num">
                  {canWrite && (
                    <>
                      {p.status === 'Draft' && <button className="link" onClick={() => edit(p)}>Edit</button>}
                      {p.status === 'Draft' && <button className="link" onClick={() => void act(p, 'issue', `Issue PO-${p.number} to ${p.vendorName}? It can no longer be edited.`)}>Issue</button>}
                      {(p.status === 'Issued' || p.status === 'PartiallyPaid') && <button className="link" onClick={() => { setNotice(null); setPaying(p); }}>Pay</button>}
                      {(p.status === 'Draft' || p.status === 'Issued') && <button className="link danger" onClick={() => void act(p, 'cancel', `Cancel PO-${p.number}?`)}>Cancel</button>}
                      {p.status === 'Draft' && <button className="link danger" onClick={() => void remove(p)}>Delete</button>}
                    </>
                  )}
                </td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={10} className="muted">No purchase orders.</td></tr>}
          </tbody>
        </table>
      </div>
    </>
  );
}
