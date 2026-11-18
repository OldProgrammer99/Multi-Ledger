import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import PaymentForm from '../components/PaymentForm';
import type { AccountDto, InvoiceDto, PurchaseOrderDto } from '../types';

const accounts: Partial<AccountDto>[] = [
  { id: 'cash', code: '1000', name: 'Cash', systemTag: 'Cash', type: 'Asset' },
  { id: 'deposits', code: '2300', name: 'Customer Deposits', systemTag: 'CustomerDeposits', type: 'Liability' },
  { id: 'opex', code: '6000', name: 'Operating Expenses', systemTag: 'None', type: 'Expense' },
];
const invoices: Partial<InvoiceDto>[] = [
  { id: 'inv1', number: 7, clientName: 'Globex', status: 'Issued', balanceDue: 250 },
  { id: 'inv2', number: 8, clientName: 'Globex', status: 'Paid', balanceDue: 0 },
];
const pos: Partial<PurchaseOrderDto>[] = [{ id: 'po1', number: 3, vendorName: 'Lumber Yard', status: 'Issued', balanceDue: 900 }];

function mockApi(paper: 'Blue' | 'Green' = 'Blue') {
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    const body =
      init?.method === 'POST' ? { id: 'p1', number: 1, amount: JSON.parse(init.body as string).amount, status: 'Succeeded' } :
      url.startsWith('/api/accounts') ? accounts :
      url.startsWith('/api/invoices') ? invoices :
      url.startsWith('/api/purchase-orders') ? pos :
      url.startsWith('/api/clients') ? [{ id: 'c1', name: 'Globex' }] :
      url.startsWith('/api/vendors') ? [{ id: 'v1', name: 'Lumber Yard' }] :
      url.startsWith('/api/organization/settings') ? { name: 'Acme Builders', slug: 'acme', checkPaperColor: paper } : [];
    return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

const postedBody = (fetchMock: ReturnType<typeof mockApi>) => {
  const call = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!;
  return JSON.parse(call[1]!.body as string);
};

describe('PaymentForm', () => {
  it('records an unlinked incoming payment to Customer Deposits by default', async () => {
    const fetchMock = mockApi();
    const onRecorded = vi.fn();
    render(<PaymentForm direction="Incoming" onClose={() => {}} onRecorded={onRecorded} />);
    const user = userEvent.setup();

    // Only open invoices are offered for linking; the cash account is never offered as the offset.
    await waitFor(() => expect(screen.getByRole('option', { name: /INV-7/ })).toBeInTheDocument());
    expect(screen.queryByRole('option', { name: /INV-8/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /1000 · Cash/ })).not.toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText('Party'), 'c1');
    const amount = screen.getByLabelText('Amount');
    await user.clear(amount);
    await user.type(amount, '500');
    await user.click(screen.getByRole('button', { name: 'Record receipt' }));

    await waitFor(() => expect(onRecorded).toHaveBeenCalled());
    expect(postedBody(fetchMock)).toMatchObject({
      direction: 'Incoming', amount: 500, invoiceId: null, clientId: 'c1', accountId: null, purchaseOrderId: null, vendorId: null,
    });
  });

  it('links an incoming payment to an invoice and defaults the amount to its balance', async () => {
    const fetchMock = mockApi();
    render(<PaymentForm direction="Incoming" onClose={() => {}} onRecorded={() => {}} />);
    const user = userEvent.setup();
    await waitFor(() => expect(screen.getByRole('option', { name: /INV-7/ })).toBeInTheDocument());

    await user.selectOptions(screen.getByLabelText('Linked document'), 'inv1');
    expect(screen.getByLabelText('Amount')).toHaveValue(250);
    expect(screen.queryByLabelText('Party')).not.toBeInTheDocument(); // party comes from the invoice
    await user.click(screen.getByRole('button', { name: 'Record receipt' }));

    await waitFor(() => expect(postedBody(fetchMock)).toMatchObject({ invoiceId: 'inv1', amount: 250, clientId: null }));
  });

  it('records an outgoing payment against a purchase order', async () => {
    const fetchMock = mockApi();
    const po = pos[0] as PurchaseOrderDto;
    render(<PaymentForm direction="Outgoing" purchaseOrder={po} onClose={() => {}} onRecorded={() => {}} />);
    const user = userEvent.setup();

    expect(screen.getByText(/Pay purchase order — PO-3/)).toBeInTheDocument();
    expect(screen.getByLabelText('Amount')).toHaveValue(900);
    await user.click(screen.getByRole('button', { name: 'Record payment' }));

    await waitFor(() => expect(postedBody(fetchMock)).toMatchObject({
      direction: 'Outgoing', purchaseOrderId: 'po1', invoiceId: null, amount: 900, cardToken: null,
    }));
  });

  it('requires an account for an unlinked outgoing payment', async () => {
    mockApi();
    render(<PaymentForm direction="Outgoing" onClose={() => {}} onRecorded={() => {}} />);
    await waitFor(() => expect(screen.getByRole('option', { name: /PO-3/ })).toBeInTheDocument());
    expect(screen.getByLabelText('Account')).toBeRequired();
    expect(screen.getByRole('option', { name: /6000 · Operating Expenses/ })).toBeInTheDocument();
  });

  it('shows an outgoing check payment as a check on the organization safety paper', async () => {
    const fetchMock = mockApi('Green');
    const onRecorded = vi.fn();
    render(<PaymentForm direction="Outgoing" onClose={() => {}} onRecorded={onRecorded} />);
    const user = userEvent.setup();

    const check = await screen.findByRole('group', { name: 'Check' });
    await waitFor(() => expect(check).toHaveAttribute('data-paper', 'Green'));
    expect(check).toHaveClass('paper-green');
    expect(await within(check).findByText('Acme Builders')).toBeInTheDocument();

    // The check fields sit on the check; the stub fields (account, method) stay above it.
    await waitFor(() => expect(within(check).getByRole('option', { name: 'Lumber Yard' })).toBeInTheDocument());
    await user.selectOptions(within(check).getByLabelText('Party'), 'v1');
    await user.type(within(check).getByLabelText('Check number'), '1024');
    const amount = within(check).getByLabelText('Amount');
    await user.clear(amount);
    await user.type(amount, '1234.56');
    expect(amount).toHaveDisplayValue('1234.56'); // no leading zero after clearing
    expect(within(check).getByTestId('amount-in-words')).toHaveTextContent('One thousand two hundred thirty-four and 56/100');
    await user.type(within(check).getByLabelText('Memo'), 'Lumber, May');
    expect(within(check).queryByLabelText('Account')).not.toBeInTheDocument();
    await user.selectOptions(screen.getByLabelText('Account'), 'opex');
    await user.click(screen.getByRole('button', { name: 'Record payment' }));

    await waitFor(() => expect(onRecorded).toHaveBeenCalled());
    expect(postedBody(fetchMock)).toMatchObject({
      direction: 'Outgoing', method: 'Check', vendorId: 'v1', reference: '1024', amount: 1234.56, memo: 'Lumber, May', accountId: 'opex',
    });
  });

  it('prints the purchase order vendor as the payee and uses the plain form for other methods', async () => {
    mockApi();
    render(<PaymentForm direction="Outgoing" purchaseOrder={pos[0] as PurchaseOrderDto} onClose={() => {}} onRecorded={() => {}} />);
    const user = userEvent.setup();

    const check = await screen.findByRole('group', { name: 'Check' });
    expect(within(check).getByText('Lumber Yard')).toBeInTheDocument();
    expect(within(check).queryByLabelText('Party')).not.toBeInTheDocument();
    expect(check).toHaveClass('paper-blue');

    await user.selectOptions(screen.getByLabelText('Method'), 'BankTransfer');
    expect(screen.queryByRole('group', { name: 'Check' })).not.toBeInTheDocument();
    expect(screen.getByLabelText('Reference (check #, etc.)')).toBeInTheDocument();
  });

  it('never shows a check for incoming payments', async () => {
    mockApi();
    render(<PaymentForm direction="Incoming" onClose={() => {}} onRecorded={() => {}} />);
    await waitFor(() => expect(screen.getByRole('option', { name: /INV-7/ })).toBeInTheDocument());
    expect(screen.getByLabelText('Method')).toHaveValue('Check');
    expect(screen.queryByRole('group', { name: 'Check' })).not.toBeInTheDocument();
  });
});
