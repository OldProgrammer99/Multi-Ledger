import { Navigate, NavLink, Outlet, Route, Routes } from 'react-router-dom';
import { useAuth } from './auth';
import LoginPage from './pages/LoginPage';
import RegisterPage from './pages/RegisterPage';
import DashboardPage from './pages/DashboardPage';
import PartiesPage from './pages/PartiesPage';
import EstimatesPage from './pages/EstimatesPage';
import InvoicesPage from './pages/InvoicesPage';
import PurchaseOrdersPage from './pages/PurchaseOrdersPage';
import PaymentsPage from './pages/PaymentsPage';
import JournalPage from './pages/JournalPage';
import LedgerPage from './pages/LedgerPage';
import AccountsPage from './pages/AccountsPage';
import UsersPage from './pages/UsersPage';
import ExportsPage from './pages/ExportsPage';
import SettingsPage from './pages/SettingsPage';
import PayrollPage from './pages/PayrollPage';
import ReportsPage from './pages/ReportsPage';

function RequireAuth() {
  const { session } = useAuth();
  return session ? <Layout /> : <Navigate to="/login" replace />;
}

function Layout() {
  const { session, logout, hasRole, canWrite } = useAuth();
  const links: [string, string, boolean][] = [
    ['/', 'Dashboard', true],
    ['/clients', 'Clients', true],
    ['/estimates', 'Estimates', true],
    ['/invoices', 'Invoices', true],
    ['/vendors', 'Vendors', true],
    ['/purchase-orders', 'Purchase Orders', true],
    ['/payments', 'Payments', true],
    ['/payroll', 'Payroll', canWrite],
    ['/journal', 'General Journal', true],
    ['/ledger', 'General Ledger', true],
    ['/accounts', 'Chart of Accounts', true],
    ['/reports', 'Reports', true],
    ['/exports', 'Data Export', canWrite],
    ['/users', 'Users', hasRole('Admin')],
    ['/settings', 'Settings', hasRole('Admin')],
  ];
  return (
    <div className="shell">
      <aside className="sidebar">
        <div className="brand">MultiLedger</div>
        <div className="org" title={session!.tenant.slug}>{session!.tenant.name}</div>
        <nav>
          {links.filter(([, , show]) => show).map(([to, label]) => (
            <NavLink key={to} to={to} end={to === '/'}>{label}</NavLink>
          ))}
        </nav>
      </aside>
      <div className="main">
        <header className="topbar">
          <span>{session!.user.displayName} <span className="badge">{session!.user.role}</span></span>
          <button className="link" onClick={logout}>Sign out</button>
        </header>
        <main className="content">
          <Outlet />
        </main>
      </div>
    </div>
  );
}

export default function App() {
  const { session } = useAuth();
  return (
    <Routes>
      <Route path="/login" element={session ? <Navigate to="/" replace /> : <LoginPage />} />
      <Route path="/register" element={session ? <Navigate to="/" replace /> : <RegisterPage />} />
      <Route element={<RequireAuth />}>
        <Route index element={<DashboardPage />} />
        <Route path="clients" element={<PartiesPage key="clients" kind="clients" />} />
        <Route path="vendors" element={<PartiesPage key="vendors" kind="vendors" />} />
        <Route path="estimates" element={<EstimatesPage />} />
        <Route path="invoices" element={<InvoicesPage />} />
        <Route path="purchase-orders" element={<PurchaseOrdersPage />} />
        <Route path="payments" element={<PaymentsPage />} />
        <Route path="payroll" element={<PayrollPage />} />
        <Route path="journal" element={<JournalPage />} />
        <Route path="ledger" element={<LedgerPage />} />
        <Route path="accounts" element={<AccountsPage />} />
        <Route path="reports" element={<ReportsPage />} />
        <Route path="exports" element={<ExportsPage />} />
        <Route path="users" element={<UsersPage />} />
        <Route path="settings" element={<SettingsPage />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
