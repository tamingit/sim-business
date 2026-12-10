import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import { api } from '../api';
import type { ConnectionInfo, ConnectionTest } from '../api';
import { Button, Card, Field, Notice } from '../ui';

const SSL_MODES = ['Disable', 'Prefer', 'Require', 'VerifyCA', 'VerifyFull'];

const CLOSE_OPTIONS: [ConnectionInfo['closeBehavior'], string, string][] = [
  ['ask', 'Ask each time', 'Choose between the tray and quitting when you close the window.'],
  ['tray', 'Keep running in the system tray', 'The window hides; the generator keeps going. Quit from the tray icon.'],
  ['stop', 'Stop the generator and quit', 'Next time you start it, it catches up the gap at full speed.'],
];

/** Explains where the tables go; a custom schema s also uses s_app for the app's own tables. */
function schemaHint(schema: string) {
  const s = schema.trim();
  if (s === '' || s === 'public') return 'Sample data goes in public, app internals in app.';
  return `Sample data goes in ${s}, app internals in ${s}_app. To start over: drop schema ${s}, ${s}_app cascade.`;
}

interface Form {
  host: string;
  port: string;
  database: string;
  schema: string;
  username: string;
  password: string;
  sslMode: string;
  mcpRole: string;
  mcpPassword: string;
}

/** Desktop app: pick the PostgreSQL database. Used on first run and from the Database screen. */
export default function Database({ firstRun, onConnected }: { firstRun?: boolean; onConnected: () => void }) {
  const [info, setInfo] = useState<ConnectionInfo | null>(null);
  const [form, setForm] = useState<Form | null>(null);
  const [test, setTest] = useState<ConnectionTest | null>(null);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [busy, setBusy] = useState<'' | 'test' | 'save'>('');

  const load = () =>
    api<ConnectionInfo>('/connection').then((c) => {
      setInfo(c);
      setForm((f) => f ?? {
        host: c.host, port: String(c.port), database: c.database, schema: c.schema, username: c.username, password: '',
        sslMode: c.sslMode, mcpRole: c.mcpRole, mcpPassword: '',
      });
    }).catch((e) => setError(e.message));

  useEffect(() => { load(); }, []);

  if (!info || !form) return null;
  const set = (k: keyof Form) => (v: string) => { setForm({ ...form, [k]: v }); setTest(null); setSuccess(''); };
  const body = () => ({ ...form, port: Number(form.port) || 0 });

  const runTest = async () => {
    setBusy('test');
    setError('');
    setSuccess('');
    try {
      setTest(await api<ConnectionTest>('/connection/test', { method: 'POST', body: body() }));
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy('');
    }
  };

  const save = async (e: FormEvent) => {
    e.preventDefault();
    setBusy('save');
    setError('');
    setSuccess('');
    try {
      const r = await api<{ display: string; warning: string | null }>('/connection', { method: 'PUT', body: body() });
      setSuccess(`Connected to ${r.display}.` + (r.warning ? ' ' + r.warning : ''));
      setForm({ ...form, password: '', mcpPassword: '' });
      await load();
      onConnected();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy('');
    }
  };

  const setClose = async (value: ConnectionInfo['closeBehavior']) => {
    try {
      await api('/desktop/close-behavior', { method: 'PUT', body: { value } });
      setInfo({ ...info, closeBehavior: value });
    } catch (e) {
      setError((e as Error).message);
    }
  };

  const row = { display: 'flex', gap: 12 } as const;
  const content = (
    <form onSubmit={save}>
      <div style={row}>
        <div style={{ flex: 3 }}><Field label="Host"><input value={form.host} onChange={(e) => set('host')(e.target.value)} style={{ width: '100%' }} autoFocus={firstRun} /></Field></div>
        <div style={{ flex: 1 }}><Field label="Port"><input value={form.port} onChange={(e) => set('port')(e.target.value)} style={{ width: '100%' }} /></Field></div>
      </div>
      <div style={row}>
        <div style={{ flex: 1 }}>
          <Field label="Database" hint="Use an empty database, or one this app already set up.">
            <input value={form.database} onChange={(e) => set('database')(e.target.value)} style={{ width: '100%' }} />
          </Field>
        </div>
        <div style={{ flex: 1 }}>
          <Field label="Schema" hint={schemaHint(form.schema)}>
            <input value={form.schema} onChange={(e) => set('schema')(e.target.value)} placeholder="public" style={{ width: '100%' }} />
          </Field>
        </div>
      </div>
      <div style={row}>
        <div style={{ flex: 1 }}><Field label="User name"><input value={form.username} onChange={(e) => set('username')(e.target.value)} style={{ width: '100%' }} /></Field></div>
        <div style={{ flex: 1 }}>
          <Field label="Password">
            <input type="password" value={form.password} onChange={(e) => set('password')(e.target.value)} placeholder={info.hasPassword ? 'Saved — leave blank to keep' : ''} style={{ width: '100%' }} />
          </Field>
        </div>
      </div>
      <Field label="SSL mode">
        <select value={form.sslMode} onChange={(e) => set('sslMode')(e.target.value)} style={{ width: '100%' }}>
          {SSL_MODES.map((m) => <option key={m} value={m}>{m}</option>)}
        </select>
      </Field>
      <div style={{ marginTop: 18, paddingTop: 14, borderTop: '1px solid var(--line)', fontWeight: 600, fontSize: 13 }}>Read-only login for MCP servers (optional)</div>
      <div style={row}>
        <div style={{ flex: 1 }}><Field label="Login name"><input value={form.mcpRole} onChange={(e) => set('mcpRole')(e.target.value)} style={{ width: '100%' }} /></Field></div>
        <div style={{ flex: 1 }}>
          <Field label="Login password" hint="If set, the app creates or updates this login (needs a user that can create roles).">
            <input type="password" value={form.mcpPassword} onChange={(e) => set('mcpPassword')(e.target.value)} placeholder={info.hasMcpPassword ? 'Saved — leave blank to keep' : ''} style={{ width: '100%' }} />
          </Field>
        </div>
      </div>

      <div style={{ marginTop: 18 }}>
        {error && <Notice tone="bad">{error}</Notice>}
        {success && <Notice tone="ok">{success}</Notice>}
        {test && (test.ok ? (
          <Notice tone="ok">
            Connected to PostgreSQL {test.serverVersion} as <b>{test.user}</b>.<br />
            {test.hasAppSchema ? 'This schema already has Sim Business tables; they’ll be reused.' : 'The app will create its tables in this schema.'}
            {!test.hasAppSchema && !test.canCreateSchema && <><br /><b>This user can’t create tables here.</b> Use the database owner.</>}
            <br />{test.canCreateRoles ? 'This user can create the MCP login.' : 'This user can’t create logins; a superuser would need to run docs/mcp-reader.sql.'}
          </Notice>
        ) : <Notice tone="bad">Couldn’t connect: {test.error}</Notice>)}
      </div>
      <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 6 }}>
        <Button onClick={runTest} disabled={busy !== ''}>{busy === 'test' ? 'Testing…' : 'Test connection'}</Button>
        <Button kind="primary" type="submit" disabled={busy !== ''}>{busy === 'save' ? 'Connecting…' : 'Save and connect'}</Button>
      </div>
    </form>
  );

  if (firstRun) {
    return (
      <div style={{ minHeight: '100vh', display: 'flex', alignItems: 'center', justifyContent: 'center', padding: 24 }}>
        <div style={{ width: 560, background: '#fff', border: '1px solid var(--line)', borderRadius: 12, padding: 28, boxShadow: '0 1px 3px rgba(16,24,40,.06)' }}>
          <div style={{ fontWeight: 700, fontSize: 12, color: 'var(--mute)', textTransform: 'uppercase', letterSpacing: 0.5 }}>Sim Business</div>
          <h2 style={{ margin: '6px 0 4px', fontSize: 20 }}>Connect to PostgreSQL</h2>
          <div style={{ color: 'var(--mute)', lineHeight: 1.5 }}>
            Pick the PostgreSQL database this app uses. Passwords are saved encrypted for your Windows account.
          </div>
          {info.error && <div style={{ marginTop: 12 }}><Notice tone="bad">The saved connection didn’t work: {info.error}</Notice></div>}
          {content}
        </div>
      </div>
    );
  }

  return (
    <div style={{ display: 'flex', gap: 16, alignItems: 'flex-start' }}>
      <Card title="PostgreSQL database" style={{ flex: 1, maxWidth: 640 }}>
        <div style={{ color: 'var(--mute)', fontSize: 13 }}>
          {info.connected ? <>Connected to <b style={{ color: 'var(--text)' }}>{info.display}</b>. Saving a different database stops the generator first.</> : 'Not connected.'}
        </div>
        {info.warning && <div style={{ marginTop: 10 }}><Notice tone="warn">{info.warning}</Notice></div>}
        {content}
      </Card>
      <Card title="Closing the window" style={{ width: 360, flexShrink: 0 }}>
        <div style={{ color: 'var(--mute)', fontSize: 13, marginBottom: 10 }}>When I close the window while the generator is running:</div>
        {CLOSE_OPTIONS.map(([value, label, hint]) => (
          <label key={value} style={{ display: 'flex', gap: 10, alignItems: 'flex-start', padding: '8px 0', cursor: 'pointer' }}>
            <input type="radio" name="close" checked={info.closeBehavior === value} onChange={() => setClose(value)} style={{ marginTop: 3 }} />
            <span>
              <div style={{ fontSize: 13, fontWeight: 600 }}>{label}</div>
              <div style={{ fontSize: 12, color: 'var(--mute)' }}>{hint}</div>
            </span>
          </label>
        ))}
        <div style={{ fontSize: 11, color: 'var(--mute)', marginTop: 12, wordBreak: 'break-all' }}>Settings file: {info.settingsFile}</div>
      </Card>
    </div>
  );
}
