import { useEffect, useState } from 'react';
import { api, fmtN, fmtTime } from '../api';
import type { GeneratorStatus } from '../api';
import { Button, Card, Chip, MODE_LABEL, Notice, ProgressBar } from '../ui';

const ACTIONS = ['Customer order', 'Ship order', 'Invoice order', 'Customer payment', 'Receive inventory', 'Pay vendors', 'Cancel order'];

export default function Generator({ gen, onChange }: { gen: GeneratorStatus | null; onChange: (g: GeneratorStatus) => void }) {
  const [rateInput, setRateInput] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (gen && rateInput === '') setRateInput(String(gen.rate));
  }, [gen, rateInput]);

  // Poll faster while this screen is open.
  useEffect(() => {
    const id = window.setInterval(() => api<GeneratorStatus>('/generator').then(onChange).catch(() => undefined), 1000);
    return () => window.clearInterval(id);
  }, [onChange]);

  const run = async (path: string, method: string, body?: unknown) => {
    setBusy(true);
    setError('');
    try {
      onChange(await api<GeneratorStatus>(path, { method, body }));
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const applyRate = () => {
    const v = Number(rateInput);
    if (rateInput.trim() === '' || !Number.isInteger(v) || v < 0 || v > 600) {
      setError('Enter a whole number from 0 to 600.');
      return;
    }
    run('/generator/rate', 'PUT', { rate: v });
  };

  if (!gen) return null;
  const [tone, label] = MODE_LABEL[gen.mode];
  const counts = ACTIONS.map((a) => gen.counts[a] ?? 0);
  const max = Math.max(1, ...counts);
  const busyMode = gen.mode === 'seeding' || gen.mode === 'resetting';

  return (
    <div>
      <div style={{ display: 'flex', gap: 16, alignItems: 'stretch' }}>
        <Card title="Generator" style={{ flex: 2 }} right={<Chip tone={tone}>{label}</Chip>}>
          {error && <Notice tone="bad">{error}</Notice>}
          {gen.error && <Notice tone="bad">The generator stopped: {gen.error}</Notice>}
          {gen.mode === 'paused' && (
            <div style={{ color: 'var(--mute)', lineHeight: 1.5 }}>
              {gen.simClock ? <>Paused. History runs to <b style={{ color: 'var(--text)' }}>{fmtTime(gen.simClock)}</b>. </> : null}
              Start first fills in any time since then at full speed, following schedules and holidays, then continues in real time.
              After an app restart the generator always comes back paused.
            </div>
          )}
          {(gen.mode === 'catching_up' || gen.mode === 'seeding') && gen.progress && (
            <div>
              <div style={{ color: 'var(--mute)', marginBottom: 8 }}>
                {gen.mode === 'seeding' ? 'Seeding history' : 'Catching up'} at full speed. These transactions are dated in the past, in order.
              </div>
              <ProgressBar percent={gen.progress.percent} />
              <div style={{ marginTop: 6, fontSize: 13 }}>Simulated clock: <b>{fmtTime(gen.progress.at)}</b> · {gen.progress.percent}%</div>
            </div>
          )}
          {gen.mode === 'running' && (
            <div style={{ color: 'var(--mute)', lineHeight: 1.5 }}>
              Running in real time. The rate is the peak; outside busy hours most ticks produce nothing, and nothing happens on holidays.
            </div>
          )}
          {gen.message && gen.mode !== 'running' && <div style={{ marginTop: 10, fontSize: 13 }}>{gen.message}</div>}
          <div style={{ display: 'flex', alignItems: 'flex-end', gap: 12, marginTop: 18 }}>
            <label style={{ fontSize: 13, fontWeight: 600 }}>
              Peak rate (transactions per minute)
              <div style={{ display: 'flex', gap: 8, marginTop: 6 }}>
                <input value={rateInput} onChange={(e) => setRateInput(e.target.value)} style={{ width: 90 }} />
                <Button onClick={applyRate} disabled={busy}>Apply</Button>
              </div>
            </label>
            <div style={{ flex: 1 }} />
            {gen.mode === 'paused' ? (
              <Button kind="primary" onClick={() => run('/generator/start', 'POST')} disabled={busy} style={{ padding: '10px 26px', fontSize: 14 }}>Start</Button>
            ) : (
              <Button onClick={() => run('/generator/stop', 'POST')} disabled={busy || gen.mode === 'resetting'} style={{ padding: '10px 26px', fontSize: 14 }}>
                {gen.mode === 'seeding' ? 'Stop seeding' : 'Stop'}
              </Button>
            )}
          </div>
          <div style={{ fontSize: 12, color: 'var(--mute)', marginTop: 8 }}>0 to 600 · default 10 · 0 pauses the generator{busyMode ? '' : ''}</div>
        </Card>
        <Card title="Clock" style={{ flex: 1 }}>
          {[
            ['Now (company time)', fmtTime(gen.now)],
            ['Generated up to', fmtTime(gen.simClock)],
            ['Rate', `${gen.rate} per minute (peak)`],
          ].map(([k, v]) => (
            <div key={k} style={{ display: 'flex', justifyContent: 'space-between', padding: '7px 0', borderBottom: '1px solid var(--line-soft)', fontSize: 13 }}>
              <span style={{ color: 'var(--mute)' }}>{k}</span>
              <span>{v}</span>
            </div>
          ))}
          <div style={{ fontSize: 12, color: 'var(--mute)', marginTop: 10, lineHeight: 1.5 }}>
            Schedules, holidays, odds and payment habits come from the generator settings file (defaults built in).
          </div>
        </Card>
      </div>
      <div style={{ display: 'flex', gap: 16, alignItems: 'flex-start' }}>
        <Card title="Transactions by action (this run)" style={{ flex: 1 }}>
          {ACTIONS.map((a, i) => (
            <div key={a} style={{ display: 'flex', alignItems: 'center', gap: 10, padding: '4px 0', fontSize: 13 }}>
              <span style={{ width: 150 }}>{a}</span>
              <div style={{ flex: 1, height: 8, background: '#eef0f3', borderRadius: 4 }}>
                <div style={{ width: (counts[i] / max) * 100 + '%', height: '100%', background: 'var(--acc)', borderRadius: 4 }} />
              </div>
              <span style={{ width: 70, textAlign: 'right', color: 'var(--mute)' }}>{fmtN(counts[i])}</span>
            </div>
          ))}
        </Card>
        <Card title="Latest transactions" style={{ flex: 1 }}>
          {gen.recent.length === 0 ? (
            <div style={{ color: 'var(--mute)', fontSize: 13 }}>Nothing yet in this run.</div>
          ) : (
            <table style={{ width: '100%', fontSize: 13 }}>
              <thead>
                <tr>
                  {['Time', 'Action', 'Record', 'Loc.', 'Amount'].map((h) => (
                    <th key={h} style={{ textAlign: h === 'Amount' ? 'right' : 'left', color: 'var(--mute)', fontWeight: 600, fontSize: 12, padding: 6, borderBottom: '1px solid var(--line)' }}>{h}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {gen.recent.map((r, i) => (
                  <tr key={r.record + i}>
                    <td style={{ padding: 6, borderBottom: '1px solid var(--line-soft)', whiteSpace: 'nowrap' }}>{fmtTime(r.at, true)}</td>
                    <td style={{ padding: 6, borderBottom: '1px solid var(--line-soft)' }}>{r.action}</td>
                    <td style={{ padding: 6, borderBottom: '1px solid var(--line-soft)', fontFamily: 'var(--mono)' }}>{r.record}</td>
                    <td style={{ padding: 6, borderBottom: '1px solid var(--line-soft)' }}>{r.location || '—'}</td>
                    <td style={{ padding: 6, borderBottom: '1px solid var(--line-soft)', textAlign: 'right' }}>{r.amount || '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>
      </div>
    </div>
  );
}
