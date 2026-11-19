import { useState } from 'react';
import { download, qs } from '../api';
import { ErrorBanner, PageHeader, Panel } from '../components/ui';
import { addDaysIso, todayIso } from '../format';
import { useAction } from '../hooks';

type ReportKey = 'balance-sheet' | 'income-statement' | 'profit-and-loss' | 'cash-flow';
type Columns = 'total' | 'month' | 'quarter' | 'year';
type Format = 'pdf' | 'xlsx' | 'csv';

const reports: { key: ReportKey; title: string; description: string; columns: Columns | null }[] = [
  { key: 'income-statement', title: 'Income statement', description: 'Revenue, cost of goods sold, gross profit, operating expenses and net income for the period, with % of revenue and a comparison to the same period last year.', columns: null },
  { key: 'profit-and-loss', title: 'Profit and loss', description: 'The same lines broken out by month, quarter or year, with a total. Useful for trends and seasonality.', columns: 'month' },
  { key: 'balance-sheet', title: 'Balance sheet', description: 'Assets, liabilities and equity at the end of the range, or at the end of each month, quarter or year in it. Major problems are highlighted.', columns: 'year' },
  { key: 'cash-flow', title: 'Cash flow statement', description: 'Where cash came from and went: operating, investing and financing activities, reconciled to the cash balance.', columns: 'total' },
];

const formats: { key: Format; label: string }[] = [
  { key: 'pdf', label: 'PDF' },
  { key: 'xlsx', label: 'Excel (.xlsx)' },
  { key: 'csv', label: 'CSV' },
];

function presets(today: string): { label: string; from: string; to: string }[] {
  const [y, m] = today.split('-').map(Number);
  const pad = (n: number) => String(n).padStart(2, '0');
  const monthStart = `${y}-${pad(m)}-01`;
  const lastMonthEnd = addDaysIso(monthStart, -1);
  const quarterStart = `${y}-${pad(Math.floor((m - 1) / 3) * 3 + 1)}-01`;
  return [
    { label: 'This month', from: monthStart, to: today },
    { label: 'Last month', from: `${lastMonthEnd.slice(0, 8)}01`, to: lastMonthEnd },
    { label: 'This quarter', from: quarterStart, to: today },
    { label: 'Year to date', from: `${y}-01-01`, to: today },
    { label: 'Last year', from: `${y - 1}-01-01`, to: `${y - 1}-12-31` },
    { label: 'Last 12 months', from: addDaysIso(`${y - 1}${today.slice(4)}`, 1), to: today },
  ];
}

/** Financial statements for any date range, downloaded as PDF, Excel or CSV. */
export default function ReportsPage() {
  const today = todayIso();
  const [report, setReport] = useState<ReportKey>('income-statement');
  const [from, setFrom] = useState(`${today.slice(0, 4)}-01-01`);
  const [to, setTo] = useState(today);
  const [columns, setColumns] = useState<Partial<Record<ReportKey, Columns>>>({});
  const { busy, error, run } = useAction();
  const current = reports.find((r) => r.key === report)!;
  const split = current.columns ? columns[report] ?? current.columns : null;
  const invalid = !from || !to || from > to ? 'The start date must be on or before the end date.' : null;

  const get = (format: Format) => void run(() => download(`/reports/${report}${qs({ from, to, columns: split, format })}`));

  return (
    <>
      <PageHeader title="Reports" />
      <Panel title="Financial statements">
        <div className="report-options" role="radiogroup" aria-label="Report">
          {reports.map((r) => (
            <label key={r.key} className={`report-option${report === r.key ? ' selected' : ''}`}>
              <input type="radio" name="report" value={r.key} checked={report === r.key} onChange={() => setReport(r.key)} />
              <span><strong>{r.title}</strong><span className="muted">{r.description}</span></span>
            </label>
          ))}
        </div>

        <div className="inline" style={{ margin: '1rem 0 0.5rem' }}>
          <label className="muted">From <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} style={{ width: 160 }} aria-label="From" /></label>
          <label className="muted">To <input type="date" value={to} onChange={(e) => setTo(e.target.value)} style={{ width: 160 }} aria-label="To" /></label>
          {split && (
            <label className="muted">Columns
              <select value={split} onChange={(e) => setColumns({ ...columns, [report]: e.target.value as Columns })} style={{ width: 150 }} aria-label="Columns">
                <option value="total">{report === 'balance-sheet' ? 'End date only' : 'Total only'}</option>
                <option value="month">By month</option>
                <option value="quarter">By quarter</option>
                <option value="year">By year</option>
              </select>
            </label>
          )}
        </div>
        <div className="inline" style={{ marginBottom: '1rem' }}>
          {presets(today).map((p) => (
            <button key={p.label} type="button" className="secondary small" onClick={() => { setFrom(p.from); setTo(p.to); }}>{p.label}</button>
          ))}
        </div>

        {invalid && <p className="muted" role="status">{invalid}</p>}
        <ErrorBanner message={error} />
        <div className="form-actions">
          {formats.map((f) => (
            <button key={f.key} onClick={() => get(f.key)} disabled={busy || invalid !== null} className={f.key === 'pdf' ? '' : 'secondary'}>
              {busy ? 'Preparing…' : `Download ${f.label}`}
            </button>
          ))}
        </div>
        <p className="muted" style={{ marginTop: '0.75rem' }}>
          CSV files have one header row and plain numbers, so they open directly in Excel or import into Google Sheets.
          PDFs fit up to {14} columns; for more, choose quarters or years, or use Excel.
        </p>
      </Panel>
    </>
  );
}
