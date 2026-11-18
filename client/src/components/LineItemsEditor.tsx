import { calculateTotals, formatMoney, round2 } from '../format';
import type { LineItemInput } from '../types';

interface Props {
  lines: LineItemInput[];
  taxRate: number;
  onChange: (lines: LineItemInput[]) => void;
}

export const emptyLine = (): LineItemInput => ({ description: '', quantity: 1, unitPrice: 0 });

export default function LineItemsEditor({ lines, taxRate, onChange }: Props) {
  const totals = calculateTotals(lines, taxRate);
  const update = (i: number, patch: Partial<LineItemInput>) =>
    onChange(lines.map((l, idx) => (idx === i ? { ...l, ...patch } : l)));

  return (
    <div className="line-items">
      <table>
        <thead>
          <tr>
            <th>Description</th>
            <th className="num">Qty</th>
            <th className="num">Unit price</th>
            <th className="num">Amount</th>
            <th />
          </tr>
        </thead>
        <tbody>
          {lines.map((l, i) => (
            <tr key={i}>
              <td>
                <input aria-label={`Line ${i + 1} description`} value={l.description} required
                  onChange={(e) => update(i, { description: e.target.value })} />
              </td>
              <td className="num">
                <input aria-label={`Line ${i + 1} quantity`} type="number" min="0.0001" step="any" value={l.quantity}
                  onChange={(e) => update(i, { quantity: Number(e.target.value) })} />
              </td>
              <td className="num">
                <input aria-label={`Line ${i + 1} unit price`} type="number" min="0" step="0.01" value={l.unitPrice}
                  onChange={(e) => update(i, { unitPrice: Number(e.target.value) })} />
              </td>
              <td className="num">{formatMoney(round2(l.quantity * l.unitPrice))}</td>
              <td>
                {lines.length > 1 && (
                  <button type="button" className="link danger" onClick={() => onChange(lines.filter((_, idx) => idx !== i))}>
                    Remove
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
        <tfoot>
          <tr><td colSpan={3} className="num">Subtotal</td><td className="num">{formatMoney(totals.subtotal)}</td><td /></tr>
          <tr><td colSpan={3} className="num">Tax ({taxRate || 0}%)</td><td className="num">{formatMoney(totals.taxAmount)}</td><td /></tr>
          <tr className="total"><td colSpan={3} className="num">Total</td><td className="num" data-testid="doc-total">{formatMoney(totals.total)}</td><td /></tr>
        </tfoot>
      </table>
      <button type="button" className="secondary" onClick={() => onChange([...lines, emptyLine()])}>+ Add line</button>
    </div>
  );
}
