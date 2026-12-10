import React from 'react';
import type { GeneratorStatus } from './api';
import { fmtTime } from './api';

type Tone = 'acc' | 'ok' | 'warn' | 'bad' | 'mute';

const TONES: Record<Tone, [string, string]> = {
  acc: ['var(--acc)', 'var(--acc-bg)'],
  ok: ['var(--ok)', 'var(--ok-bg)'],
  warn: ['var(--warn)', 'var(--warn-bg)'],
  bad: ['var(--bad)', 'var(--bad-bg)'],
  mute: ['var(--mute)', '#f2f4f7'],
};

export function Chip({ tone = 'mute', children }: { tone?: Tone; children: React.ReactNode }) {
  const [color, bg] = TONES[tone];
  return (
    <span style={{ display: 'inline-block', padding: '2px 8px', borderRadius: 999, fontSize: 12, fontWeight: 600, color, background: bg, whiteSpace: 'nowrap' }}>
      {children}
    </span>
  );
}

export function Card({ title, right, children, style }: { title?: React.ReactNode; right?: React.ReactNode; children?: React.ReactNode; style?: React.CSSProperties }) {
  return (
    <section style={{ background: 'var(--panel)', border: '1px solid var(--line)', borderRadius: 10, padding: 18, marginBottom: 16, ...style }}>
      {(title || right) && (
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12, gap: 12 }}>
          <h3 style={{ margin: 0, fontSize: 15 }}>{title}</h3>
          {right}
        </div>
      )}
      {children}
    </section>
  );
}

export function Button({ kind, disabled, onClick, children, style, type = 'button' }: {
  kind?: 'primary' | 'danger';
  disabled?: boolean;
  onClick?: () => void;
  children: React.ReactNode;
  style?: React.CSSProperties;
  type?: 'button' | 'submit';
}) {
  const border = kind === 'primary' ? 'var(--acc)' : kind === 'danger' ? 'var(--bad)' : 'var(--line)';
  const bg = kind === 'primary' ? 'var(--acc)' : kind === 'danger' ? 'var(--bad)' : '#fff';
  return (
    <button
      type={type}
      disabled={disabled}
      onClick={onClick}
      style={{
        padding: '7px 13px', borderRadius: 6, border: '1px solid ' + border, background: bg,
        color: kind ? '#fff' : 'var(--text)', fontWeight: 600, fontSize: 13,
        opacity: disabled ? 0.45 : 1, cursor: disabled ? 'default' : 'pointer', ...style,
      }}
    >
      {children}
    </button>
  );
}

export function Notice({ tone, children }: { tone: 'ok' | 'bad' | 'warn' | 'acc'; children: React.ReactNode }) {
  const [color, bg] = TONES[tone];
  return <div style={{ padding: '10px 12px', borderRadius: 8, background: bg, color, fontSize: 13, marginBottom: 12, lineHeight: 1.5 }}>{children}</div>;
}

export function ProgressBar({ percent }: { percent: number }) {
  return (
    <div style={{ height: 10, background: '#eef0f3', borderRadius: 5, overflow: 'hidden' }}>
      <div style={{ width: percent + '%', height: '100%', background: 'var(--acc)', transition: 'width .4s' }} />
    </div>
  );
}

export const MODE_LABEL: Record<GeneratorStatus['mode'], [Tone, string]> = {
  paused: ['warn', 'Paused'],
  catching_up: ['acc', 'Catching up'],
  running: ['ok', 'Running'],
  seeding: ['acc', 'Seeding history'],
  resetting: ['acc', 'Resetting'],
};

export type Route = 'browse' | 'generator' | 'seed' | 'users' | 'database';

const NAV: [Route, string][] = [
  ['browse', 'Browse data'],
  ['generator', 'Generator'],
  ['seed', 'Seed & reset'],
  ['users', 'Users'],
  ['database', 'Database'],
];

export function Shell({ route, onNavigate, email, gen, onSignOut, desktop, database, children }: {
  route: Route;
  onNavigate: (r: Route) => void;
  email: string | null;
  gen: GeneratorStatus | null;
  onSignOut: () => void;
  desktop: boolean;
  database: string | null;
  children: React.ReactNode;
}) {
  const [tone, label] = gen ? MODE_LABEL[gen.mode] : (['mute', '…'] as [Tone, string]);
  return (
    <div style={{ display: 'flex', minHeight: '100vh' }}>
      <aside style={{ width: 216, flexShrink: 0, background: '#0f172a', color: '#cbd5e1', padding: '18px 12px' }}>
        <div style={{ color: '#fff', fontWeight: 700, fontSize: 15, padding: '2px 10px' }}>Sim Business</div>
        <div style={{ fontSize: 12, color: '#94a3b8', padding: '2px 10px 18px' }}>Sample company · 5 locations</div>
        {NAV.filter(([key]) => desktop || key !== 'database').map(([key, text]) => (
          <div
            key={key}
            onClick={() => onNavigate(key)}
            style={{
              padding: '8px 10px', borderRadius: 6, marginBottom: 2, cursor: 'pointer',
              background: key === route ? '#1e293b' : 'transparent', color: key === route ? '#fff' : '#cbd5e1',
              fontWeight: key === route ? 600 : 400,
            }}
          >
            {text}
          </div>
        ))}
      </aside>
      <div style={{ flex: 1, minWidth: 0 }}>
        <header style={{ height: 56, background: 'var(--panel)', borderBottom: '1px solid var(--line)', display: 'flex', alignItems: 'center', justifyContent: 'space-between', padding: '0 24px' }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <Chip tone={tone}>{gen?.mode === 'running' ? `Generator running · ${gen.rate}/min` : `Generator: ${label}`}</Chip>
            <span style={{ color: 'var(--mute)', fontSize: 13 }}>{gen ? fmtTime(gen.now) : ''}</span>
          </div>
          {desktop ? (
            <div style={{ display: 'flex', alignItems: 'center', gap: 10, color: 'var(--mute)', fontSize: 13 }}>
              <span>Database: <b style={{ color: 'var(--text)', fontWeight: 600 }}>{database}</b></span>
              <span style={{ color: 'var(--acc)', cursor: 'pointer' }} onClick={() => onNavigate('database')}>Change</span>
            </div>
          ) : (
            <div style={{ display: 'flex', alignItems: 'center', gap: 10, color: 'var(--mute)', fontSize: 13 }}>
              <span>{email}</span>
              <Chip tone="acc">Admin</Chip>
              <span style={{ color: 'var(--acc)', cursor: 'pointer' }} onClick={onSignOut}>Sign out</span>
            </div>
          )}
        </header>
        <main style={{ padding: 24 }}>{children}</main>
      </div>
    </div>
  );
}

export function Field({ label, hint, children }: { label: string; hint?: React.ReactNode; children: React.ReactNode }) {
  return (
    <label style={{ display: 'block', fontWeight: 600, fontSize: 13, marginTop: 14 }}>
      {label}
      <div style={{ marginTop: 6, fontWeight: 400 }}>{children}</div>
      {hint && <div style={{ fontWeight: 400, color: 'var(--mute)', fontSize: 12, marginTop: 4 }}>{hint}</div>}
    </label>
  );
}
