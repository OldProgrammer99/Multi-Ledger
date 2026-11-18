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

const employees = [{ id: 'e1', name: 'Pat Foreman', email: null, title: 'Foreman', hourlyRate: 40, billRate: 65, hireDate: '2024-01-01', isActive: true }];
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
  lines: [{ employeeId: 'e1', employeeName: 'Pat Foreman', hours: 8, billableHours: 8, directLabor: 320, indirectWages: 0, grossPay: 320 }],
  totalHours: 8, billableHours: 8, directLabor: 320, indirectWages: 0, grossPay: 320,
};

function mockApi() {
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    const body =
      url.startsWith('/api/employees') ? employees :
      url.startsWith('/api/estimates') ? estimates :
      url.startsWith('/api/timecards') ? (method === 'POST' ? timecard : [timecard]) :
      url.startsWith('/api/payroll/preview') ? preview :
      url.startsWith('/api/payroll/runs') ? (method === 'POST' ? { ...preview, id: 'r1', number: 1, journalEntryId: 'je1' } : []) : {};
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
    const run = await screen.findByRole('button', { name: 'Run payroll ($320.00)' });
    const previewRow = screen.getByRole('row', { name: /Pat Foreman/ });
    expect(within(previewRow).getAllByText('$320.00')).toHaveLength(2); // direct labor and gross pay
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
});
