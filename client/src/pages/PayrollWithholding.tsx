import { Fragment, useState, type FormEvent } from 'react';
import { api, download } from '../api';
import { useAuth } from '../auth';
import NumberInput from '../components/NumberInput';
import { ErrorBanner, Field, Loading, Panel } from '../components/ui';
import { addDaysIso, formatDate, formatMoney, todayIso } from '../format';
import { useAction, useAsync } from '../hooks';
import type {
  DeferralType, EmployeeDto, EmployeeTaxProfile, FederalFilingStatus, OtherTaxDto, PayStubDto, PayStubLineDto, PayrollPreviewDto, PayrollRunDto,
  PayrollSettingsDto, StateFilingStatus, StateTaxMethod, W2BatchDto, W4Version,
} from '../types';

const hours = (n: number) => n.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** Amber list of warnings; renders nothing when there are none. */
export function Warnings({ items, title = 'Check before continuing' }: { items: string[] | undefined; title?: string }) {
  if (!items || items.length === 0) return null;
  return (
    <div className="warnings" role="status">
      <strong>{title}</strong>
      <ul>{items.map((w) => <li key={w}>{w}</li>)}</ul>
    </div>
  );
}

// ------------------------------------------------------------------ payroll runs

export function PayrollRuns() {
  const runs = useAsync(() => api.get<PayrollRunDto[]>('/payroll/runs'));
  const last = runs.data?.[0];
  const defaultStart = last ? addDaysIso(last.periodEnd, 1) : addDaysIso(todayIso(), -14);
  const [period, setPeriod] = useState<{ periodStart: string; periodEnd: string; payDate: string } | null>(null);
  const p = period ?? { periodStart: defaultStart, periodEnd: addDaysIso(defaultStart, 13), payDate: addDaysIso(defaultStart, 18) };
  const [preview, setPreview] = useState<PayrollPreviewDto | null>(null);
  const [lastRun, setLastRun] = useState<PayrollRunDto | null>(null);
  const [openRun, setOpenRun] = useState<string | null>(null);
  const action = useAction();
  const change = (next: typeof p) => { setPeriod(next); setPreview(null); };

  const doPreview = () => void action.run(async () => { setLastRun(null); setPreview(await api.post<PayrollPreviewDto>('/payroll/preview', p)); });
  const run = () => void action.run(async () => {
    const posted = await api.post<PayrollRunDto>('/payroll/runs', p);
    setLastRun(posted); setOpenRun(posted.id);
    setPreview(null); setPeriod(null); runs.reload();
  });

  return (
    <>
      <Panel title="Run payroll">
        <p className="muted">
          Pays all unpaid time on or before the end of the period. Withholds 401(k), federal, Social Security, Medicare, state and other taxes;
          posts gross wages, employer taxes and match as expenses, net pay from Cash, and the rest to payroll liability accounts.
        </p>
        <div className="inline" style={{ marginBottom: '0.75rem' }}>
          <label className="muted">Period start <input type="date" value={p.periodStart} onChange={(e) => change({ ...p, periodStart: e.target.value })} style={{ width: 160 }} /></label>
          <label className="muted">Period end <input type="date" value={p.periodEnd} onChange={(e) => change({ ...p, periodEnd: e.target.value })} style={{ width: 160 }} /></label>
          <label className="muted">Pay date <input type="date" value={p.payDate} onChange={(e) => change({ ...p, payDate: e.target.value })} style={{ width: 160 }} /></label>
          <button className="secondary" onClick={doPreview} disabled={action.busy}>Preview</button>
        </div>
        <ErrorBanner message={action.error} />
        {lastRun && (
          <p role="status" className="muted">
            Payroll #{lastRun.number} posted: net pay {formatMoney(lastRun.netPay)}.{' '}
            <button className="link" onClick={() => void action.run(() => download(`/payroll/runs/${lastRun.id}/stubs/pdf`))}>Download pay stubs (PDF)</button>
          </p>
        )}
        <Warnings items={lastRun?.warnings} title="Adjustments made in this payroll" />
        {preview && (
          <>
            <Warnings items={preview.warnings} />
            <PayLines lines={preview.lines} totals={preview} />
            <div className="form-actions">
              <button onClick={run} disabled={action.busy || preview.lines.length === 0}>Run payroll (net pay {formatMoney(preview.netPay)})</button>
            </div>
          </>
        )}
      </Panel>
      <Panel title="Payroll history">
        <ErrorBanner message={runs.error} />
        <Loading show={runs.loading && !runs.data} />
        <div className="table-wrap">
          <table>
            <thead><tr><th>#</th><th>Period</th><th>Paid</th><th className="num">Hours</th><th className="num">Gross</th><th className="num">401(k)</th>
              <th className="num">Employee taxes</th><th className="num">Net pay</th><th className="num">Employer taxes</th><th className="num">Match</th><th>Pay stubs</th></tr></thead>
            <tbody>
              {runs.data?.map((r) => (
                <Fragment key={r.id}>
                <tr>
                  <td>{r.number}</td>
                  <td>{formatDate(r.periodStart)} – {formatDate(r.periodEnd)}{!r.withholdingApplied && <span className="badge" title="Paid before withholding existed">gross only</span>}</td>
                  <td>{formatDate(r.payDate)}</td><td className="num">{hours(r.totalHours)}</td><td className="num">{formatMoney(r.grossPay)}</td>
                  <td className="num">{formatMoney(r.retirement)}</td><td className="num">{formatMoney(r.employeeTaxes)}</td><td className="num">{formatMoney(r.netPay)}</td>
                  <td className="num">{formatMoney(r.employerTaxes)}</td><td className="num">{formatMoney(r.employerMatch)}</td>
                  <td>
                    <button className="link" aria-expanded={openRun === r.id} aria-label={`Pay stubs for payroll ${r.number}`}
                      onClick={() => setOpenRun(openRun === r.id ? null : r.id)}>{openRun === r.id ? 'Hide' : 'View'}</button>
                  </td>
                </tr>
                {openRun === r.id && <tr className="stub-row"><td colSpan={11}><PayStubs run={r} /></td></tr>}
                </Fragment>
              ))}
              {runs.data?.length === 0 && <tr><td colSpan={11} className="muted">No payroll has been run yet.</td></tr>}
            </tbody>
          </table>
        </div>
      </Panel>
    </>
  );
}

/** The pay stubs for one run: pick an employee to see theirs, and download one or all as PDF. */
function PayStubs({ run }: { run: PayrollRunDto }) {
  const stubs = useAsync(() => api.get<PayStubDto[]>(`/payroll/runs/${run.id}/stubs`), [run.id]);
  const [selected, setSelected] = useState<string | null>(null);
  const action = useAction();
  const stub = stubs.data?.find((s) => s.employeeId === selected) ?? stubs.data?.[0];
  return (
    <div className="pay-stubs">
      <ErrorBanner message={stubs.error ?? action.error} />
      <Loading show={stubs.loading && !stubs.data} />
      {stubs.data && stub && (
        <>
          <div className="inline">
            <label className="muted">Employee{' '}
              <select value={stub.employeeId} onChange={(e) => setSelected(e.target.value)} aria-label="Pay stub for">
                {stubs.data.map((s) => <option key={s.employeeId} value={s.employeeId}>{s.employeeName} ({formatMoney(s.netPay.current)})</option>)}
              </select>
            </label>
            <button className="secondary" onClick={() => void action.run(() => download(`/payroll/runs/${run.id}/stubs/pdf?employeeId=${stub.employeeId}`))}>
              Download {stub.employeeName}&rsquo;s stub (PDF)
            </button>
            <button className="secondary" onClick={() => void action.run(() => download(`/payroll/runs/${run.id}/stubs/pdf`))}>
              All {stubs.data.length} stubs (PDF)
            </button>
          </div>
          <PayStub stub={stub} />
        </>
      )}
    </div>
  );
}

function PayStub({ stub: s }: { stub: PayStubDto }) {
  const rows = (lines: PayStubLineDto[]) => lines.map((l) => (
    <tr key={l.label}><td>{l.label}</td><td className="num">{formatMoney(l.current)}</td><td className="num">{formatMoney(l.yearToDate)}</td></tr>
  ));
  const total = (l: PayStubLineDto) => (
    <tr className="total" key={l.label}><th>{l.label}</th><th className="num">{formatMoney(l.current)}</th><th className="num">{formatMoney(l.yearToDate)}</th></tr>
  );
  return (
    <article className="pay-stub" aria-label={`Pay stub for ${s.employeeName}`}>
      <header>
        <div>
          <strong>{s.employeeName}</strong> <span className="muted">{s.title}</span>
          <div className="muted">{s.employeeAddress ?? 'No address on file'} · SSN {s.ssnLast4 ? `•••-••-${s.ssnLast4}` : 'not on file'}</div>
          <div className="muted">Paid {formatDate(s.payDate)} for {formatDate(s.periodStart)} – {formatDate(s.periodEnd)}</div>
        </div>
        <div className="net"><span className="muted">Net pay</span><strong>{formatMoney(s.netPay.current)}</strong></div>
      </header>
      {!s.withholdingApplied && <p className="muted">Paid before withholding was enabled: gross pay with nothing withheld.</p>}
      <div className="stub-grid">
        <table aria-label="Earnings">
          <thead><tr><th>Earnings</th><th className="num">Hours</th><th className="num">Rate</th><th className="num">This period</th><th className="num">Year to date</th></tr></thead>
          <tbody>
            {s.earnings.map((l) => (
              <tr key={l.label}><td>{l.label}</td><td className="num">{l.hours != null ? hours(l.hours) : ''}</td><td className="num">{l.rate != null ? formatMoney(l.rate) : ''}</td>
                <td className="num">{formatMoney(l.current)}</td><td className="num">{formatMoney(l.yearToDate)}</td></tr>
            ))}
            <tr className="total"><th>Gross pay</th><th /><th /><th className="num">{formatMoney(s.gross.current)}</th><th className="num">{formatMoney(s.gross.yearToDate)}</th></tr>
          </tbody>
        </table>
        <table aria-label="Deductions">
          <thead><tr><th>Deductions</th><th className="num">This period</th><th className="num">Year to date</th></tr></thead>
          <tbody>{rows(s.deductions)}{total(s.totalDeductions)}{total(s.netPay)}</tbody>
        </table>
        <table aria-label="Paid by employer">
          <thead><tr><th>Paid by employer</th><th className="num">This period</th><th className="num">Year to date</th></tr></thead>
          <tbody>
            {rows(s.employerContributions)}
            {s.employerContributions.length === 0 && <tr><td colSpan={3} className="muted">None</td></tr>}
            <tr><td>Taxable wages (gross less pre-tax 401(k))</td><td className="num">{formatMoney(s.federalTaxableWages.current)}</td><td className="num">{formatMoney(s.federalTaxableWages.yearToDate)}</td></tr>
          </tbody>
        </table>
      </div>
      <p className="muted small">Settings on file: {s.taxSettings.join(' · ')}</p>
    </article>
  );
}

function PayLines({ lines, totals }: { lines: PayrollPreviewDto['lines']; totals: PayrollPreviewDto }) {
  const sum = (f: (l: PayrollPreviewDto['lines'][number]) => number) => lines.reduce((s, l) => s + f(l), 0);
  return (
    <div className="table-wrap">
      <table>
        <thead><tr><th>Employee</th><th className="num">Hours</th><th className="num">Gross</th><th className="num">401(k)</th><th className="num">Federal</th>
          <th className="num">Soc. Sec.</th><th className="num">Medicare</th><th className="num">State</th><th className="num">Other</th><th className="num">Net pay</th>
          <th className="num">Employer taxes</th><th className="num">Match</th></tr></thead>
        <tbody>
          {lines.map((l) => (
            <tr key={l.employeeId}>
              <td>{l.employeeName}</td><td className="num">{hours(l.hours)}</td><td className="num">{formatMoney(l.grossPay)}</td><td className="num">{formatMoney(l.retirement)}</td>
              <td className="num">{formatMoney(l.federalWithholding)}</td><td className="num">{formatMoney(l.socialSecurityTax)}</td><td className="num">{formatMoney(l.medicareTax)}</td>
              <td className="num">{formatMoney(l.stateWithholding)}</td><td className="num">{formatMoney(l.otherTaxes)}</td><td className="num"><strong>{formatMoney(l.netPay)}</strong></td>
              <td className="num">{formatMoney(l.employerTaxes)}</td><td className="num">{formatMoney(l.employerMatch)}</td>
            </tr>
          ))}
          {lines.length === 0 && <tr><td colSpan={12} className="muted">No unpaid time through the end of this period.</td></tr>}
        </tbody>
        {lines.length > 0 && (
          <tfoot><tr><th>Total</th><th className="num">{hours(totals.totalHours)}</th><th className="num">{formatMoney(totals.grossPay)}</th><th className="num">{formatMoney(totals.retirement)}</th>
            <th className="num">{formatMoney(sum((l) => l.federalWithholding))}</th><th className="num">{formatMoney(sum((l) => l.socialSecurityTax))}</th>
            <th className="num">{formatMoney(sum((l) => l.medicareTax))}</th><th className="num">{formatMoney(sum((l) => l.stateWithholding))}</th>
            <th className="num">{formatMoney(sum((l) => l.otherTaxes))}</th><th className="num">{formatMoney(totals.netPay)}</th>
            <th className="num">{formatMoney(totals.employerTaxes)}</th><th className="num">{formatMoney(totals.employerMatch)}</th></tr></tfoot>
        )}
      </table>
    </div>
  );
}

// ------------------------------------------------------------------ employees

const blankTax: EmployeeTaxProfile = {
  birthDate: null, ssnLast4: null, address: null, w4Version: 'Form2020OrLater', federalFilingStatus: 'Single', multipleJobs: false,
  dependentsCredit: 0, otherIncome: 0, deductions: 0, extraWithholding: 0, federalAllowances: 0,
  stateFilingStatus: 'Single', stateAllowances: 0, extraStateWithholding: 0, retirementDeferralType: 'None', retirementDeferralValue: 0,
};

const describe401k = (t: EmployeeTaxProfile) =>
  t.retirementDeferralType === 'Percent' ? `${t.retirementDeferralValue}%` : t.retirementDeferralType === 'FixedAmount' ? `${formatMoney(t.retirementDeferralValue)}/pay` : '—';
const describeW4 = (t: EmployeeTaxProfile) => {
  const status = { Single: 'Single', MarriedFilingJointly: 'Married', HeadOfHousehold: 'Head of household' }[t.federalFilingStatus];
  return t.w4Version === 'Form2019OrEarlier' ? `${status}, ${t.federalAllowances} allow. (pre-2020)` : `${status}${t.multipleJobs ? ', 2 jobs' : ''}${t.dependentsCredit ? `, ${formatMoney(t.dependentsCredit)} credit` : ''}`;
};

export function Employees() {
  const list = useAsync(() => api.get<EmployeeDto[]>('/employees'));
  const blank = { name: '', email: '', title: '', hourlyRate: 0, billRate: 0, hireDate: todayIso(), isActive: true, tax: blankTax };
  const [editing, setEditing] = useState<string | null>(null);
  const [form, setForm] = useState(blank);
  const [saved, setSaved] = useState<EmployeeDto | null>(null);
  const action = useAction();
  const tax = form.tax;
  const setTax = (patch: Partial<EmployeeTaxProfile>) => setForm({ ...form, tax: { ...form.tax, ...patch } });
  const modern = tax.w4Version === 'Form2020OrLater';

  const edit = (e: EmployeeDto) => {
    setEditing(e.id); setSaved(null);
    setForm({ name: e.name, email: e.email ?? '', title: e.title, hourlyRate: e.hourlyRate, billRate: e.billRate, hireDate: e.hireDate, isActive: e.isActive, tax: e.tax });
  };
  const save = async (ev: FormEvent) => {
    ev.preventDefault();
    const body = { ...form, email: form.email || null, tax: { ...tax, ssnLast4: tax.ssnLast4 || null, address: tax.address || null, birthDate: tax.birthDate || null } };
    let result: EmployeeDto | null = null;
    const ok = await action.run(async () => {
      result = await (editing && editing !== 'new' ? api.put<EmployeeDto>(`/employees/${editing}`, body) : api.post<EmployeeDto>('/employees', body));
    });
    if (ok) { setSaved(result); setEditing(null); setForm(blank); list.reload(); }
  };

  return (
    <Panel title="Employees">
      {editing === null && <div className="form-actions" style={{ marginTop: 0, marginBottom: '0.75rem' }}><button onClick={() => { setEditing('new'); setForm(blank); setSaved(null); }}>Add employee</button></div>}
      {saved && <Warnings items={saved.warnings} title={`Saved ${saved.name}, but check the 401(k) election`} />}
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

          <h3 className="form-section">For W-2s</h3>
          <div className="form-grid">
            <Field label="Birth date (for 401(k) catch-up)"><input type="date" value={tax.birthDate ?? ''} onChange={(e) => setTax({ birthDate: e.target.value || null })} aria-label="Birth date" /></Field>
            <Field label="SSN, last 4 digits only"><input value={tax.ssnLast4 ?? ''} onChange={(e) => setTax({ ssnLast4: e.target.value.replace(/\D/g, '').slice(0, 4) })} inputMode="numeric" aria-label="SSN last 4" /></Field>
            <Field label="Home address"><input value={tax.address ?? ''} onChange={(e) => setTax({ address: e.target.value })} maxLength={300} aria-label="Home address" /></Field>
          </div>

          <h3 className="form-section">Federal Form W-4</h3>
          <div className="form-grid">
            <Field label="W-4 version">
              <select value={tax.w4Version} onChange={(e) => setTax({ w4Version: e.target.value as W4Version, federalFilingStatus: e.target.value === 'Form2019OrEarlier' && tax.federalFilingStatus === 'HeadOfHousehold' ? 'Single' : tax.federalFilingStatus })} aria-label="W-4 version">
                <option value="Form2020OrLater">2020 or later</option>
                <option value="Form2019OrEarlier">2019 or earlier (allowances)</option>
              </select>
            </Field>
            <Field label="Filing status">
              <select value={tax.federalFilingStatus} onChange={(e) => setTax({ federalFilingStatus: e.target.value as FederalFilingStatus })} aria-label="Filing status">
                <option value="Single">Single or married filing separately</option>
                <option value="MarriedFilingJointly">Married filing jointly</option>
                {modern && <option value="HeadOfHousehold">Head of household</option>}
              </select>
            </Field>
            {modern ? (
              <>
                <label className="field" style={{ justifyContent: 'flex-end' }}>
                  <span>Step 2: multiple jobs</span>
                  <input type="checkbox" checked={tax.multipleJobs} onChange={(e) => setTax({ multipleJobs: e.target.checked })} style={{ width: 'auto' }} aria-label="Multiple jobs" />
                </label>
                <Field label="Step 3: dependents credit ($/yr)"><NumberInput min="0" step="1" value={tax.dependentsCredit} onValueChange={(v) => setTax({ dependentsCredit: v })} aria-label="Dependents credit" /></Field>
                <Field label="Step 4a: other income ($/yr)"><NumberInput min="0" step="1" value={tax.otherIncome} onValueChange={(v) => setTax({ otherIncome: v })} aria-label="Other income" /></Field>
                <Field label="Step 4b: deductions ($/yr)"><NumberInput min="0" step="1" value={tax.deductions} onValueChange={(v) => setTax({ deductions: v })} aria-label="Deductions" /></Field>
              </>
            ) : (
              <Field label="Withholding allowances"><NumberInput min="0" max="99" step="1" value={tax.federalAllowances} onValueChange={(v) => setTax({ federalAllowances: Math.trunc(v) })} aria-label="Federal allowances" /></Field>
            )}
            <Field label={modern ? 'Step 4c: extra withholding ($/pay)' : 'Additional withholding ($/pay)'}><NumberInput min="0" step="0.01" value={tax.extraWithholding} onValueChange={(v) => setTax({ extraWithholding: v })} aria-label="Extra withholding" /></Field>
          </div>

          <h3 className="form-section">State (Oregon OR-W-4)</h3>
          <div className="form-grid">
            <Field label="State filing status">
              <select value={tax.stateFilingStatus} onChange={(e) => setTax({ stateFilingStatus: e.target.value as StateFilingStatus })} aria-label="State filing status">
                <option value="Single">Single</option><option value="Married">Married</option>
              </select>
            </Field>
            <Field label="State allowances"><NumberInput min="0" max="99" step="1" value={tax.stateAllowances} onValueChange={(v) => setTax({ stateAllowances: Math.trunc(v) })} aria-label="State allowances" /></Field>
            <Field label="Extra state withholding ($/pay)"><NumberInput min="0" step="0.01" value={tax.extraStateWithholding} onValueChange={(v) => setTax({ extraStateWithholding: v })} aria-label="Extra state withholding" /></Field>
          </div>

          <h3 className="form-section">401(k)</h3>
          <div className="form-grid">
            <Field label="Deferral">
              <select value={tax.retirementDeferralType} onChange={(e) => setTax({ retirementDeferralType: e.target.value as DeferralType })} aria-label="401(k) deferral">
                <option value="None">None</option><option value="Percent">Percent of pay</option><option value="FixedAmount">Fixed amount per pay period</option>
              </select>
            </Field>
            {tax.retirementDeferralType !== 'None' && (
              <Field label={tax.retirementDeferralType === 'Percent' ? 'Percent of gross pay' : 'Dollars per pay period'}>
                <NumberInput min="0" step={tax.retirementDeferralType === 'Percent' ? '0.5' : '1'} max={tax.retirementDeferralType === 'Percent' ? 100 : undefined}
                  value={tax.retirementDeferralValue} onValueChange={(v) => setTax({ retirementDeferralValue: v })} aria-label="401(k) amount" />
              </Field>
            )}
          </div>
          <p className="muted">2026 limits: $24,500 in deferrals ($32,500 at age 50+, $35,750 at 60–63); $72,000 including the employer match. Payroll stops deferring at the limit and warns you.</p>

          <ErrorBanner message={action.error} />
          <div className="form-actions">
            <button type="submit" disabled={action.busy}>{editing === 'new' ? 'Add employee' : 'Save'}</button>
            <button type="button" className="secondary" onClick={() => setEditing(null)}>Cancel</button>
          </div>
        </form>
      )}
      <ErrorBanner message={list.error} />
      <Warnings items={list.data?.flatMap((e) => e.warnings)} title="401(k) elections to review" />
      <div className="table-wrap">
        <table>
          <thead><tr><th>Name</th><th>Title</th><th className="num">Pay rate</th><th>W-4</th><th>401(k)</th><th>Match group</th><th>Status</th><th /></tr></thead>
          <tbody>
            {list.data?.map((e) => (
              <tr key={e.id}>
                <td>{e.name}{e.warnings.length > 0 && <span className="badge warn-badge" title={e.warnings.join('\n')}>check 401(k)</span>}</td>
                <td>{e.title}</td><td className="num">{formatMoney(e.hourlyRate)}</td><td className="muted">{describeW4(e.tax)}</td>
                <td>{describe401k(e.tax)}</td><td className="muted">Group {e.matchGroup} · cap {e.matchCapPercent}%</td>
                <td>{e.isActive ? 'Active' : 'Inactive'}</td>
                <td><button className="link" onClick={() => edit(e)}>Edit</button></td>
              </tr>
            ))}
            {list.data?.length === 0 && <tr><td colSpan={8} className="muted">No employees yet.</td></tr>}
          </tbody>
        </table>
      </div>
    </Panel>
  );
}

// ------------------------------------------------------------------ taxes & 401(k) setup

type SettingsForm = Omit<PayrollSettingsDto, 'members' | 'otherTaxes' | 'warnings'>;

export function TaxSetup() {
  const { hasRole } = useAuth();
  const admin = hasRole('Admin');
  const settings = useAsync(() => api.get<PayrollSettingsDto>('/payroll/settings'));
  const [form, setForm] = useState<SettingsForm | null>(null);
  const [taxForm, setTaxForm] = useState<{ id: string | null; name: string; w2Label: string; ratePercent: number; annualWageBase: number; isActive: boolean } | null>(null);
  const action = useAction();
  const data = settings.data;
  const f: SettingsForm | null = form ?? (data ? { ...data } : null);
  const setGroups = (n: number) => {
    if (!f) return;
    const groups = Math.max(1, Math.min(20, Math.trunc(n) || 1));
    const caps = Array.from({ length: groups }, (_, i) => f.matchCaps[i] ?? f.matchCaps[f.matchCaps.length - 1] ?? 0);
    setForm({ ...f, matchGroups: groups, matchCaps: caps });
  };
  const save = () => void action.run(async () => {
    await api.put<PayrollSettingsDto>('/payroll/settings', f);
    setForm(null); settings.reload();
  });
  const saveTax = (ev: FormEvent) => {
    ev.preventDefault();
    if (!taxForm) return;
    const body = { ...taxForm, annualWageBase: taxForm.annualWageBase || null };
    void action.run(async () => {
      await (taxForm.id ? api.put<OtherTaxDto>(`/payroll/other-taxes/${taxForm.id}`, body) : api.post<OtherTaxDto>('/payroll/other-taxes', body));
      setTaxForm(null); settings.reload();
    });
  };

  if (!f) return <Panel title="Taxes and 401(k)"><ErrorBanner message={settings.error} /><Loading show /></Panel>;
  const groupLabel = (i: number) => f.matchGroups === 1 ? 'Everyone' : i === 0 ? 'Group 1 (lowest paid)' : i === f.matchGroups - 1 ? `Group ${i + 1} (highest paid)` : `Group ${i + 1}`;

  return (
    <>
      <Panel title="Taxes and 401(k)">
        {!admin && <p className="muted">Only administrators can change these settings.</p>}
        <Warnings items={data?.warnings} title="Review" />
        <fieldset disabled={!admin} className="plain-fieldset">
          <div className="form-grid">
            <Field label="Pay frequency">
              <select value={f.payPeriodsPerYear} onChange={(e) => setForm({ ...f, payPeriodsPerYear: Number(e.target.value) })} aria-label="Pay frequency">
                <option value={52}>Weekly (52)</option><option value={26}>Every two weeks (26)</option><option value={24}>Twice a month (24)</option><option value={12}>Monthly (12)</option>
              </select>
            </Field>
            <Field label="State income tax">
              <select value={f.stateTaxMethod} onChange={(e) => setForm({ ...f, stateTaxMethod: e.target.value as StateTaxMethod })} aria-label="State income tax">
                <option value="Oregon">Oregon formula</option><option value="FlatRate">Flat rate (other states)</option><option value="None">No state income tax</option>
              </select>
            </Field>
            {f.stateTaxMethod === 'FlatRate' && (
              <Field label="Flat state rate (%)"><NumberInput min="0" max="20" step="0.01" value={f.stateFlatRate} onValueChange={(v) => setForm({ ...f, stateFlatRate: v })} aria-label="Flat state rate" /></Field>
            )}
            <Field label="Employer EIN"><input value={f.employerEin ?? ''} placeholder="12-3456789" onChange={(e) => setForm({ ...f, employerEin: e.target.value })} aria-label="Employer EIN" /></Field>
            <Field label="Employer address (W-2 box c)"><input value={f.employerAddress ?? ''} onChange={(e) => setForm({ ...f, employerAddress: e.target.value })} aria-label="Employer address" /></Field>
            <Field label="State employer ID"><input value={f.stateEmployerId ?? ''} onChange={(e) => setForm({ ...f, stateEmployerId: e.target.value })} aria-label="State employer ID" /></Field>
          </div>

          <h3 className="form-section">Employer 401(k) match</h3>
          <div className="form-grid">
            <Field label="Match (% of employee deferrals)"><NumberInput min="0" max="200" step="1" value={f.matchPercent} onValueChange={(v) => setForm({ ...f, matchPercent: v })} aria-label="Match percent" /></Field>
            <Field label="Pay groups (4 = quartiles, 5 = quintiles)"><NumberInput min="1" max="20" step="1" value={f.matchGroups} onValueChange={setGroups} aria-label="Pay groups" /></Field>
          </div>
          <div className="form-grid">
            {f.matchCaps.map((cap, i) => (
              <Field key={i} label={`${groupLabel(i)}: cap (% of pay)`}>
                <NumberInput min="0" max="100" step="0.5" value={cap} onValueChange={(v) => setForm({ ...f, matchCaps: f.matchCaps.map((c, j) => (j === i ? v : c)) })} aria-label={`Cap for group ${i + 1}`} />
              </Field>
            ))}
          </div>
          <p className="muted">Employees are ranked by full-time annual pay (rate × 2,080 hours) and split into equal groups. The match is the lesser of the match % of what they defer and their group's cap % of pay.</p>
        </fieldset>
        <ErrorBanner message={action.error} />
        {admin && <div className="form-actions"><button onClick={save} disabled={action.busy || form === null}>Save settings</button></div>}

        {data && data.members.length > 0 && (
          <div className="table-wrap" style={{ marginTop: '1rem' }}>
            <table aria-label="Match groups">
              <thead><tr><th>Employee</th><th className="num">Annual pay</th><th>Group</th><th className="num">Match cap</th></tr></thead>
              <tbody>{data.members.map((m) => <tr key={m.employeeId}><td>{m.name}</td><td className="num">{formatMoney(m.annualPay)}</td><td>Group {m.group}</td><td className="num">{m.capPercent}%</td></tr>)}</tbody>
            </table>
          </div>
        )}
      </Panel>

      <Panel title="Other employee taxes">
        <p className="muted">Withheld as a percentage of gross pay, up to an optional annual wage base, and listed in W-2 box 14.</p>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Tax</th><th>W-2 label</th><th className="num">Rate</th><th className="num">Wage base</th><th>Status</th><th /></tr></thead>
            <tbody>
              {data?.otherTaxes.map((t) => (
                <tr key={t.id}>
                  <td>{t.name}</td><td>{t.w2Label}</td><td className="num">{t.ratePercent}%</td><td className="num">{t.annualWageBase ? formatMoney(t.annualWageBase) : 'No limit'}</td>
                  <td>{t.isActive ? 'Active' : 'Inactive'}</td>
                  <td>{admin && <button className="link" onClick={() => setTaxForm({ id: t.id, name: t.name, w2Label: t.w2Label, ratePercent: t.ratePercent, annualWageBase: t.annualWageBase ?? 0, isActive: t.isActive })}>Edit</button>}</td>
                </tr>
              ))}
              {data?.otherTaxes.length === 0 && <tr><td colSpan={6} className="muted">No other taxes.</td></tr>}
            </tbody>
          </table>
        </div>
        {admin && !taxForm && (
          <div className="form-actions">
            <button className="secondary" onClick={() => setTaxForm({ id: null, name: '', w2Label: '', ratePercent: 0, annualWageBase: 0, isActive: true })}>Add tax</button>
            <button className="secondary" onClick={() => void action.run(async () => { await api.post('/payroll/other-taxes/oregon', {}); settings.reload(); })}>Add Oregon transit tax and Paid Leave</button>
          </div>
        )}
        {taxForm && (
          <form onSubmit={saveTax} style={{ marginTop: '0.75rem' }}>
            <div className="form-grid">
              <Field label="Name"><input value={taxForm.name} onChange={(e) => setTaxForm({ ...taxForm, name: e.target.value })} required maxLength={100} /></Field>
              <Field label="W-2 label (box 14)"><input value={taxForm.w2Label} onChange={(e) => setTaxForm({ ...taxForm, w2Label: e.target.value })} required maxLength={12} /></Field>
              <Field label="Rate (% of gross)"><NumberInput min="0.0001" max="20" step="0.0001" value={taxForm.ratePercent} onValueChange={(v) => setTaxForm({ ...taxForm, ratePercent: v })} required aria-label="Tax rate" /></Field>
              <Field label="Annual wage base (0 = no limit)"><NumberInput min="0" step="100" value={taxForm.annualWageBase} onValueChange={(v) => setTaxForm({ ...taxForm, annualWageBase: v })} aria-label="Wage base" /></Field>
              <label className="field" style={{ justifyContent: 'flex-end' }}>
                <span>Active</span>
                <input type="checkbox" checked={taxForm.isActive} onChange={(e) => setTaxForm({ ...taxForm, isActive: e.target.checked })} style={{ width: 'auto' }} />
              </label>
            </div>
            <div className="form-actions">
              <button type="submit" disabled={action.busy}>Save tax</button>
              <button type="button" className="secondary" onClick={() => setTaxForm(null)}>Cancel</button>
            </div>
          </form>
        )}
      </Panel>
    </>
  );
}

// ------------------------------------------------------------------ W-2s

export function W2Forms() {
  const { hasRole } = useAuth();
  const admin = hasRole('Admin');
  const lastYear = new Date().getFullYear() - 1;
  const [year, setYear] = useState(lastYear);
  const batch = useAsync(() => api.get<W2BatchDto>(`/payroll/w2/${year}`), [year]);
  const [generated, setGenerated] = useState<W2BatchDto | null>(null);
  const action = useAction();
  const years = Array.from({ length: 8 }, (_, i) => lastYear + 1 - i);
  const forms = batch.data?.forms ?? [];
  const sum = (f: (w: W2BatchDto['forms'][number]) => number) => forms.reduce((s, w) => s + f(w), 0);

  const generate = () => void action.run(async () => { setGenerated(await api.post<W2BatchDto>(`/payroll/w2/${year}`, {})); batch.reload(); });

  return (
    <Panel title="Forms W-2">
      <p className="muted">
        W-2s are built from the year's paychecks and stored. Regenerating a year replaces them. PDFs are substitute employee copies
        (B, C and 2) with the SSN truncated to the last four digits; file Copy A with the SSA through Business Services Online.
      </p>
      <div className="inline" style={{ marginBottom: '0.75rem' }}>
        <label className="muted">Tax year
          <select value={year} onChange={(e) => { setYear(Number(e.target.value)); setGenerated(null); }} style={{ width: 110 }} aria-label="Tax year">
            {years.map((y) => <option key={y} value={y}>{y}</option>)}
          </select>
        </label>
        {admin && <button onClick={generate} disabled={action.busy}>{forms.length ? `Regenerate ${year} W-2s` : `Generate ${year} W-2s`}</button>}
        {forms.length > 0 && <button className="secondary" onClick={() => void action.run(() => download(`/payroll/w2/${year}/pdf`))}>Download all (PDF)</button>}
      </div>
      <ErrorBanner message={action.error ?? batch.error} />
      <Warnings items={generated?.warnings} title={`Generated ${generated?.forms.length ?? 0} W-2s, with these notes`} />
      <Loading show={batch.loading && !batch.data} />
      <div className="table-wrap">
        <table aria-label="W-2s">
          <thead><tr><th>Employee</th><th>SSN</th><th className="num">1 Wages</th><th className="num">2 Federal</th><th className="num">4 Soc. Sec.</th><th className="num">6 Medicare</th>
            <th className="num">12 D 401(k)</th><th className="num">16 State wages</th><th className="num">17 State tax</th><th>14 Other</th><th /></tr></thead>
          <tbody>
            {forms.map((w) => (
              <tr key={w.id}>
                <td>{w.employeeName}</td><td className="muted">{w.ssnLast4 ? `•••-••-${w.ssnLast4}` : '—'}</td><td className="num">{formatMoney(w.wages)}</td>
                <td className="num">{formatMoney(w.federalWithholding)}</td><td className="num">{formatMoney(w.socialSecurityTax)}</td><td className="num">{formatMoney(w.medicareTax)}</td>
                <td className="num">{formatMoney(w.retirement401k)}</td><td className="num">{formatMoney(w.stateWages)}</td><td className="num">{formatMoney(w.stateWithholding)}</td>
                <td className="muted">{w.otherTaxes}</td>
                <td><button className="link" onClick={() => void action.run(() => download(`/payroll/w2/${year}/pdf?id=${w.id}`))} aria-label={`Download W-2 for ${w.employeeName}`}>PDF</button></td>
              </tr>
            ))}
            {forms.length === 0 && !batch.loading && <tr><td colSpan={11} className="muted">No W-2s stored for {year}.{admin ? ' Generate them after the last payroll of the year.' : ''}</td></tr>}
          </tbody>
          {forms.length > 0 && (
            <tfoot><tr><th colSpan={2}>Total ({forms.length})</th><th className="num">{formatMoney(sum((w) => w.wages))}</th><th className="num">{formatMoney(sum((w) => w.federalWithholding))}</th>
              <th className="num">{formatMoney(sum((w) => w.socialSecurityTax))}</th><th className="num">{formatMoney(sum((w) => w.medicareTax))}</th><th className="num">{formatMoney(sum((w) => w.retirement401k))}</th>
              <th className="num">{formatMoney(sum((w) => w.stateWages))}</th><th className="num">{formatMoney(sum((w) => w.stateWithholding))}</th><th colSpan={2} /></tr></tfoot>
          )}
        </table>
      </div>
    </Panel>
  );
}
