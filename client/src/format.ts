import type { LineItemInput } from './types';

const currency = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });

export function formatMoney(value: number | null | undefined): string {
  return currency.format(value ?? 0);
}

/** Rounds to cents, half away from zero (matches the server's MidpointRounding.AwayFromZero). */
export function round2(value: number): number {
  return (Math.sign(value) * Math.round(Math.abs(value) * 100 + 1e-9)) / 100;
}

/** Formats an ISO date (yyyy-MM-dd) without timezone shifting. */
export function formatDate(iso: string | null | undefined): string {
  if (!iso) return '';
  const [y, m, d] = iso.slice(0, 10).split('-').map(Number);
  return new Date(y, m - 1, d).toLocaleDateString('en-US', { year: 'numeric', month: 'short', day: 'numeric' });
}

export function todayIso(): string {
  const d = new Date();
  return toIso(d);
}

export function addDaysIso(iso: string, days: number): string {
  const [y, m, d] = iso.split('-').map(Number);
  return toIso(new Date(y, m - 1, d + days));
}

function toIso(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

export interface Totals { subtotal: number; taxAmount: number; total: number }

/** Client-side preview of document totals; the server recomputes authoritatively. */
export function calculateTotals(lines: LineItemInput[], taxRatePercent: number): Totals {
  const subtotal = round2(lines.reduce((sum, l) => sum + round2((Number(l.quantity) || 0) * (Number(l.unitPrice) || 0)), 0));
  const taxAmount = round2((subtotal * (Number(taxRatePercent) || 0)) / 100);
  return { subtotal, taxAmount, total: round2(subtotal + taxAmount) };
}

/** Splits PascalCase enum values for display: "PartiallyPaid" -> "Partially Paid". */
export function humanize(value: string): string {
  return value.replace(/([a-z])([A-Z])/g, '$1 $2');
}
