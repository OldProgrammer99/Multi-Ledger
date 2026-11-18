import type { ReactNode } from 'react';
import { amountInWords } from '../format';
import NumberInput from './NumberInput';
import type { CheckPaperColor } from '../types';

interface Props {
  paper: CheckPaperColor;
  payerName: string;
  /** "Pay to the order of": a vendor picker, or the vendor's name when it comes from a purchase order. */
  payee: ReactNode;
  checkNumber: string;
  onCheckNumber: (v: string) => void;
  date: string;
  onDate: (v: string) => void;
  amount: number;
  onAmount: (v: number) => void;
  maxAmount?: number;
  memo: string;
  onMemo: (v: string) => void;
}

/**
 * The outgoing-payment fields laid out as a business check on safety paper, with each input where
 * it appears on a real check. The bottom line imitates the magnetic (MICR) line and is decorative.
 */
export default function CheckWriter(p: Props) {
  const words = amountInWords(p.amount);
  return (
    <div className={`check safety-paper paper-${p.paper.toLowerCase()}`} role="group" aria-label="Check" data-paper={p.paper}>
      <div className="check-top">
        <div className="check-payer">{p.payerName}</div>
        <div className="check-meta">
          <label className="check-no">
            <span>No.</span>
            <input value={p.checkNumber} onChange={(e) => p.onCheckNumber(e.target.value)} inputMode="numeric" maxLength={20} aria-label="Check number" />
          </label>
          <label className="check-date">
            <span>Date</span>
            <input type="date" value={p.date} onChange={(e) => p.onDate(e.target.value)} required aria-label="Date" />
          </label>
        </div>
      </div>

      <div className="check-payee-row">
        <label className="check-payee">
          <span>Pay to the<br />order of</span>
          {p.payee}
        </label>
        <label className="check-amount">
          <span>$</span>
          <NumberInput step="0.01" min="0.01" max={p.maxAmount} value={p.amount}
            onValueChange={p.onAmount} required aria-label="Amount" />
        </label>
      </div>

      <div className="check-words">
        <span className="check-words-text" data-testid="amount-in-words">{words}</span>
        <span className="check-caption">Dollars</span>
      </div>

      <div className="check-bottom">
        <label className="check-memo">
          <span>Memo</span>
          <input value={p.memo} onChange={(e) => p.onMemo(e.target.value)} maxLength={200} aria-label="Memo" />
        </label>
        <div className="check-signature"><span className="check-caption">Authorized signature</span></div>
      </div>

      <div className="check-micr" aria-hidden="true">
        {(p.checkNumber.replace(/\D/g, '') || '0').padStart(6, '0')}&nbsp;&nbsp;&nbsp;000000000&nbsp;&nbsp;&nbsp;0000000000
      </div>
    </div>
  );
}
