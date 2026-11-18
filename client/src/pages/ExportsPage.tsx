import { useState } from 'react';
import { download, qs } from '../api';
import { useAuth } from '../auth';
import { ErrorBanner, PageHeader, Panel } from '../components/ui';
import { useAction } from '../hooks';

const datasets: { key: string; label: string; dated: boolean }[] = [
  { key: 'all', label: 'Complete export (ZIP of all datasets)', dated: true },
  { key: 'clients', label: 'Clients', dated: false },
  { key: 'vendors', label: 'Vendors', dated: false },
  { key: 'accounts', label: 'Chart of accounts', dated: false },
  { key: 'estimates', label: 'Estimates', dated: true },
  { key: 'invoices', label: 'Invoices', dated: true },
  { key: 'purchase-orders', label: 'Purchase orders', dated: true },
  { key: 'payments', label: 'Payments (received and paid out)', dated: true },
  { key: 'journal', label: 'General journal (one row per line)', dated: true },
  { key: 'trial-balance', label: 'Trial balance (as of "To" date)', dated: true },
];

const MAX_BALANCE_SHEET_YEARS = 10;

function BalanceSheetExport() {
  const thisYear = new Date().getFullYear();
  const years = Array.from({ length: 25 }, (_, i) => thisYear - i);
  const [fromYear, setFromYear] = useState(thisYear - 2);
  const [toYear, setToYear] = useState(thisYear);
  const { busy, error, run } = useAction();

  const problem = fromYear > toYear
    ? 'The first year must be on or before the last year.'
    : toYear - fromYear + 1 > MAX_BALANCE_SHEET_YEARS
      ? `Choose at most ${MAX_BALANCE_SHEET_YEARS} years.`
      : null;

  return (
    <Panel title="Balance sheet (Excel)">
      <p className="muted">
        Year-end balance sheets side by side, as of December 31 of each year ({thisYear} to date). Major problems, such as
        negative cash or liabilities exceeding assets, are highlighted and explained on a Review sheet in the workbook.
      </p>
      <div className="inline" style={{ marginBottom: '0.5rem' }}>
        <label className="muted">First year
          <select value={fromYear} onChange={(e) => setFromYear(Number(e.target.value))} style={{ width: 110 }}>
            {years.map((y) => <option key={y} value={y}>{y}</option>)}
          </select>
        </label>
        <label className="muted">Last year
          <select value={toYear} onChange={(e) => setToYear(Number(e.target.value))} style={{ width: 110 }}>
            {years.map((y) => <option key={y} value={y}>{y}</option>)}
          </select>
        </label>
        <button disabled={busy || problem !== null}
          onClick={() => void run(() => download(`/exports/balance-sheet${qs({ fromYear, toYear })}`))}>
          {busy ? 'Preparing…' : 'Download .xlsx'}
        </button>
      </div>
      {problem && <p className="muted" role="status">{problem}</p>}
      <ErrorBanner message={error} />
    </Panel>
  );
}

export default function ExportsPage() {
  const { session, canWrite } = useAuth();
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const { busy, error, run } = useAction();

  if (!canWrite) return <ErrorBanner message="Only administrators and accountants can export data." />;

  return (
    <>
      <PageHeader title="Data Export" />
      <BalanceSheetExport />
      <Panel title="Export your organization's data">
        <p className="muted">
          Exports contain only <strong>{session?.tenant.name}</strong> data. Files are CSV (UTF-8) and open in Excel or any spreadsheet.
        </p>
        <div className="inline" style={{ marginBottom: '1rem' }}>
          <label className="muted">From <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} style={{ width: 160 }} /></label>
          <label className="muted">To <input type="date" value={to} onChange={(e) => setTo(e.target.value)} style={{ width: 160 }} /></label>
          <span className="muted">(date range applies to dated datasets; leave blank for all)</span>
        </div>
        <ErrorBanner message={error} />
        <table>
          <tbody>
            {datasets.map((d) => (
              <tr key={d.key}>
                <td>{d.label}</td>
                <td className="num">
                  <button className="secondary small" disabled={busy}
                    onClick={() => void run(() => download(`/exports/${d.key}${d.dated ? qs({ from, to }) : ''}`))}>
                    Download
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </Panel>
    </>
  );
}
