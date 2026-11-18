import { useState } from 'react';
import { api } from '../api';
import { useAuth } from '../auth';
import { ErrorBanner, Loading, PageHeader, Panel } from '../components/ui';
import { useAction, useAsync } from '../hooks';
import type { CheckPaperColor, OrganizationSettingsDto } from '../types';

const papers: { value: CheckPaperColor; label: string }[] = [
  { value: 'Blue', label: 'Blue safety paper' },
  { value: 'Green', label: 'Green safety paper' },
];

/** Organization-wide settings. Administrators only. */
export default function SettingsPage() {
  const { hasRole } = useAuth();
  const settings = useAsync(() => api.get<OrganizationSettingsDto>('/organization/settings'));
  const [choice, setChoice] = useState<CheckPaperColor | null>(null);
  const [saved, setSaved] = useState(false);
  const action = useAction();

  if (!hasRole('Admin')) return <ErrorBanner message="Only administrators can change organization settings." />;

  const stored = settings.data?.checkPaperColor;
  const current = choice ?? stored ?? 'Blue';

  const save = async () => {
    setSaved(false);
    if (await action.run(() => api.put<OrganizationSettingsDto>('/organization/settings', { checkPaperColor: current }))) {
      setChoice(null);
      settings.reload();
      setSaved(true);
    }
  };

  return (
    <>
      <PageHeader title="Settings" />
      <Panel title="Checks">
        <p className="muted">The paper shown when someone records an outgoing payment by check.</p>
        <ErrorBanner message={settings.error ?? action.error} />
        <Loading show={settings.loading && !settings.data} />
        <fieldset className="paper-options" disabled={!settings.data}>
          <legend>Check paper color</legend>
          {papers.map((p) => (
            <label key={p.value} className={`paper-option${current === p.value ? ' selected' : ''}`}>
              <input type="radio" name="check-paper" value={p.value} checked={current === p.value}
                onChange={() => { setChoice(p.value); setSaved(false); }} />
              <span className={`paper-swatch safety-paper paper-${p.value.toLowerCase()}`} aria-hidden="true" />
              <span>{p.label}</span>
            </label>
          ))}
        </fieldset>
        <div className="form-actions" style={{ alignItems: 'center' }}>
          <button onClick={() => void save()} disabled={action.busy || !settings.data || current === stored}>
            {action.busy ? 'Saving…' : 'Save'}
          </button>
          {saved && <span className="muted" role="status">Saved.</span>}
        </div>
      </Panel>
    </>
  );
}
