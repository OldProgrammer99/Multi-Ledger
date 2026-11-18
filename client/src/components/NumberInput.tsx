import { useEffect, useState, type InputHTMLAttributes } from 'react';

type Props = Omit<InputHTMLAttributes<HTMLInputElement>, 'type' | 'value' | 'onChange'> & {
  value: number;
  onValueChange: (value: number) => void;
};

const toNumber = (text: string) => (text.trim() === '' ? 0 : Number(text));

/**
 * A numeric input that can be empty while the user is editing it. A plain controlled
 * `<input type="number" value={n}>` writes "0" back into a field the user has just cleared, so the
 * next keystroke produced values like "02418.75". Here an empty field reports 0 to the parent but
 * stays empty on screen, and values set by the parent (such as a default amount) still show up.
 */
export default function NumberInput({ value, onValueChange, ...rest }: Props) {
  const [text, setText] = useState(() => String(value));

  // Follow changes made by the parent, but keep what the user typed if it already means the same number
  // (e.g. "" for 0, or "1." while typing 1.5).
  useEffect(() => {
    setText((current) => (toNumber(current) === value ? current : String(value)));
  }, [value]);

  return (
    <input
      {...rest}
      type="number"
      value={text}
      onChange={(e) => {
        setText(e.target.value);
        onValueChange(toNumber(e.target.value));
      }}
    />
  );
}
