import { useState } from 'react';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import PaymentForm from '../components/PaymentForm';
import { ErrorBanner, Field, Loading, PageHeader, Panel, StatusBadge } from '../components/ui';
import { formatDate, formatMoney, humanize } from '../format';
import { useAction, useAsync } from '../hooks';
import type { InvoiceDto, PaymentDirection, PaymentDto, PurchaseOrderDto } from '../types';

export default function PaymentsPage() {
  const { canWrite } = useAuth();
  const [direction, setDirection] = useState('');
  const list = useAsync(() => api.get<PaymentDto[]>(`/payments${qs({ direction })}`), [direction]);
  const [recording, setRecording] = useState<PaymentDirection | null>(null);
  const [linking, setLinking] = useState<PaymentDto | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const done = (message: string) => {
    setRecording(null);
    setLinking(null);
    setNotice(message);
    list.reload();
  };

  return (
    <>
      <PageHeader title="Payments">
        <select value={direction} onChange={(e) => setDirection(e.target.value)} style={{ width: 160 }} aria-label="Filter by direction">
          <option value="">All payments</option>
          <option value="Incoming">Received</option>
          <option value="Outgoing">Paid out</option>
        </select>
        {canWrite && (
          <>
            <button onClick={() => { setNotice(null); setRecording('Incoming'); }}>Receive payment</button>
            <button onClick={() => { setNotice(null); setRecording('Outgoing'); }}>Make payment</button>
          </>
        )}
      </PageHeader>
      {notice && <div className="notice">{notice}</div>}
      <ErrorBanner message={list.error} />

      {recording && (
        <PaymentForm key={recording} direction={recording} onClose={() => setRecording(null)}
          onRecorded={(p) => done(`Payment #${p.number} of ${formatMoney(p.amount)} recorded.`)} />
      )}
      {linking && <LinkPanel payment={linking} onClose={() => setLinking(null)} onLinked={(p) => done(`Payment #${p.number} linked.`)} />}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>#</th><th>Date</th><th>Direction</th><th>Party</th><th>Linked to</th><th>Account</th><th>Method</th><th>Status</th><th className="num">Amount</th><th /></tr></thead>
          <tbody>
            {list.data?.map((p) => (
              <tr key={p.id}>
                <td>PMT-{p.number}</td>
                <td>{formatDate(p.date)}</td>
                <td>{p.direction === 'Incoming' ? 'Received' : 'Paid out'}</td>
                <td>{p.partyName || <span className="muted">—</span>}</td>
                <td>
                  {p.invoiceNumber ? `INV-${p.invoiceNumber}` : p.purchaseOrderNumber ? `PO-${p.purchaseOrderNumber}` : <span className="muted">Not linked</span>}
                </td>
                <td className="muted">{p.offsetAccountCode ? `${p.offsetAccountCode} · ${p.offsetAccountName}` : ''}</td>
                <td>{humanize(p.method)}{p.reference && <div className="muted">{p.reference}</div>}</td>
                <td><StatusBadge status={p.status} />{p.failureReason && <div className="muted">{p.failureReason}</div>}</td>
                <td className="num">{p.direction === 'Outgoing' ? `(${formatMoney(p.amount)})` : formatMoney(p.amount)}</td>
                <td className="num">
                  {canWrite && p.status === 'Succeeded' && !p.invoiceId && !p.purchaseOrderId && (
                    <button className="link" onClick={() => { setNotice(null); setLinking(p); }}>
                      {p.direction === 'Incoming' ? 'Apply to invoice' : 'Link to PO'}
                    </button>
                  )}
                </td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={10} className="muted">No payments recorded.</td></tr>}
          </tbody>
        </table>
      </div>
    </>
  );
}

/** Links an existing unlinked payment to an open invoice (incoming) or purchase order (outgoing). */
function LinkPanel({ payment, onClose, onLinked }: { payment: PaymentDto; onClose: () => void; onLinked: (p: PaymentDto) => void }) {
  const incoming = payment.direction === 'Incoming';
  const [docId, setDocId] = useState('');
  const { busy, error, run } = useAction();
  const docs = useAsync<{ id: string; label: string }[]>(async () => {
    const isOpen = (s: string, balance: number) => (s === 'Issued' || s === 'PartiallyPaid') && balance >= payment.amount;
    if (incoming) {
      const list = await api.get<InvoiceDto[]>(`/invoices${qs({ clientId: payment.clientId })}`);
      return list.filter((i) => isOpen(i.status, i.balanceDue))
        .map((i) => ({ id: i.id, label: `INV-${i.number} · ${i.clientName} · ${formatMoney(i.balanceDue)} due` }));
    }
    const list = await api.get<PurchaseOrderDto[]>('/purchase-orders');
    return list.filter((p) => isOpen(p.status, p.balanceDue) && (!payment.vendorId || p.vendorId === payment.vendorId))
      .map((p) => ({ id: p.id, label: `PO-${p.number} · ${p.vendorName} · ${formatMoney(p.balanceDue)} due` }));
  }, [payment.id]);

  const link = async () => {
    const box: { p?: PaymentDto } = {};
    const ok = await run(async () => {
      box.p = await api.post<PaymentDto>(`/payments/${payment.id}/link`, incoming ? { invoiceId: docId } : { purchaseOrderId: docId });
    });
    if (ok && box.p) onLinked(box.p);
  };

  return (
    <Panel title={`Link payment PMT-${payment.number} (${formatMoney(payment.amount)})`} onClose={onClose}>
      <ErrorBanner message={error ?? docs.error} />
      <p className="muted">
        The payment is applied to the document's balance. If it was originally posted to a different account
        ({payment.offsetAccountCode} · {payment.offsetAccountName}), a reclassifying journal entry is posted.
      </p>
      <div className="inline">
        <Field label={incoming ? 'Invoice' : 'Purchase order'}>
          <select value={docId} onChange={(e) => setDocId(e.target.value)} style={{ minWidth: 320 }} aria-label="Document to link">
            <option value="">Select…</option>
            {docs.data?.map((d) => <option key={d.id} value={d.id}>{d.label}</option>)}
          </select>
        </Field>
        <button disabled={!docId || busy} onClick={() => void link()}>Link</button>
        <button className="secondary" onClick={onClose}>Cancel</button>
      </div>
      {docs.data?.length === 0 && <p className="muted">No open {incoming ? 'invoices' : 'purchase orders'} with a balance of at least {formatMoney(payment.amount)}.</p>}
    </Panel>
  );
}
