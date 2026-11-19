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

export default function ExportsPage() {
  const { session, canWrite } = useAuth();
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const { busy, error, run } = useAction();

  if (!canWrite) return <ErrorBanner message="Only administrators and accountants can export data." />;

  return (
    <>
      <PageHeader title="Data Export" />
      <p className="muted">Financial statements (balance sheet, income statement, profit and loss, cash flow) are on the <a href="/reports">Reports</a> page.</p>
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
