import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import App from '../App';
import { AuthProvider } from '../auth';
import LineItemsEditor from '../components/LineItemsEditor';
import { sessionStore } from '../api';
import type { LineItemInput } from '../types';

function renderApp(path = '/') {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AuthProvider>
        <App />
      </AuthProvider>
    </MemoryRouter>,
  );
}

describe('routing and authentication', () => {
  it('redirects unauthenticated users to the sign-in page', () => {
    renderApp('/invoices');
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByLabelText('Organization ID')).toBeInTheDocument();
  });

  it('signs in with organization, email and password and shows the dashboard', async () => {
    const auth = {
      token: 't', expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'u1', email: 'owner@acme.test', displayName: 'Olivia Owner', role: 'Admin', isActive: true, lastLoginUtc: null },
      tenant: { id: 't1', name: 'Acme Builders', slug: 'acme' },
    };
    const dashboard = { cashBalance: 1500, accountsReceivable: 250, revenueYearToDate: 1750, openInvoices: 2, overdueInvoices: 0, openEstimates: 1, activeClients: 3 };
    const fetchMock = vi.fn(async (url: string, _init?: RequestInit) =>
      new Response(JSON.stringify(url.endsWith('/auth/login') ? auth : dashboard), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    vi.stubGlobal('fetch', fetchMock);

    renderApp('/login');
    const user = userEvent.setup();
    await user.type(screen.getByLabelText('Organization ID'), 'acme');
    await user.type(screen.getByLabelText('Email'), 'owner@acme.test');
    await user.type(screen.getByLabelText('Password'), 'Secret12345');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByText('Acme Builders')).toBeInTheDocument();
    expect(await screen.findByText('$1,500.00')).toBeInTheDocument();
    expect(JSON.parse(fetchMock.mock.calls[0][1]!.body as string)).toEqual({ tenantSlug: 'acme', email: 'owner@acme.test', password: 'Secret12345' });
    expect(sessionStore.get()?.tenant.slug).toBe('acme');
  });

  it('sends the registration code when creating an organization and shows a rejection', async () => {
    const message = 'Creating organizations is restricted. Ask the site owner for a registration code.';
    const fetchMock = vi.fn(async (_url: string, _init?: RequestInit) =>
      new Response(JSON.stringify({ title: message }), { status: 403, headers: { 'Content-Type': 'application/json' } }));
    vi.stubGlobal('fetch', fetchMock);

    renderApp('/register');
    const user = userEvent.setup();
    await user.type(screen.getByLabelText('Registration code (from the site owner)'), 'not-the-code');
    await user.type(screen.getByLabelText('Organization name'), 'Acme Builders');
    await user.type(screen.getByLabelText('Your name'), 'Olivia Owner');
    await user.type(screen.getByLabelText('Email'), 'owner@acme.test');
    await user.type(screen.getByLabelText('Password (10+ characters, letters and digits)'), 'Secret12345');
    await user.type(screen.getByLabelText('Confirm password'), 'Secret12345');
    await user.click(screen.getByRole('button', { name: 'Create organization' }));

    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(fetchMock.mock.calls[0][0]).toMatch(/\/auth\/register$/);
    expect(JSON.parse(fetchMock.mock.calls[0][1]!.body as string)).toEqual({
      organizationName: 'Acme Builders', slug: 'acme-builders', adminName: 'Olivia Owner',
      adminEmail: 'owner@acme.test', password: 'Secret12345', registrationCode: 'not-the-code',
    });
    expect(sessionStore.get()).toBeNull();
  });

  it('shows the server error when sign-in fails', async () => {
    vi.stubGlobal('fetch', vi.fn(async () =>
      new Response(JSON.stringify({ title: 'Invalid organization, email or password.' }), { status: 401, headers: { 'Content-Type': 'application/json' } })));
    renderApp('/login');
    const user = userEvent.setup();
    await user.type(screen.getByLabelText('Organization ID'), 'acme');
    await user.type(screen.getByLabelText('Email'), 'x@y.test');
    await user.type(screen.getByLabelText('Password'), 'wrongpass1');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Invalid organization, email or password.');
  });

  it('hides admin-only navigation from viewers', async () => {
    sessionStore.set({
      token: 't', expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'u2', email: 'v@acme.test', displayName: 'Vic Viewer', role: 'Viewer', isActive: true, lastLoginUtc: null },
      tenant: { id: 't1', name: 'Acme Builders', slug: 'acme' },
    });
    vi.stubGlobal('fetch', vi.fn(async () => new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } })));
    renderApp('/');
    await waitFor(() => expect(screen.getByText('Vic Viewer')).toBeInTheDocument());
    expect(screen.queryByRole('link', { name: 'Users' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Data Export' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Settings' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Invoices' })).toBeInTheDocument();
  });
});

describe('settings', () => {
  it('lets an administrator switch the check paper to green', async () => {
    sessionStore.set({
      token: 't', expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'u1', email: 'owner@acme.test', displayName: 'Olivia Owner', role: 'Admin', isActive: true, lastLoginUtc: null },
      tenant: { id: 't1', name: 'Acme Builders', slug: 'acme' },
    });
    let stored = 'Blue';
    const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
      if (url.startsWith('/api/organization/settings') && init?.method === 'PUT') stored = JSON.parse(init.body as string).checkPaperColor;
      const body = url.startsWith('/api/organization/settings') ? { name: 'Acme Builders', slug: 'acme', checkPaperColor: stored } : {};
      return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderApp('/settings');
    const user = userEvent.setup();
    const blue = await screen.findByRole('radio', { name: 'Blue safety paper' });
    await waitFor(() => expect(blue).toBeChecked());
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled(); // nothing changed yet

    await user.click(screen.getByRole('radio', { name: 'Green safety paper' }));
    await user.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByRole('status')).toHaveTextContent('Saved.');
    const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')!;
    expect(JSON.parse(put[1]!.body as string)).toEqual({ checkPaperColor: 'Green' });
    await waitFor(() => expect(screen.getByRole('radio', { name: 'Green safety paper' })).toBeChecked());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled());
  });
});

describe('balance sheet export', () => {
  it('downloads the Excel balance sheet for the chosen years', async () => {
    sessionStore.set({
      token: 't', expiresUtc: new Date(Date.now() + 3_600_000).toISOString(),
      user: { id: 'u1', email: 'owner@acme.test', displayName: 'Olivia Owner', role: 'Admin', isActive: true, lastLoginUtc: null },
      tenant: { id: 't1', name: 'Acme Builders', slug: 'acme' },
    });
    const fetchMock = vi.fn(async (_url: string, _init?: RequestInit) => new Response('xlsx-bytes', { // plain string body: jsdom's Blob isn't readable by Node 22's Response
      status: 200,
      headers: { 'Content-Disposition': 'attachment; filename=acme-balance-sheet-2024-2025.xlsx' },
    }));
    vi.stubGlobal('fetch', fetchMock);
    const createObjectURL = vi.fn(() => 'blob:balance-sheet');
    Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() });

    renderApp('/exports');
    const user = userEvent.setup();
    const thisYear = new Date().getFullYear();
    await user.selectOptions(await screen.findByLabelText('First year'), String(thisYear - 1));
    await user.selectOptions(screen.getByLabelText('Last year'), String(thisYear - 2));
    expect(screen.getByRole('button', { name: 'Download .xlsx' })).toBeDisabled();
    expect(screen.getByRole('status')).toHaveTextContent('The first year must be on or before the last year.');

    await user.selectOptions(screen.getByLabelText('Last year'), String(thisYear));
    await user.click(screen.getByRole('button', { name: 'Download .xlsx' }));

    await waitFor(() => expect(createObjectURL).toHaveBeenCalled());
    const exportCall = fetchMock.mock.calls.find(([url]) => url.includes('/exports/balance-sheet'));
    expect(exportCall?.[0]).toBe(`/api/exports/balance-sheet?fromYear=${thisYear - 1}&toYear=${thisYear}`);
  });
});

describe('LineItemsEditor', () => {
  function Harness() {
    const [lines, setLines] = useState<LineItemInput[]>([{ description: 'Labor', quantity: 2, unitPrice: 50 }]);
    return <LineItemsEditor lines={lines} taxRate={10} onChange={setLines} />;
  }

  it('recalculates totals as lines are added and edited', async () => {
    render(<Harness />);
    expect(screen.getByTestId('doc-total')).toHaveTextContent('$110.00');

    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: '+ Add line' }));
    await user.type(screen.getByLabelText('Line 2 description'), 'Materials');
    const price = screen.getByLabelText('Line 2 unit price');
    await user.clear(price);
    await user.type(price, '25');

    expect(screen.getByTestId('doc-total')).toHaveTextContent('$137.50');

    await user.click(screen.getAllByRole('button', { name: 'Remove' })[1]);
    expect(screen.getByTestId('doc-total')).toHaveTextContent('$110.00');
  });
});
