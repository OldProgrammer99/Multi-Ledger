import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import App from '../App';
import { sessionStore } from '../api';
import { AuthProvider } from '../auth';

function setup(role: 'Admin' | 'Viewer' = 'Viewer') {
  sessionStore.set({
    token: 't', expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
    user: { id: 'u1', email: 'v@acme.test', displayName: 'Vic Viewer', role, isActive: true, lastLoginUtc: null },
    tenant: { id: 't1', name: 'Acme Builders', slug: 'acme' },
  });
  const fetchMock = vi.fn(async (_url: string, _init?: RequestInit) => new Response('file', {
    status: 200, headers: { 'Content-Disposition': 'attachment; filename=acme-report.pdf' },
  }));
  vi.stubGlobal('fetch', fetchMock);
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:report'), revokeObjectURL: vi.fn() });
  render(<MemoryRouter initialEntries={['/reports']}><AuthProvider><App /></AuthProvider></MemoryRouter>);
  return fetchMock;
}

const lastCall = (fetchMock: ReturnType<typeof setup>) => fetchMock.mock.calls.at(-1)![0];

describe('Reports page', () => {
  it('downloads the chosen statement, range, columns and format (viewers included)', async () => {
    const fetchMock = setup('Viewer');
    const user = userEvent.setup();

    expect(await screen.findByRole('link', { name: 'Reports' })).toBeInTheDocument();
    expect(screen.queryByLabelText('Columns')).not.toBeInTheDocument(); // income statement is one period

    await user.click(screen.getByRole('radio', { name: /Profit and loss/ }));
    await user.selectOptions(screen.getByLabelText('Columns'), 'quarter');
    await user.clear(screen.getByLabelText('From'));
    await user.type(screen.getByLabelText('From'), '2025-01-01');
    await user.clear(screen.getByLabelText('To'));
    await user.type(screen.getByLabelText('To'), '2025-12-31');
    await user.click(screen.getByRole('button', { name: 'Download Excel (.xlsx)' }));

    await waitFor(() => expect(lastCall(fetchMock)).toBe('/api/reports/profit-and-loss?from=2025-01-01&to=2025-12-31&columns=quarter&format=xlsx'));

    await user.click(screen.getByRole('radio', { name: /Income statement/ }));
    await user.click(screen.getByRole('button', { name: 'Download CSV' }));
    await waitFor(() => expect(lastCall(fetchMock)).toBe('/api/reports/income-statement?from=2025-01-01&to=2025-12-31&format=csv'));
  });

  it('uses presets and blocks a reversed range', async () => {
    const fetchMock = setup('Admin');
    const user = userEvent.setup();
    const year = new Date().getFullYear();

    await user.click(await screen.findByRole('radio', { name: /Balance sheet/ }));
    expect(screen.getByLabelText('Columns')).toHaveValue('year');
    await user.click(screen.getByRole('button', { name: 'Last year' }));
    await user.click(screen.getByRole('button', { name: 'Download PDF' }));
    await waitFor(() => expect(lastCall(fetchMock)).toBe(`/api/reports/balance-sheet?from=${year - 1}-01-01&to=${year - 1}-12-31&columns=year&format=pdf`));

    await user.clear(screen.getByLabelText('From'));
    await user.type(screen.getByLabelText('From'), `${year + 1}-01-01`);
    expect(screen.getByRole('status')).toHaveTextContent('The start date must be on or before the end date.');
    expect(screen.getByRole('button', { name: 'Download PDF' })).toBeDisabled();
  });
});
