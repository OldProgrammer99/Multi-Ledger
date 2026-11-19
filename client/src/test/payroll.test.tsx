import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import App from '../App';
import { sessionStore } from '../api';
import { AuthProvider } from '../auth';

function signIn(role: 'Admin' | 'Viewer') {
  sessionStore.set({
    token: 't', expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
    user: { id: 'u1', email: 'owner@acme.test', displayName: 'Olivia Owner', role, isActive: true, lastLoginUtc: null },
    tenant: { id: 't1', name: 'Acme Builders', slug: 'acme' },
  });
}

const tax = {
  birthDate: null, ssnLast4: null, address: null, w4Version: 'Form2020OrLater', federalFilingStatus: 'Single', multipleJobs: false,
  dependentsCredit: 0, otherIncome: 0, deductions: 0, extraWithholding: 0, federalAllowances: 0,
  stateFilingStatus: 'Single', stateAllowances: 0, extraStateWithholding: 0, retirementDeferralType: 'None', retirementDeferralValue: 0,
};
const employees = [{ id: 'e1', name: 'Pat Foreman', email: null, title: 'Foreman', hourlyRate: 40, billRate: 65, hireDate: '2024-01-01', isActive: true,
  tax, matchGroup: 1, matchCapPercent: 6, warnings: [] }];
const settings = {
  payPeriodsPerYear: 26, stateTaxMethod: 'Oregon', stateFlatRate: 0, employerEin: '12-3456789', employerAddress: '1 Main St', stateEmployerId: '123',
  matchPercent: 100, matchGroups: 1, matchCaps: [6], members: [{ employeeId: 'e1', name: 'Pat Foreman', annualPay: 83200, group: 1, capPercent: 6 }],
  otherTaxes: [], warnings: [],
};
const w2s = { taxYear: new Date().getFullYear() - 1, warnings: [], forms: [{
  id: 'w1', taxYear: new Date().getFullYear() - 1, employeeId: 'e1', employeeName: 'Pat Foreman', ssnLast4: '1234', wages: 60000, federalWithholding: 5000,
  socialSecurityWages: 63000, socialSecurityTax: 3906, medicareWages: 63000, medicareTax: 913.5, retirement401k: 3000, retirementPlan: true,
  otherTaxes: 'OR STT 63.00', stateCode: 'OR', stateWages: 60000, stateWithholding: 4000, generatedUtc: '2026-01-31T00:00:00Z' }] };
const estimates = [
  { id: 'j1', number: 12, clientName: 'Globex', status: 'Accepted', notes: 'Deck replacement' },
  { id: 'j2', number: 13, clientName: 'Initech', status: 'Sent', notes: null },
];
const timecard = {
  id: 't1', employeeId: 'e1', employeeName: 'Pat Foreman', date: '2026-03-02', hours: 8, billable: true, estimateId: 'j1',
  estimateNumber: 12, clientName: 'Globex', description: 'Framing', hourlyRate: 40, cost: 320, payrollRunId: null,
};
const preview = {
  periodStart: '2026-03-02', periodEnd: '2026-03-15', payDate: '2026-03-20',
  lines: [{ employeeId: 'e1', employeeName: 'Pat Foreman', hours: 8, billableHours: 8, directLabor: 320, indirectWages: 0, grossPay: 320,
    retirement: 16, employerMatch: 16, federalWithholding: 20.5, socialSecurityTax: 19.84, medicareTax: 4.64, stateWithholding: 12, otherTaxes: 2.24,
    netPay: 244.78, employerTaxes: 24.48 }],
  totalHours: 8, billableHours: 8, directLabor: 320, indirectWages: 0, grossPay: 320,
  retirement: 16, employerMatch: 16, employeeTaxes: 59.22, employerTaxes: 24.48, netPay: 244.78,
  warnings: ['Pat Foreman: 401(k) deferral reduced from $40.00 to $16.00; the 2026 limit of $24,500.00 is reached.'],
};

function mockApi() {
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    const body =
      url.startsWith('/api/employees') ? employees :
      url.startsWith('/api/estimates') ? estimates :
      url.startsWith('/api/timecards') ? (method === 'POST' ? timecard : [timecard]) :
      url.startsWith('/api/payroll/preview') ? preview :
      url.startsWith('/api/payroll/runs') ? (method === 'POST' ? { ...preview, id: 'r1', number: 1, journalEntryId: 'je1', withholdingApplied: true } : []) :
      url.startsWith('/api/payroll/settings') ? (method === 'PUT' ? { ...settings, ...JSON.parse(init!.body as string) } : settings) :
      url.startsWith('/api/payroll/w2/') && method === 'POST' ? { ...w2s, warnings: ['Nora has no address on file.'] } :
      url.startsWith('/api/payroll/w2/') ? w2s : {};
    return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

const renderAt = (path: string) => render(<MemoryRouter initialEntries={[path]}><AuthProvider><App /></AuthProvider></MemoryRouter>);
const posted = (fetchMock: ReturnType<typeof mockApi>, path: string) =>
  JSON.parse(fetchMock.mock.calls.find(([url, init]) => url.startsWith(path) && init?.method === 'POST')![1]!.body as string);

describe('Payroll page', () => {
  it('records billable time against an accepted job', async () => {
    signIn('Admin');
    const fetchMock = mockApi();
    renderAt('/payroll');
    const user = userEvent.setup();

    expect(await screen.findByRole('cell', { name: 'Framing' })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('option', { name: /#12 · Globex · Deck replacement/ })).toBeInTheDocument());
    expect(screen.queryByRole('option', { name: /#13/ })).not.toBeInTheDocument(); // only accepted jobs can take time

    await user.selectOptions(screen.getByLabelText('Employee'), 'e1');
    const hours = screen.getByLabelText('Hours');
    await user.clear(hours);
    await user.type(hours, '6.5');
    await user.selectOptions(screen.getByLabelText('Job'), 'j1');
    await user.click(screen.getByRole('button', { name: 'Add time' }));

    await waitFor(() => expect(posted(fetchMock, '/api/timecards')).toMatchObject({ employeeId: 'e1', hours: 6.5, billable: true, estimateId: 'j1' }));
  });

  it('previews and runs payroll for a period', async () => {
    signIn('Admin');
    const fetchMock = mockApi();
    renderAt('/payroll');
    const user = userEvent.setup();

    await user.click(await screen.findByRole('tab', { name: 'Payroll runs' }));
    await user.click(screen.getByRole('button', { name: 'Preview' }));
    const run = await screen.findByRole('button', { name: 'Run payroll (net pay $244.78)' });
    const previewRow = screen.getByRole('row', { name: /Pat Foreman/ });
    expect(within(previewRow).getByText('$320.00')).toBeInTheDocument();   // gross
    expect(within(previewRow).getByText('$20.50')).toBeInTheDocument();    // federal
    expect(within(previewRow).getByText('$244.78')).toBeInTheDocument();   // net
    expect(screen.getByRole('status')).toHaveTextContent('limit of $24,500.00 is reached'); // warned before running
    await user.click(run);

    await waitFor(() => expect(fetchMock.mock.calls.some(([url, init]) => url === '/api/payroll/runs' && init?.method === 'POST')).toBe(true));
    expect(posted(fetchMock, '/api/payroll/runs')).toHaveProperty('periodStart');
  });

  it('is not available to viewers', async () => {
    signIn('Viewer');
    mockApi();
    renderAt('/');
    await waitFor(() => expect(screen.getByText('Olivia Owner')).toBeInTheDocument());
    expect(screen.queryByRole('link', { name: 'Payroll' })).not.toBeInTheDocument();
  });

  it('edits an employee\'s W-4 and 401(k) election and shows limit warnings', async () => {
    signIn('Admin');
    const fetchMock = mockApi();
    fetchMock.mockImplementation(async (url: string, init?: RequestInit) => {
      const body = url.startsWith('/api/employees') && init?.method === 'PUT'
        ? { ...employees[0], ...JSON.parse(init.body as string), id: 'e1', matchGroup: 1, matchCapPercent: 6,
            warnings: ['Pat Foreman: this election would defer about $33,280.00 a year, more than the 2026 limit of $24,500.00.'] }
        : url.startsWith('/api/employees') ? employees : url.startsWith('/api/estimates') ? estimates : url.startsWith('/api/timecards') ? [] : {};
      return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
    });
    renderAt('/payroll');
    const user = userEvent.setup();

    await user.click(await screen.findByRole('tab', { name: 'Employees' }));
    await user.click(await screen.findByRole('button', { name: 'Edit' }));
    await user.selectOptions(screen.getByLabelText('W-4 version'), 'Form2019OrEarlier');
    expect(screen.queryByRole('option', { name: 'Head of household' })).not.toBeInTheDocument(); // not on old forms
    const allowances = screen.getByLabelText('Federal allowances');
    await user.clear(allowances);
    await user.type(allowances, '2');
    await user.type(screen.getByLabelText('SSN last 4'), '12a34');
    await user.selectOptions(screen.getByLabelText('401(k) deferral'), 'Percent');
    const pct = screen.getByLabelText('401(k) amount');
    await user.clear(pct);
    await user.type(pct, '40');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText(/more than the 2026 limit of \$24,500.00/)).toBeInTheDocument();
    const put = fetchMock.mock.calls.find(([u, i]) => u.startsWith('/api/employees/e1') && i?.method === 'PUT')!;
    expect(JSON.parse(put[1]!.body as string).tax).toMatchObject({
      w4Version: 'Form2019OrEarlier', federalAllowances: 2, ssnLast4: '1234', retirementDeferralType: 'Percent', retirementDeferralValue: 40,
    });
  });

  it('sets the match percent and a cap for each pay group', async () => {
    signIn('Admin');
    const fetchMock = mockApi();
    renderAt('/payroll');
    const user = userEvent.setup();

    await user.click(await screen.findByRole('tab', { name: 'Taxes & 401(k)' }));
    const groups = await screen.findByLabelText('Pay groups');
    await user.clear(groups);
    await user.type(groups, '4');
    expect(screen.getByLabelText('Cap for group 4')).toBeInTheDocument();
    const top = screen.getByLabelText('Cap for group 4');
    await user.clear(top);
    await user.type(top, '3');
    await user.click(screen.getByRole('button', { name: 'Save settings' }));

    await waitFor(() => expect(fetchMock.mock.calls.some(([u, i]) => u === '/api/payroll/settings' && i?.method === 'PUT')).toBe(true));
    const put = fetchMock.mock.calls.find(([u, i]) => u === '/api/payroll/settings' && i?.method === 'PUT')!;
    expect(JSON.parse(put[1]!.body as string)).toMatchObject({ matchPercent: 100, matchGroups: 4, matchCaps: [6, 6, 6, 3] });
  });

  it('generates and downloads W-2s', async () => {
    signIn('Admin');
    const fetchMock = mockApi();
    Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:w2'), revokeObjectURL: vi.fn() });
    renderAt('/payroll');
    const user = userEvent.setup();

    await user.click(await screen.findByRole('tab', { name: 'W-2s' }));
    expect(await screen.findByRole('cell', { name: '$5,000.00' })).toBeInTheDocument(); // box 2
    expect(screen.getByRole('cell', { name: '•••-••-1234' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Regenerate \d{4} W-2s/ }));
    expect(await screen.findByText('Nora has no address on file.')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Download W-2 for Pat Foreman' }));
    const year = new Date().getFullYear() - 1;
    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === `/api/payroll/w2/${year}/pdf?id=w1`)).toBe(true));
  });

  it('shows each employee\'s pay stub for a past run and downloads it', async () => {
    signIn('Admin');
    const run = { ...preview, id: 'r7', number: 7, journalEntryId: 'je7', withholdingApplied: true };
    const line = (label: string, current: number, yearToDate: number, hours: number | null = null, rate: number | null = null) => ({ label, hours, rate, current, yearToDate });
    const stub = (employeeId: string, employeeName: string, net: number) => ({
      payrollRunId: 'r7', runNumber: 7, employeeId, employeeName, title: 'Foreman', employeeAddress: '1 Elm St', ssnLast4: '1234',
      employerName: 'Acme Builders', employerAddress: '1 Main St', employerEin: '12-3456789',
      periodStart: '2026-03-02', periodEnd: '2026-03-15', payDate: '2026-03-20', withholdingApplied: true,
      taxSettings: ['Federal: Single or married filing separately (2020 or later W-4)', '401(k): 5% of pay'],
      earnings: [line('Regular pay - job time', 320, 3200, 8, 40)],
      deductions: [line('401(k) (pre-tax)', 16, 160), line('Federal income tax', 20.5, 205)],
      employerContributions: [line('401(k) match', 16, 160)],
      gross: line('Gross pay', 320, 3200), federalTaxableWages: line('Federal taxable wages', 304, 3040),
      totalDeductions: line('Total deductions', 75.22, 752.2), netPay: line('Net pay', net, net * 10),
    });
    const stubs = [stub('e1', 'Pat Foreman', 244.78), stub('e2', 'Sam Helper', 111.11)];
    const fetchMock = vi.fn(async (url: string) => {
      const body = url === '/api/payroll/runs/r7/stubs' ? stubs : url.startsWith('/api/payroll/runs/r7/stubs/pdf') ? {} :
        url.startsWith('/api/payroll/runs') ? [run] : url.startsWith('/api/employees') ? employees : url.startsWith('/api/estimates') ? estimates :
        url.startsWith('/api/timecards') ? [] : {};
      return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
    });
    vi.stubGlobal('fetch', fetchMock);
    Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:stub'), revokeObjectURL: vi.fn() });
    renderAt('/payroll');
    const user = userEvent.setup();

    await user.click(await screen.findByRole('tab', { name: 'Payroll runs' }));
    await user.click(await screen.findByRole('button', { name: 'Pay stubs for payroll 7' }));
    const pat = await screen.findByRole('article', { name: 'Pay stub for Pat Foreman' });
    expect(within(pat).getByText('•••-••-1234', { exact: false })).toBeInTheDocument();
    const deductions = within(pat).getByRole('table', { name: 'Deductions' });
    expect(within(within(deductions).getByRole('row', { name: /Federal income tax/ })).getByText('$205.00')).toBeInTheDocument(); // year to date
    expect(within(within(deductions).getByRole('row', { name: /Net pay/ })).getByText('$2,447.80')).toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText('Pay stub for'), 'e2');
    expect(await screen.findByRole('article', { name: 'Pay stub for Sam Helper' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Download Sam Helper.s stub/ }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === '/api/payroll/runs/r7/stubs/pdf?employeeId=e2')).toBe(true));
    await user.click(screen.getByRole('button', { name: 'All 2 stubs (PDF)' }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => u === '/api/payroll/runs/r7/stubs/pdf')).toBe(true));
  });
});
