import { useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import { api } from '../api';
import { Button, Notice } from '../ui';

function Centered({ children }: { children: ReactNode }) {
  return (
    <div style={{ minHeight: '100vh', display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
      <div style={{ width: 420, background: '#fff', border: '1px solid var(--line)', borderRadius: 12, padding: 28, boxShadow: '0 1px 3px rgba(16,24,40,.06)' }}>
        {children}
      </div>
    </div>
  );
}

const fieldStyle = { width: '100%', marginTop: 6 };
const labelStyle = { display: 'block', fontWeight: 600, fontSize: 13, marginTop: 14 } as const;

export function SignIn({ onDone }: { onDone: () => void }) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError('');
    try {
      await api('/login', { method: 'POST', body: { email, password } });
      onDone();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Centered>
      <form onSubmit={submit}>
        <div style={{ fontWeight: 700, fontSize: 18 }}>Sim Business</div>
        <div style={{ color: 'var(--mute)', marginTop: 4, marginBottom: 10 }}>Sign in with the admin account.</div>
        <label style={labelStyle}>Email<input style={fieldStyle} type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoFocus /></label>
        <label style={labelStyle}>Password<input style={fieldStyle} type="password" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
        <div style={{ marginTop: 16 }}>{error && <Notice tone="bad">{error}</Notice>}</div>
        <Button kind="primary" type="submit" disabled={busy} style={{ width: '100%', padding: '10px 14px', fontSize: 14 }}>Sign in</Button>
        <div style={{ marginTop: 16, color: 'var(--mute)', fontSize: 12, lineHeight: 1.5 }}>
          Only admins sign in here. Staff users are sample data: MCP servers log in as them through the database.
        </div>
      </form>
    </Centered>
  );
}

export function Setup({ onDone }: { onDone: () => void }) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (password !== confirm) {
      setError('The passwords don’t match.');
      return;
    }
    setBusy(true);
    setError('');
    try {
      await api('/setup', { method: 'POST', body: { email, password } });
      window.location.hash = '#/seed';
      onDone();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Centered>
      <form onSubmit={submit}>
        <div style={{ fontWeight: 700, fontSize: 12, color: 'var(--mute)', textTransform: 'uppercase', letterSpacing: 0.5 }}>Sim Business · first-time setup</div>
        <h2 style={{ margin: '6px 0 4px', fontSize: 20 }}>Create the admin account</h2>
        <div style={{ color: 'var(--mute)', lineHeight: 1.5 }}>
          This is the only account that signs in to the web app. The company’s staff (Sales, Warehouse, Billing, Payables and
          Executive users) are generated when you seed history, and MCP servers log in as them.
        </div>
        <label style={labelStyle}>Email<input style={fieldStyle} type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoFocus /></label>
        <label style={labelStyle}>Password<input style={fieldStyle} type="password" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
        <label style={labelStyle}>Confirm password<input style={fieldStyle} type="password" value={confirm} onChange={(e) => setConfirm(e.target.value)} /></label>
        <div style={{ marginTop: 16 }}>{error && <Notice tone="bad">{error}</Notice>}</div>
        <Button kind="primary" type="submit" disabled={busy} style={{ width: '100%', padding: '10px 14px', fontSize: 14 }}>Create admin account</Button>
      </form>
    </Centered>
  );
}
