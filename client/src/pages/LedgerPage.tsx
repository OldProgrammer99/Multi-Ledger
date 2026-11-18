import { useState } from 'react';
import { api, qs } from '../api';
import { ErrorBanner, Loading, PageHeader } from '../components/ui';
import { formatDate, formatMoney, todayIso } from '../format';
import { useAsync } from '../hooks';
import type { AccountDto, AccountLedgerDto, TrialBalanceDto } from '../types';

export default function LedgerPage() {
  const [tab, setTab] = useState<'trial' | 'account'>('trial');
  return (
    <>
      <PageHeader title="General Ledger" />
      <div className="tabs">
        <button className={tab === 'trial' ? 'active' : ''} onClick={() => setTab('trial')}>Trial balance</button>
        <button className={tab === 'account' ? 'active' : ''} onClick={() => setTab('account')}>Account detail</button>
      </div>
      {tab === 'trial' ? <TrialBalance /> : <AccountLedger />}
    </>
  );
}

function TrialBalance() {
  const [asOf, setAsOf] = useState(todayIso());
  const tb = useAsync(() => api.get<TrialBalanceDto>(`/ledger/trial-balance${qs({ asOf })}`), [asOf]);
  return (
    <>
      <div className="inline" style={{ marginBottom: '0.75rem' }}>
        <label className="muted">As of <input type="date" value={asOf} onChange={(e) => setAsOf(e.target.value)} style={{ width: 160 }} /></label>
        {tb.data && (tb.data.isBalanced ? <span className="balanced">✓ In balance</span> : <span className="unbalanced">Out of balance</span>)}
      </div>
      <ErrorBanner message={tb.error} />
      <Loading show={tb.loading && !tb.data} />
      {tb.data && (
        <div className="table-wrap">
          <table>
            <thead><tr><th>Code</th><th>Account</th><th>Type</th><th className="num">Debit</th><th className="num">Credit</th></tr></thead>
            <tbody>
              {tb.data.rows.map((r) => (
                <tr key={r.accountId}>
                  <td>{r.code}</td><td>{r.name}</td><td>{r.type}</td>
                  <td className="num">{r.debit ? formatMoney(r.debit) : ''}</td>
                  <td className="num">{r.credit ? formatMoney(r.credit) : ''}</td>
                </tr>
              ))}
              {tb.data.rows.length === 0 && <tr><td colSpan={5} className="muted">No posted activity.</td></tr>}
            </tbody>
            <tfoot>
              <tr className="total"><td colSpan={3}>Total</td><td className="num">{formatMoney(tb.data.totalDebit)}</td><td className="num">{formatMoney(tb.data.totalCredit)}</td></tr>
            </tfoot>
          </table>
        </div>
      )}
    </>
  );
}

function AccountLedger() {
  const accounts = useAsync(() => api.get<AccountDto[]>('/accounts'));
  const [accountId, setAccountId] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const ledger = useAsync(
    () => (accountId ? api.get<AccountLedgerDto>(`/ledger/accounts/${accountId}${qs({ from, to })}`) : Promise.resolve(undefined)),
    [accountId, from, to],
  );

  return (
    <>
      <div className="inline" style={{ marginBottom: '0.75rem' }}>
        <select value={accountId} onChange={(e) => setAccountId(e.target.value)} style={{ width: 280 }} aria-label="Account">
          <option value="">Select an account…</option>
          {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.code} · {a.name}</option>)}
        </select>
        <label className="muted">From <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} style={{ width: 150 }} /></label>
        <label className="muted">To <input type="date" value={to} onChange={(e) => setTo(e.target.value)} style={{ width: 150 }} /></label>
      </div>
      <ErrorBanner message={accounts.error ?? ledger.error} />
      {ledger.data && (
        <div className="table-wrap">
          <table>
            <thead><tr><th>Date</th><th>JE #</th><th>Memo</th><th className="num">Debit</th><th className="num">Credit</th><th className="num">Balance</th></tr></thead>
            <tbody>
              <tr className="sub"><td colSpan={5}>Opening balance</td><td className="num">{formatMoney(ledger.data.openingBalance)}</td></tr>
              {ledger.data.lines.map((l, i) => (
                <tr key={i}>
                  <td>{formatDate(l.date)}</td>
                  <td>{l.journalNumber}</td>
                  <td>{l.memo}{l.description && <span className="muted"> — {l.description}</span>}</td>
                  <td className="num">{l.debit ? formatMoney(l.debit) : ''}</td>
                  <td className="num">{l.credit ? formatMoney(l.credit) : ''}</td>
                  <td className="num">{formatMoney(l.runningBalance)}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr className="total">
                <td colSpan={3}>Closing balance</td>
                <td className="num">{formatMoney(ledger.data.totalDebits)}</td>
                <td className="num">{formatMoney(ledger.data.totalCredits)}</td>
                <td className="num">{formatMoney(ledger.data.closingBalance)}</td>
              </tr>
            </tfoot>
          </table>
        </div>
      )}
    </>
  );
}
