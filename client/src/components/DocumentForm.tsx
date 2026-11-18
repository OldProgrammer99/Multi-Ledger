import { useState, type FormEvent } from 'react';
import { api } from '../api';
import { useAsync } from '../hooks';
import { addDaysIso, formatMoney, todayIso } from '../format';
import type { AccountDto, ClientDto, EstimateDto, LineItemInput, VendorDto } from '../types';
import LineItemsEditor, { emptyLine } from './LineItemsEditor';
import { ErrorBanner, Field } from './ui';
import NumberInput from './NumberInput';

export type DocumentKind = 'estimate' | 'invoice' | 'purchaseOrder';

export interface DocumentFormValue {
  partyId: string;      // client (estimate/invoice) or vendor (purchase order)
  issueDate: string;    // issue date or order date
  secondDate: string;   // expiry (estimate), due (invoice) or expected (purchase order) date
  notes: string;
  taxRate: number;
  lines: LineItemInput[];
  estimateId: string;   // optional link (invoice, purchase order); '' = none
  accountId: string;    // purchase order charge account
}

export const newDocument = (days = 30): DocumentFormValue => ({
  partyId: '',
  issueDate: todayIso(),
  secondDate: addDaysIso(todayIso(), days),
  notes: '',
  taxRate: 0,
  lines: [emptyLine()],
  estimateId: '',
  accountId: '',
});

const settings = {
  estimate: { party: 'Client', first: 'Issue date', second: 'Expiry date', secondRequired: false, linkEstimate: false, account: false },
  invoice: { party: 'Client', first: 'Issue date', second: 'Due date', secondRequired: true, linkEstimate: true, account: false },
  purchaseOrder: { party: 'Vendor', first: 'Order date', second: 'Expected date', secondRequired: false, linkEstimate: true, account: true },
} as const;

interface Props {
  kind: DocumentKind;
  initial: DocumentFormValue;
  busy: boolean;
  error: string | null;
  onSubmit: (value: DocumentFormValue) => void;
  onCancel: () => void;
}

/** Shared editor for estimates, invoices and purchase orders. */
export default function DocumentForm({ kind, initial, busy, error, onSubmit, onCancel }: Props) {
  const cfg = settings[kind];
  const [value, setValue] = useState(initial);
  const parties = useAsync<{ id: string; name: string }[]>(
    () => (cfg.party === 'Vendor' ? api.get<VendorDto[]>('/vendors') : api.get<ClientDto[]>('/clients')),
    [cfg.party],
  );
  const estimates = useAsync(() => (cfg.linkEstimate ? api.get<EstimateDto[]>('/estimates') : Promise.resolve([] as EstimateDto[])), [cfg.linkEstimate]);
  const accounts = useAsync(() => (cfg.account ? api.get<AccountDto[]>('/accounts?includeInactive=false') : Promise.resolve([] as AccountDto[])), [cfg.account]);
  const set = <K extends keyof DocumentFormValue>(k: K, v: DocumentFormValue[K]) => setValue((s) => ({ ...s, [k]: v }));

  // An invoice may only link to an estimate for the same client; purchase orders may support any job.
  const linkable = (estimates.data ?? []).filter((e) =>
    e.status !== 'Rejected' && (kind !== 'invoice' || e.clientId === value.partyId));
  const chargeable = (accounts.data ?? []).filter((a) => (a.type === 'Expense' || a.type === 'Asset') && a.systemTag === 'None');

  // Changing an invoice's client drops an estimate link that belongs to a different client.
  const changeParty = (partyId: string) =>
    setValue((s) => {
      const linked = estimates.data?.find((e) => e.id === s.estimateId);
      const keep = kind !== 'invoice' || !linked || linked.clientId === partyId;
      return { ...s, partyId, estimateId: keep ? s.estimateId : '' };
    });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    onSubmit(value);
  };

  return (
    <form onSubmit={submit}>
      <ErrorBanner message={error ?? parties.error ?? estimates.error ?? accounts.error} />
      <div className="form-grid">
        <Field label={cfg.party}>
          <select value={value.partyId} onChange={(e) => changeParty(e.target.value)} required>
            <option value="">Select a {cfg.party.toLowerCase()}…</option>
            {parties.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
        </Field>
        <Field label={cfg.first}>
          <input type="date" value={value.issueDate} onChange={(e) => set('issueDate', e.target.value)} required />
        </Field>
        <Field label={cfg.second}>
          <input type="date" value={value.secondDate} onChange={(e) => set('secondDate', e.target.value)} required={cfg.secondRequired} />
        </Field>
        <Field label="Tax rate (%)">
          <NumberInput min="0" max="100" step="0.001" value={value.taxRate} onValueChange={(v) => set('taxRate', v)} />
        </Field>
        {cfg.linkEstimate && (
          <Field label="Linked estimate (optional)">
            <select value={value.estimateId} onChange={(e) => set('estimateId', e.target.value)} aria-label="Linked estimate">
              <option value="">None</option>
              {linkable.map((e) => (
                <option key={e.id} value={e.id}>EST-{e.number} · {e.clientName} · {formatMoney(e.total)}</option>
              ))}
            </select>
          </Field>
        )}
        {cfg.account && (
          <Field label="Charge to account">
            <select value={value.accountId} onChange={(e) => set('accountId', e.target.value)} required aria-label="Charge to account">
              <option value="">Select account…</option>
              {chargeable.map((a) => <option key={a.id} value={a.id}>{a.code} · {a.name}</option>)}
            </select>
          </Field>
        )}
      </div>
      <LineItemsEditor lines={value.lines} taxRate={value.taxRate} onChange={(lines) => set('lines', lines)} />
      <Field label="Notes">
        <textarea rows={2} value={value.notes} onChange={(e) => set('notes', e.target.value)} />
      </Field>
      <div className="form-actions">
        <button type="submit" disabled={busy}>Save</button>
        <button type="button" className="secondary" onClick={onCancel}>Cancel</button>
      </div>
    </form>
  );
}
