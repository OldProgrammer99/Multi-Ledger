import { describe, expect, it } from 'vitest';
import { addDaysIso, amountInWords, calculateTotals, formatDate, formatMoney, humanize, round2 } from '../format';

describe('round2', () => {
  it.each([
    [1.005, 1.01],
    [2.675, 2.68],
    [-1.005, -1.01],
    [10, 10],
    [0.1 + 0.2, 0.3],
  ])('rounds %f to %f (half away from zero)', (input, expected) => {
    expect(round2(input)).toBe(expected);
  });
});

describe('calculateTotals', () => {
  it('matches the server calculation including per-line rounding', () => {
    const totals = calculateTotals(
      [
        { description: 'A', quantity: 3, unitPrice: 33.333 },
        { description: 'B', quantity: 2, unitPrice: 10.005 },
      ],
      8.25,
    );
    expect(totals).toEqual({ subtotal: 120.01, taxAmount: 9.9, total: 129.91 });
  });

  it('treats blank values as zero', () => {
    expect(calculateTotals([{ description: '', quantity: Number.NaN, unitPrice: 5 }], Number.NaN)).toEqual({ subtotal: 0, taxAmount: 0, total: 0 });
  });
});

describe('formatting', () => {
  it('formats currency in USD', () => {
    expect(formatMoney(1234.5)).toBe('$1,234.50');
    expect(formatMoney(null)).toBe('$0.00');
  });

  it('formats ISO dates without timezone drift', () => {
    expect(formatDate('2026-01-01')).toBe('Jan 1, 2026');
    expect(formatDate(null)).toBe('');
  });

  it('adds days across month boundaries', () => {
    expect(addDaysIso('2026-01-31', 1)).toBe('2026-02-01');
    expect(addDaysIso('2026-12-15', 30)).toBe('2027-01-14');
  });

  it('humanizes enum names', () => {
    expect(humanize('PartiallyPaid')).toBe('Partially Paid');
    expect(humanize('Draft')).toBe('Draft');
  });
});

describe('amountInWords', () => {
  it.each([
    [0, 'Zero and 00/100'],
    [5, 'Five and 00/100'],
    [0.07, 'Zero and 07/100'],
    [13.5, 'Thirteen and 50/100'],
    [21, 'Twenty-one and 00/100'],
    [90.1, 'Ninety and 10/100'],
    [100, 'One hundred and 00/100'],
    [1234.56, 'One thousand two hundred thirty-four and 56/100'],
    [1000000, 'One million and 00/100'],
    [2005017.99, 'Two million five thousand seventeen and 99/100'],
    [0.999, 'One and 00/100'],
  ])('writes %f as "%s"', (amount, words) => {
    expect(amountInWords(amount)).toBe(words);
  });

  it.each([-1, Number.NaN, Number.POSITIVE_INFINITY, 1e12])('returns nothing for %f', (amount) => {
    expect(amountInWords(amount)).toBe('');
  });
});
