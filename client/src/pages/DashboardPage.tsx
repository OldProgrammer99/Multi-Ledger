import { api } from '../api';
import { ErrorBanner, Loading, PageHeader } from '../components/ui';
import { formatMoney } from '../format';
import { useAsync } from '../hooks';
import type { DashboardDto } from '../types';

export default function DashboardPage() {
  const { data, error, loading } = useAsync(() => api.get<DashboardDto>('/ledger/dashboard'));

  return (
    <>
      <PageHeader title="Dashboard" />
      <ErrorBanner message={error} />
      <Loading show={loading && !data} />
      {data && (
        <div className="cards">
          <Card label="Cash balance" value={formatMoney(data.cashBalance)} />
          <Card label="Accounts receivable" value={formatMoney(data.accountsReceivable)} />
          <Card label="Revenue (YTD)" value={formatMoney(data.revenueYearToDate)} />
          <Card label="Open invoices" value={String(data.openInvoices)} />
          <Card label="Overdue invoices" value={String(data.overdueInvoices)} />
          <Card label="Open estimates" value={String(data.openEstimates)} />
          <Card label="Active clients" value={String(data.activeClients)} />
          <Card label="Open purchase orders" value={String(data.openPurchaseOrders)} />
          <Card label="PO commitments" value={formatMoney(data.purchaseOrderCommitments)} />
        </div>
      )}
    </>
  );
}

function Card({ label, value }: { label: string; value: string }) {
  return (
    <div className="card">
      <div className="label">{label}</div>
      <div className="value">{value}</div>
    </div>
  );
}
