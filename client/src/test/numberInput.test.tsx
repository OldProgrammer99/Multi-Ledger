import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import NumberInput from '../components/NumberInput';

function Harness({ initial = 0, reset }: { initial?: number; reset?: number }) {
  const [value, setValue] = useState(initial);
  return (
    <>
      <NumberInput aria-label="Amount" step="0.01" value={value} onValueChange={setValue} />
      <output data-testid="value">{value}</output>
      {reset !== undefined && <button onClick={() => setValue(reset)}>Reset</button>}
    </>
  );
}

describe('NumberInput', () => {
  it('does not put a 0 in front of what is typed after clearing the field', async () => {
    render(<Harness initial={0} />);
    const user = userEvent.setup();
    const input = screen.getByLabelText('Amount');

    await user.clear(input);
    expect(input).toHaveDisplayValue(''); // stays empty instead of snapping back to "0"
    expect(screen.getByTestId('value')).toHaveTextContent('0');

    await user.type(input, '2418.75');
    expect(input).toHaveDisplayValue('2418.75');
    expect(screen.getByTestId('value')).toHaveTextContent('2418.75');
  });

  it('replaces an existing amount cleanly', async () => {
    render(<Harness initial={900} />);
    const user = userEvent.setup();
    const input = screen.getByLabelText('Amount');
    expect(input).toHaveDisplayValue('900');

    await user.clear(input);
    await user.type(input, '45.5');
    expect(input).toHaveDisplayValue('45.5');
    expect(screen.getByTestId('value')).toHaveTextContent('45.5');
  });

  it('shows values set by the parent, including after the user cleared the field', async () => {
    render(<Harness initial={10} reset={250} />);
    const user = userEvent.setup();
    const input = screen.getByLabelText('Amount');

    await user.clear(input);
    await user.click(screen.getByRole('button', { name: 'Reset' }));
    expect(input).toHaveDisplayValue('250');
  });
});
