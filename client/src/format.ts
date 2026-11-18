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

const ONES = ['zero', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine', 'ten', 'eleven', 'twelve',
  'thirteen', 'fourteen', 'fifteen', 'sixteen', 'seventeen', 'eighteen', 'nineteen'];
const TENS = ['', '', 'twenty', 'thirty', 'forty', 'fifty', 'sixty', 'seventy', 'eighty', 'ninety'];
const SCALES = ['', 'thousand', 'million', 'billion'];

function wordsUnder1000(n: number): string {
  const parts: string[] = [];
  if (n >= 100) parts.push(`${ONES[Math.floor(n / 100)]} hundred`);
  const rest = n % 100;
  if (rest > 0 || parts.length === 0) {
    parts.push(rest < 20 ? ONES[rest] : `${TENS[Math.floor(rest / 10)]}${rest % 10 ? `-${ONES[rest % 10]}` : ''}`);
  }
  return parts.join(' ');
}

/**
 * The written amount line of a check: 1234.56 -> "One thousand two hundred thirty-four and 56/100".
 * Returns '' for negative, non-finite or out-of-range (a trillion or more) amounts.
 */
export function amountInWords(value: number): string {
  if (!Number.isFinite(value) || value < 0) return '';
  const totalCents = Math.round(value * 100);
  let dollars = Math.floor(totalCents / 100);
  const cents = totalCents % 100;
  if (dollars >= 1e12) return '';
  const groups: string[] = [];
  for (let scale = 0; dollars > 0; scale++, dollars = Math.floor(dollars / 1000)) {
    const group = dollars % 1000;
    if (group > 0) groups.unshift(`${wordsUnder1000(group)}${SCALES[scale] ? ` ${SCALES[scale]}` : ''}`);
  }
  const words = groups.length ? groups.join(' ') : 'zero';
  return `${words[0].toUpperCase()}${words.slice(1)} and ${String(cents).padStart(2, '0')}/100`;
}
