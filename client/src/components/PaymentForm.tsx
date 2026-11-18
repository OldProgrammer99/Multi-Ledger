import { useState, type FormEvent } from 'react';
import { ApiError, api } from '../api';
import { formatMoney, humanize, todayIso } from '../format';
import { useAction, useAsync } from '../hooks';
import type { AccountDto, ClientDto, InvoiceDto, OrganizationSettingsDto, PaymentDirection, PaymentDto, PaymentMethod, PurchaseOrderDto, VendorDto } from '../types';
import CheckWriter from './CheckWriter';
import NumberInput from './NumberInput';
import { ErrorBanner, Field, Panel } from './ui';

const methods: PaymentMethod[] = ['Cash', 'Check', 'BankTransfer', 'Card'];
const open = (s: string) => s === 'Issued' || s === 'PartiallyPaid';

interface Props {
  direction: PaymentDirection;
  /** Preselected document (from the Invoices or Purchase Orders page). */
  invoice?: InvoiceDto;
  purchaseOrder?: PurchaseOrderDto;
  onClose: () => void;
  onRecorded: (p: PaymentDto) => void;
}

/**
 * Records an incoming payment (optionally for an invoice) or an outgoing payment (optionally for a
 * purchase order). Unlinked payments may name a client/vendor and choose the account to post to.
 */
export default function PaymentForm({ direction, invoice, purchaseOrder, onClose, onRecorded }: Props) {
  const incoming = direction === 'Incoming';
  const [docId, setDocId] = useState(invoice?.id ?? purchaseOrder?.id ?? '');
  const [partyId, setPartyId] = useState('');
  const [accountId, setAccountId] = useState('');
  const [amount, setAmount] = useState(invoice?.balanceDue ?? purchaseOrder?.balanceDue ?? 0);
  const [date, setDate] = useState(todayIso());
  const [method, setMethod] = useState<PaymentMethod>('Check');
  const [reference, setReference] = useState('');
  const [memo, setMemo] = useState('');
  const [cardToken, setCardToken] = useState('tok_visa');
  const { busy, error, run } = useAction();
  const preset = !!(invoice || purchaseOrder);

  const docs = useAsync<{ id: string; label: string; balance: number; party: string }[]>(async () => {
    if (preset) return [];
    if (incoming) {
      const list = await api.get<InvoiceDto[]>('/invoices');
      return list.filter((i) => open(i.status)).map((i) => ({ id: i.id, label: `INV-${i.number} · ${i.clientName}`, balance: i.balanceDue, party: i.clientName }));
    }
    const list = await api.get<PurchaseOrderDto[]>('/purchase-orders');
    return list.filter((p) => open(p.status)).map((p) => ({ id: p.id, label: `PO-${p.number} · ${p.vendorName}`, balance: p.balanceDue, party: p.vendorName }));
  }, [incoming, preset]);
  // Only needed for the on-screen check; payments still work if this can't be loaded (paper defaults to blue).
  const settings = useAsync<OrganizationSettingsDto | undefined>(
    () => (incoming ? Promise.resolve(undefined) : api.get<OrganizationSettingsDto>('/organization/settings')), [incoming]);
  const parties = useAsync<{ id: string; name: string }[]>(() => (incoming ? api.get<ClientDto[]>('/clients') : api.get<VendorDto[]>('/vendors')), [incoming]);
  const accounts = useAsync(() => api.get<AccountDto[]>('/accounts?includeInactive=false'));

  const chooseDoc = (id: string) => {
    setDocId(id);
    const d = docs.data?.find((x) => x.id === id);
    if (d) setAmount(d.balance);
  };

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const box: { payment?: PaymentDto } = {};
    const linked = !!docId;
    const ok = await run(async () => {
      try {
        box.payment = await api.post<PaymentDto>('/payments', {
          direction, date, amount, method,
          reference: reference || null, memo: memo || null,
          invoiceId: incoming && linked ? docId : null,
          purchaseOrderId: !incoming && linked ? docId : null,
          clientId: incoming && !linked && partyId ? partyId : null,
          vendorId: !incoming && !linked && partyId ? partyId : null,
          accountId: accountId || null,
          cardToken: incoming && method === 'Card' ? cardToken : null,
        });
      } catch (err) {
        if (err instanceof ApiError && err.status === 422) {
          throw new Error(`Card payment failed: ${(err.data as PaymentDto).failureReason ?? 'declined'}`);
        }
        throw err;
      }
    });
    if (ok && box.payment) onRecorded(box.payment);
  };

  const title = invoice ? `Receive payment — INV-${invoice.number} (${invoice.clientName})`
    : purchaseOrder ? `Pay purchase order — PO-${purchaseOrder.number} (${purchaseOrder.vendorName})`
    : incoming ? 'Receive payment' : 'Make payment';
  const offsetAccounts = (accounts.data ?? []).filter((a) => a.systemTag !== 'Cash');
  const balance = invoice?.balanceDue ?? purchaseOrder?.balanceDue ?? docs.data?.find((d) => d.id === docId)?.balance;
  const writingCheck = !incoming && method === 'Check';
  const partySelect = (
    <select value={partyId} onChange={(e) => setPartyId(e.target.value)} aria-label="Party">
      <option value="">—</option>
      {parties.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
    </select>
  );
  const linkedPayee = purchaseOrder?.vendorName ?? docs.data?.find((d) => d.id === docId)?.party;

  return (
    <Panel title={title} onClose={onClose}>
      <form onSubmit={(e) => void submit(e)}>
        <ErrorBanner message={error ?? docs.error ?? parties.error ?? accounts.error} />
        {balance !== undefined && <p className="muted">Balance due: {formatMoney(balance)}</p>}
        <div className="form-grid">
          {!preset && (
            <Field label={incoming ? 'Apply to invoice (optional)' : 'Apply to purchase order (optional)'}>
              <select value={docId} onChange={(e) => chooseDoc(e.target.value)} aria-label="Linked document">
                <option value="">None — not linked</option>
                {docs.data?.map((d) => <option key={d.id} value={d.id}>{d.label} · {formatMoney(d.balance)} due</option>)}
              </select>
            </Field>
          )}
          {!docId && !writingCheck && (
            <Field label={incoming ? 'Received from (optional)' : 'Paid to (optional)'}>{partySelect}</Field>
          )}
          {(!docId || !incoming) && (
            <Field label={incoming ? 'Credit account' : docId ? 'Charge to account (default: PO account)' : 'Charge to account'}>
              <select value={accountId} onChange={(e) => setAccountId(e.target.value)} required={!incoming && !docId} aria-label="Account">
                <option value="">{incoming ? 'Customer Deposits (default)' : docId ? 'Purchase order account' : 'Select account…'}</option>
                {offsetAccounts.map((a) => <option key={a.id} value={a.id}>{a.code} · {a.name}</option>)}
              </select>
            </Field>
          )}
          {!writingCheck && (
            <>
              <Field label="Amount">
                <NumberInput step="0.01" min="0.01" max={balance} value={amount} onValueChange={setAmount} required aria-label="Amount" />
              </Field>
              <Field label="Date"><input type="date" value={date} onChange={(e) => setDate(e.target.value)} required /></Field>
            </>
          )}
          <Field label="Method">
            <select value={method} onChange={(e) => setMethod(e.target.value as PaymentMethod)} aria-label="Method">
              {methods.map((m) => <option key={m} value={m}>{humanize(m)}</option>)}
            </select>
          </Field>
          {!writingCheck && (
            <>
              <Field label="Reference (check #, etc.)"><input value={reference} onChange={(e) => setReference(e.target.value)} /></Field>
              <Field label="Memo"><input value={memo} onChange={(e) => setMemo(e.target.value)} /></Field>
            </>
          )}
          {incoming && method === 'Card' && (
            <Field label="Card token (from payment provider)">
              <input value={cardToken} onChange={(e) => setCardToken(e.target.value)} required />
            </Field>
          )}
        </div>
        {writingCheck && (
          <CheckWriter
            paper={settings.data?.checkPaperColor ?? 'Blue'}
            payerName={settings.data?.name ?? ''}
            payee={docId ? <span className="check-payee-name">{linkedPayee}</span> : partySelect}
            checkNumber={reference} onCheckNumber={setReference}
            date={date} onDate={setDate}
            amount={amount} onAmount={setAmount} maxAmount={balance}
            memo={memo} onMemo={setMemo}
          />
        )}
        {incoming && method === 'Card' && (
          <p className="muted">Development gateway: <code>tok_visa</code> succeeds, <code>tok_decline</code> is declined. Card numbers are never sent to this server.</p>
        )}
        <div className="form-actions">
          <button type="submit" disabled={busy}>{busy ? 'Processing…' : incoming ? 'Record receipt' : 'Record payment'}</button>
          <button type="button" className="secondary" onClick={onClose}>Cancel</button>
        </div>
      </form>
    </Panel>
  );
}
