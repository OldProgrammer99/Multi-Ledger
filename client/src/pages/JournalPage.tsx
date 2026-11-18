import { Fragment, useState, type FormEvent } from 'react';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import { ErrorBanner, Field, Loading, PageHeader, Panel, StatusBadge } from '../components/ui';
import { formatDate, formatMoney, humanize, round2, todayIso } from '../format';
import { useAction, useAsync } from '../hooks';
import type { AccountDto, JournalEntryDto, JournalLineInput } from '../types';

const blankLine = (): JournalLineInput => ({ accountId: '', debit: 0, credit: 0, description: '' });

export default function JournalPage() {
  const { canWrite } = useAuth();
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const list = useAsync(() => api.get<JournalEntryDto[]>(`/journal${qs({ from, to })}`), [from, to]);
  const accounts = useAsync(() => api.get<AccountDto[]>('/accounts?includeInactive=false'));
  const [expanded, setExpanded] = useState<string | null>(null);
  const [editing, setEditing] = useState<{ id: string | null; date: string; memo: string; lines: JournalLineInput[] } | null>(null);
  const action = useAction();

  const totals = editing
    ? { debit: round2(editing.lines.reduce((s, l) => s + (Number(l.debit) || 0), 0)), credit: round2(editing.lines.reduce((s, l) => s + (Number(l.credit) || 0), 0)) }
    : { debit: 0, credit: 0 };
  const balanced = totals.debit === totals.credit && totals.debit > 0;

  const setLine = (i: number, patch: Partial<JournalLineInput>) =>
    setEditing((s) => (s ? { ...s, lines: s.lines.map((l, idx) => (idx === i ? { ...l, ...patch } : l)) } : s));

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (!editing) return;
    const body = { date: editing.date, memo: editing.memo, lines: editing.lines.map((l) => ({ ...l, description: l.description || null })) };
    const ok = await action.run(() => (editing.id ? api.put(`/journal/${editing.id}`, body) : api.post('/journal', body)));
    if (ok) { setEditing(null); list.reload(); }
  };

  const post = async (j: JournalEntryDto) => {
    if (!confirm(`Post JE #${j.number}? Posted entries are permanent and can only be reversed.`)) return;
    if (await action.run(() => api.post(`/journal/${j.id}/post`))) list.reload();
  };
  const reverse = async (j: JournalEntryDto) => {
    if (!confirm(`Create a reversing entry for JE #${j.number}?`)) return;
    if (await action.run(() => api.post(`/journal/${j.id}/reverse`, {}))) list.reload();
  };
  const remove = async (j: JournalEntryDto) => {
    if (!confirm(`Delete draft JE #${j.number}?`)) return;
    if (await action.run(() => api.del(`/journal/${j.id}`))) list.reload();
  };

  return (
    <>
      <PageHeader title="General Journal">
        <label className="muted">From <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} style={{ width: 150 }} /></label>
        <label className="muted">To <input type="date" value={to} onChange={(e) => setTo(e.target.value)} style={{ width: 150 }} /></label>
        {canWrite && <button onClick={() => setEditing({ id: null, date: todayIso(), memo: '', lines: [blankLine(), blankLine()] })}>New entry</button>}
      </PageHeader>
      <ErrorBanner message={action.error ?? list.error ?? accounts.error} />

      {editing && (
        <Panel title={editing.id ? 'Edit journal entry' : 'New journal entry'} onClose={() => setEditing(null)}>
          <form onSubmit={(e) => void save(e)}>
            <div className="form-grid">
              <Field label="Date"><input type="date" value={editing.date} onChange={(e) => setEditing({ ...editing, date: e.target.value })} required /></Field>
              <Field label="Memo"><input value={editing.memo} onChange={(e) => setEditing({ ...editing, memo: e.target.value })} required /></Field>
            </div>
            <table>
              <thead><tr><th>Account</th><th>Description</th><th className="num">Debit</th><th className="num">Credit</th><th /></tr></thead>
              <tbody>
                {editing.lines.map((l, i) => (
                  <tr key={i}>
                    <td>
                      <select aria-label={`Line ${i + 1} account`} value={l.accountId} onChange={(e) => setLine(i, { accountId: e.target.value })} required>
                        <option value="">Select account…</option>
                        {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.code} · {a.name}</option>)}
                      </select>
                    </td>
                    <td><input value={l.description ?? ''} onChange={(e) => setLine(i, { description: e.target.value })} /></td>
                    <td className="num"><input aria-label={`Line ${i + 1} debit`} type="number" min="0" step="0.01" value={l.debit} onChange={(e) => setLine(i, { debit: Number(e.target.value), credit: Number(e.target.value) > 0 ? 0 : l.credit })} /></td>
                    <td className="num"><input aria-label={`Line ${i + 1} credit`} type="number" min="0" step="0.01" value={l.credit} onChange={(e) => setLine(i, { credit: Number(e.target.value), debit: Number(e.target.value) > 0 ? 0 : l.debit })} /></td>
                    <td>{editing.lines.length > 2 && <button type="button" className="link danger" onClick={() => setEditing({ ...editing, lines: editing.lines.filter((_, idx) => idx !== i) })}>Remove</button>}</td>
                  </tr>
                ))}
              </tbody>
              <tfoot>
                <tr className="total">
                  <td colSpan={2} className="num">Totals {balanced ? <span className="balanced">✓ balanced</span> : <span className="unbalanced">out of balance by {formatMoney(Math.abs(totals.debit - totals.credit))}</span>}</td>
                  <td className="num">{formatMoney(totals.debit)}</td>
                  <td className="num">{formatMoney(totals.credit)}</td>
                  <td />
                </tr>
              </tfoot>
            </table>
            <div className="form-actions">
              <button type="button" className="secondary" onClick={() => setEditing({ ...editing, lines: [...editing.lines, blankLine()] })}>+ Add line</button>
              <button type="submit" disabled={action.busy || !balanced}>Save draft</button>
              <button type="button" className="secondary" onClick={() => setEditing(null)}>Cancel</button>
            </div>
          </form>
        </Panel>
      )}

      <Loading show={list.loading && !list.data} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>JE #</th><th>Date</th><th>Memo</th><th>Source</th><th>Status</th><th className="num">Amount</th><th /></tr></thead>
          <tbody>
            {list.data?.map((j) => (
              <Fragment key={j.id}>
                <tr>
                  <td><button className="link" onClick={() => setExpanded(expanded === j.id ? null : j.id)}>{expanded === j.id ? '▾' : '▸'} {j.number}</button></td>
                  <td>{formatDate(j.date)}</td>
                  <td>{j.memo}{j.reversedById && <span className="badge">reversed</span>}</td>
                  <td>{humanize(j.source)}</td>
                  <td><StatusBadge status={j.status} /></td>
                  <td className="num">{formatMoney(j.totalDebits)}</td>
                  <td className="num">
                    {canWrite && j.status === 'Draft' && (
                      <>
                        {j.source === 'Manual' && <button className="link" onClick={() => setEditing({ id: j.id, date: j.date, memo: j.memo, lines: j.lines.map(({ accountId, debit, credit, description }) => ({ accountId, debit, credit, description })) })}>Edit</button>}
                        <button className="link" onClick={() => void post(j)}>Post</button>
                        <button className="link danger" onClick={() => void remove(j)}>Delete</button>
                      </>
                    )}
                    {canWrite && j.status === 'Posted' && j.source === 'Manual' && !j.reversedById && (
                      <button className="link" onClick={() => void reverse(j)}>Reverse</button>
                    )}
                  </td>
                </tr>
                {expanded === j.id && j.lines.map((l) => (
                  <tr key={l.id} className="sub">
                    <td />
                    <td colSpan={2}>{l.accountCode} · {l.accountName}{l.description && <span className="muted"> — {l.description}</span>}</td>
                    <td />
                    <td className="num">{l.debit ? formatMoney(l.debit) : ''}</td>
                    <td className="num">{l.credit ? formatMoney(l.credit) : ''}</td>
                    <td />
                  </tr>
                ))}
              </Fragment>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={7} className="muted">No journal entries.</td></tr>}
          </tbody>
        </table>
      </div>
    </>
  );
}
