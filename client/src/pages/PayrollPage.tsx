import { useState, type FormEvent } from 'react';
import { api, qs } from '../api';
import { useAuth } from '../auth';
import NumberInput from '../components/NumberInput';
import { ErrorBanner, Field, Loading, PageHeader, Panel } from '../components/ui';
import { addDaysIso, formatDate, formatMoney, todayIso } from '../format';
import { useAction, useAsync } from '../hooks';
import type { EmployeeDto, EstimateDto, HoursSummaryDto, JobCostDto, PayrollPreviewDto, PayrollRunDto, TimecardDto } from '../types';

type Tab = 'timecards' | 'hours' | 'jobs' | 'runs' | 'employees';
const tabs: [Tab, string][] = [['timecards', 'Timecards'], ['hours', 'Billable hours'], ['jobs', 'Job costs'], ['runs', 'Payroll runs'], ['employees', 'Employees']];

const hours = (n: number) => n.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const percent = (n: number) => `${(n * 100).toFixed(1)}%`;

/** Monday of the week containing an ISO date. */
function mondayOf(iso: string): string {
  const [y, m, d] = iso.split('-').map(Number);
  const day = new Date(y, m - 1, d).getDay(); // 0 = Sunday
  return addDaysIso(iso, day === 0 ? -6 : 1 - day);
}

/** Employees, timecards, billable hours, job costs and payroll runs. Administrators and accountants only. */
export default function PayrollPage() {
  const { canWrite } = useAuth();
  const [tab, setTab] = useState<Tab>('timecards');
  if (!canWrite) return <ErrorBanner message="Only administrators and accountants can see payroll." />;
  return (
    <>
      <PageHeader title="Payroll" />
      <div className="tabs" role="tablist">
        {tabs.map(([key, label]) => (
          <button key={key} role="tab" aria-selected={tab === key} className={tab === key ? 'active' : ''} onClick={() => setTab(key)}>{label}</button>
        ))}
      </div>
      {tab === 'timecards' && <Timecards />}
      {tab === 'hours' && <BillableHours />}
      {tab === 'jobs' && <JobCosts />}
      {tab === 'runs' && <PayrollRuns />}
      {tab === 'employees' && <Employees />}
    </>
  );
}

function Timecards() {
  const [week, setWeek] = useState(mondayOf(todayIso()));
  const [employeeId, setEmployeeId] = useState('');
  const employees = useAsync(() => api.get<EmployeeDto[]>('/employees?includeInactive=false'));
  const jobs = useAsync(async () => (await api.get<EstimateDto[]>('/estimates'))
    .filter((e) => e.status === 'Accepted' || e.status === 'Converted').sort((a, b) => b.number - a.number));
  const cards = useAsync(() => api.get<TimecardDto[]>(`/timecards${qs({ from: week, to: addDaysIso(week, 6), employeeId })}`), [week, employeeId]);
  const blank = { employeeId: '', date: todayIso(), hours: 8, billable: true, estimateId: '', description: '' };
  const [form, setForm] = useState(blank);
  const action = useAction();

  const add = async (e: FormEvent) => {
    e.preventDefault();
    const ok = await action.run(() => api.post('/timecards', {
      ...form, estimateId: form.estimateId || null, description: form.description || null, billable: form.billable && !!form.estimateId,
    }));
    if (ok) { setForm({ ...blank, employeeId: form.employeeId, date: form.date }); cards.reload(); }
  };
  const remove = (id: string) => void action.run(async () => { await api.del(`/timecards/${id}`); cards.reload(); });
  const list = cards.data ?? [];
  const total = list.reduce((s, c) => s + c.hours, 0);
  const billable = list.filter((c) => c.billable).reduce((s, c) => s + c.hours, 0);

  return (
    <>
      <Panel title="Add time">
        <form onSubmit={(e) => void add(e)}>
          <div className="form-grid">
            <Field label="Employee">
              <select value={form.employeeId} onChange={(e) => setForm({ ...form, employeeId: e.target.value })} required aria-label="Employee">
                <option value="">Select…</option>
                {employees.data?.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
              </select>
            </Field>
            <Field label="Date"><input type="date" value={form.date} onChange={(e) => setForm({ ...form, date: e.target.value })} required /></Field>
            <Field label="Hours"><NumberInput min="0.25" max="24" step="0.25" value={form.hours} onValueChange={(v) => setForm({ ...form, hours: v })} required aria-label="Hours" /></Field>
            <Field label="Job">
              <select value={form.estimateId} onChange={(e) => setForm({ ...form, estimateId: e.target.value })} aria-label="Job">
                <option value="">None (shop, travel, estimating…)</option>
                {jobs.data?.map((j) => <option key={j.id} value={j.id}>#{j.number} · {j.clientName}{j.notes ? ` · ${j.notes}` : ''}</option>)}
              </select>
            </Field>
            <Field label="Description"><input value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} maxLength={200} /></Field>
            <label className="field" style={{ justifyContent: 'flex-end' }}>
              <span>Billable</span>
              <input type="checkbox" checked={form.billable && !!form.estimateId} disabled={!form.estimateId}
                onChange={(e) => setForm({ ...form, billable: e.target.checked })} style={{ width: 'auto' }} aria-label="Billable" />
            </label>
          </div>
          <ErrorBanner message={action.error ?? employees.error ?? jobs.error} />
          <div className="form-actions"><button type="submit" disabled={action.busy}>Add time</button></div>
        </form>
      </Panel>

      <Panel title="Timecards">
        <div className="inline" style={{ marginBottom: '0.75rem' }}>
          <button className="secondary small" onClick={() => setWeek(addDaysIso(week, -7))}>← Previous week</button>
          <label className="muted">Week of <input type="date" value={week} onChange={(e) => e.target.value && setWeek(mondayOf(e.target.value))} style={{ width: 160 }} /></label>
          <button className="secondary small" onClick={() => setWeek(addDaysIso(week, 7))}>Next week →</button>
          <select value={employeeId} onChange={(e) => setEmployeeId(e.target.value)} aria-label="Filter by employee" style={{ width: 200 }}>
            <option value="">All employees</option>
            {employees.data?.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}
          </select>
        </div>
        <ErrorBanner message={cards.error} />
        <Loading show={cards.loading && !cards.data} />
        <div className="table-wrap">
          <table>
            <thead><tr><th>Date</th><th>Employee</th><th>Job</th><th>Description</th><th className="num">Hours</th><th>Billable</th><th className="num">Cost</th><th>Status</th><th /></tr></thead>
            <tbody>
              {list.map((c) => (
                <tr key={c.id}>
                  <td>{formatDate(c.date)}</td>
                  <td>{c.employeeName}</td>
                  <td>{c.estimateNumber ? `#${c.estimateNumber} · ${c.clientName}` : '—'}</td>
                  <td className="muted">{c.description}</td>
                  <td className="num">{hours(c.hours)}</td>
                  <td>{c.billable ? 'Yes' : ''}</td>
                  <td className="num">{formatMoney(c.cost)}</td>
                  <td><span className={`status ${c.payrollRunId ? 'status-paid' : ''}`}>{c.payrollRunId ? 'Paid' : 'Unpaid'}</span></td>
                  <td>{!c.payrollRunId && <button className="link" onClick={() => remove(c.id)} aria-label={`Delete ${c.employeeName} ${c.date}`}>Delete</button>}</td>
                </tr>
              ))}
              {list.length === 0 && !cards.loading && <tr><td colSpan={9} className="muted">No time recorded this week.</td></tr>}
            </tbody>
            {list.length > 0 && (
              <tfoot><tr><th colSpan={4}>Total ({hours(billable)} billable)</th><th className="num">{hours(total)}</th><th /><th className="num">{formatMoney(list.reduce((s, c) => s + c.cost, 0))}</th><th colSpan={2} /></tr></tfoot>
            )}
          </table>
        </div>
      </Panel>
    </>
  );
}

function RangePicker({ from, to, onChange }: { from: string; to: string; onChange: (from: string, to: string) => void }) {
  return (
    <div className="inline" style={{ marginBottom: '0.75rem' }}>
      <label className="muted">From <input type="date" value={from} onChange={(e) => e.target.value && onChange(e.target.value, to)} style={{ width: 160 }} /></label>
      <label className="muted">To <input type="date" value={to} onChange={(e) => e.target.value && onChange(from, e.target.value)} style={{ width: 160 }} /></label>
    </div>
  );
}

function BillableHours() {
  const [range, setRange] = useState({ from: `${todayIso().slice(0, 4)}-01-01`, to: todayIso() });
  const summary = useAsync(() => api.get<HoursSummaryDto>(`/payroll/hours${qs(range)}`), [range.from, range.to]);
  const s = summary.data;
  return (
    <Panel title="Billable hours by employee">
      <RangePicker from={range.from} to={range.to} onChange={(from, to) => setRange({ from, to })} />
      <ErrorBanner message={summary.error} />
      <Loading show={summary.loading && !s} />
      {s && (
        <div className="table-wrap">
          <table>
            <thead><tr><th>Employee</th><th>Title</th><th className="num">Hours</th><th className="num">Billable</th><th className="num">Non-billable</th><th className="num">Utilization</th><th className="num">Labor cost</th><th className="num">Billable value</th></tr></thead>
            <tbody>
              {s.rows.map((r) => (
                <tr key={r.employeeId}>
                  <td>{r.employeeName}</td><td className="muted">{r.title}</td>
                  <td className="num">{hours(r.totalHours)}</td><td className="num">{hours(r.billableHours)}</td><td className="num">{hours(r.nonBillableHours)}</td>
                  <td className="num">{percent(r.utilization)}</td><td className="num">{formatMoney(r.laborCost)}</td><td className="num">{formatMoney(r.billableValue)}</td>
                </tr>
              ))}
              {s.rows.length === 0 && <tr><td colSpan={8} className="muted">No time recorded in this range.</td></tr>}
            </tbody>
            {s.rows.length > 0 && (
              <tfoot><tr><th colSpan={2}>Total</th><th className="num">{hours(s.totalHours)}</th><th className="num">{hours(s.billableHours)}</th>
                <th className="num">{hours(s.totalHours - s.billableHours)}</th><th className="num">{percent(s.utilization)}</th>
                <th className="num">{formatMoney(s.laborCost)}</th><th className="num">{formatMoney(s.billableValue)}</th></tr></tfoot>
            )}
          </table>
        </div>
      )}
    </Panel>
  );
}

function JobCosts() {
  const [range, setRange] = useState({ from: addDaysIso(todayIso(), -365), to: todayIso() });
  const jobs = useAsync(() => api.get<JobCostDto[]>(`/payroll/job-costs${qs(range)}`), [range.from, range.to]);
  const done = (jobs.data ?? []).filter((j) => j.invoiced);
  const price = done.reduce((s, j) => s + j.price, 0);
  const profit = done.reduce((s, j) => s + j.profit, 0);
  return (
    <Panel title="Job costs">
      <p className="muted">Estimate price against materials (purchase orders) and billable labor, for jobs whose estimate is dated in the range.</p>
      <RangePicker from={range.from} to={range.to} onChange={(from, to) => setRange({ from, to })} />
      <ErrorBanner message={jobs.error} />
      <Loading show={jobs.loading && !jobs.data} />
      {done.length > 0 && <p><strong>{done.length}</strong> completed jobs · revenue {formatMoney(price)} · profit {formatMoney(profit)} ({percent(price ? profit / price : 0)})</p>}
      <div className="table-wrap">
        <table>
          <thead><tr><th>Job</th><th>Client</th><th>Date</th><th>Status</th><th className="num">Price</th><th className="num">Materials</th><th className="num">Labor hrs</th><th className="num">Labor</th><th className="num">Profit</th><th className="num">Margin</th></tr></thead>
          <tbody>
            {(jobs.data ?? []).map((j) => (
              <tr key={j.estimateId}>
                <td>#{j.estimateNumber}</td><td>{j.clientName}</td><td>{formatDate(j.issueDate)}</td>
                <td><span className={`status ${j.invoiced ? 'status-converted' : 'status-sent'}`}>{j.invoiced ? 'Invoiced' : 'In progress'}</span></td>
                <td className="num">{formatMoney(j.price)}</td><td className="num">{formatMoney(j.materials)}</td><td className="num">{hours(j.laborHours)}</td>
                <td className="num">{formatMoney(j.labor)}</td><td className="num">{formatMoney(j.profit)}</td>
                <td className="num" style={{ color: j.invoiced && j.margin < 0.2 ? 'var(--danger)' : undefined }}>{percent(j.margin)}</td>
              </tr>
            ))}
            {jobs.data?.length === 0 && <tr><td colSpan={10} className="muted">No jobs in this range.</td></tr>}
          </tbody>
        </table>
      </div>
    </Panel>
  );
}

function PayrollRuns() {
  const runs = useAsync(() => api.get<PayrollRunDto[]>('/payroll/runs'));
  const last = runs.data?.[0];
  const defaultStart = last ? addDaysIso(last.periodEnd, 1) : mondayOf(addDaysIso(todayIso(), -14));
  const [period, setPeriod] = useState<{ periodStart: string; periodEnd: string; payDate: string } | null>(null);
  const p = period ?? { periodStart: defaultStart, periodEnd: addDaysIso(defaultStart, 13), payDate: addDaysIso(defaultStart, 18) };
  const [preview, setPreview] = useState<PayrollPreviewDto | null>(null);
  const action = useAction();
  const change = (next: typeof p) => { setPeriod(next); setPreview(null); };

  const doPreview = () => void action.run(async () => setPreview(await api.post<PayrollPreviewDto>('/payroll/preview', p)));
  const run = () => void action.run(async () => { await api.post<PayrollRunDto>('/payroll/runs', p); setPreview(null); setPeriod(null); runs.reload(); });

  return (
    <>
      <Panel title="Run payroll">
        <p className="muted">Pays gross wages for all unpaid time on or before the end of the period. Billable time posts to Direct Labor, other time to Wages Expense, paid from Cash.</p>
        <div className="inline" style={{ marginBottom: '0.75rem' }}>
          <label className="muted">Period start <input type="date" value={p.periodStart} onChange={(e) => change({ ...p, periodStart: e.target.value })} style={{ width: 160 }} /></label>
          <label className="muted">Period end <input type="date" value={p.periodEnd} onChange={(e) => change({ ...p, periodEnd: e.target.value })} style={{ width: 160 }} /></label>
          <label className="muted">Pay date <input type="date" value={p.payDate} onChange={(e) => change({ ...p, payDate: e.target.value })} style={{ width: 160 }} /></label>
          <button className="secondary" onClick={doPreview} disabled={action.busy}>Preview</button>
        </div>
        <ErrorBanner message={action.error} />
        {preview && (
          <>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Employee</th><th className="num">Hours</th><th className="num">Billable</th><th className="num">Direct labor</th><th className="num">Other wages</th><th className="num">Gross pay</th></tr></thead>
                <tbody>
                  {preview.lines.map((l) => (
                    <tr key={l.employeeId}><td>{l.employeeName}</td><td className="num">{hours(l.hours)}</td><td className="num">{hours(l.billableHours)}</td>
                      <td className="num">{formatMoney(l.directLabor)}</td><td className="num">{formatMoney(l.indirectWages)}</td><td className="num">{formatMoney(l.grossPay)}</td></tr>
                  ))}
                  {preview.lines.length === 0 && <tr><td colSpan={6} className="muted">No unpaid time through the end of this period.</td></tr>}
                </tbody>
                <tfoot><tr><th>Total</th><th className="num">{hours(preview.totalHours)}</th><th className="num">{hours(preview.billableHours)}</th>
                  <th className="num">{formatMoney(preview.directLabor)}</th><th className="num">{formatMoney(preview.indirectWages)}</th><th className="num">{formatMoney(preview.grossPay)}</th></tr></tfoot>
              </table>
            </div>
            <div className="form-actions">
              <button onClick={run} disabled={action.busy || preview.lines.length === 0}>Run payroll ({formatMoney(preview.grossPay)})</button>
            </div>
          </>
        )}
      </Panel>
      <Panel title="Payroll history">
        <ErrorBanner message={runs.error} />
        <Loading show={runs.loading && !runs.data} />
        <div className="table-wrap">
          <table>
            <thead><tr><th>#</th><th>Period</th><th>Paid</th><th className="num">Hours</th><th className="num">Billable</th><th className="num">Direct labor</th><th className="num">Other wages</th><th className="num">Gross pay</th></tr></thead>
            <tbody>
              {runs.data?.map((r) => (
                <tr key={r.id}><td>{r.number}</td><td>{formatDate(r.periodStart)} – {formatDate(r.periodEnd)}</td><td>{formatDate(r.payDate)}</td>
                  <td className="num">{hours(r.totalHours)}</td><td className="num">{hours(r.billableHours)}</td><td className="num">{formatMoney(r.directLabor)}</td>
                  <td className="num">{formatMoney(r.indirectWages)}</td><td className="num">{formatMoney(r.grossPay)}</td></tr>
              ))}
              {runs.data?.length === 0 && <tr><td colSpan={8} className="muted">No payroll has been run yet.</td></tr>}
            </tbody>
          </table>
        </div>
      </Panel>
    </>
  );
}

function Employees() {
  const list = useAsync(() => api.get<EmployeeDto[]>('/employees'));
  const blank = { name: '', email: '', title: '', hourlyRate: 0, billRate: 0, hireDate: todayIso(), isActive: true };
  const [editing, setEditing] = useState<string | null>(null);
  const [form, setForm] = useState(blank);
  const action = useAction();

  const edit = (e: EmployeeDto) => {
    setEditing(e.id);
    setForm({ name: e.name, email: e.email ?? '', title: e.title, hourlyRate: e.hourlyRate, billRate: e.billRate, hireDate: e.hireDate, isActive: e.isActive });
  };
  const save = async (ev: FormEvent) => {
    ev.preventDefault();
    const body = { ...form, email: form.email || null };
    const ok = await action.run(() => (editing && editing !== 'new' ? api.put(`/employees/${editing}`, body) : api.post('/employees', body)));
    if (ok) { setEditing(null); setForm(blank); list.reload(); }
  };

  return (
    <Panel title="Employees">
      {editing === null && <div className="form-actions" style={{ marginTop: 0, marginBottom: '0.75rem' }}><button onClick={() => { setEditing('new'); setForm(blank); }}>Add employee</button></div>}
      {editing !== null && (
        <form onSubmit={(e) => void save(e)} style={{ marginBottom: '1rem' }}>
          <div className="form-grid">
            <Field label="Name"><input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required maxLength={200} /></Field>
            <Field label="Title"><input value={form.title} onChange={(e) => setForm({ ...form, title: e.target.value })} required maxLength={100} /></Field>
            <Field label="Email (optional)"><input type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} /></Field>
            <Field label="Pay rate ($/hr)"><NumberInput min="0.01" step="0.01" value={form.hourlyRate} onValueChange={(v) => setForm({ ...form, hourlyRate: v })} required aria-label="Pay rate" /></Field>
            <Field label="Bill rate ($/hr)"><NumberInput min="0.01" step="0.01" value={form.billRate} onValueChange={(v) => setForm({ ...form, billRate: v })} required aria-label="Bill rate" /></Field>
            <Field label="Hire date"><input type="date" value={form.hireDate} onChange={(e) => setForm({ ...form, hireDate: e.target.value })} required /></Field>
            <label className="field" style={{ justifyContent: 'flex-end' }}>
              <span>Active</span>
              <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} style={{ width: 'auto' }} aria-label="Active" />
            </label>
          </div>
          <ErrorBanner message={action.error} />
          <div className="form-actions">
            <button type="submit" disabled={action.busy}>{editing === 'new' ? 'Add employee' : 'Save'}</button>
            <button type="button" className="secondary" onClick={() => setEditing(null)}>Cancel</button>
          </div>
        </form>
      )}
      <ErrorBanner message={list.error} />
      <div className="table-wrap">
        <table>
          <thead><tr><th>Name</th><th>Title</th><th className="num">Pay rate</th><th className="num">Bill rate</th><th>Hired</th><th>Status</th><th /></tr></thead>
          <tbody>
            {list.data?.map((e) => (
              <tr key={e.id}>
                <td>{e.name}</td><td>{e.title}</td><td className="num">{formatMoney(e.hourlyRate)}</td><td className="num">{formatMoney(e.billRate)}</td>
                <td>{formatDate(e.hireDate)}</td><td>{e.isActive ? 'Active' : 'Inactive'}</td>
                <td><button className="link" onClick={() => edit(e)}>Edit</button></td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={7} className="muted">No employees yet.</td></tr>}
          </tbody>
        </table>
      </div>
    </Panel>
  );
}
