import { useCallback, useEffect, useState } from 'react';
import { api } from '../api';
import type { Profile, ProfileList, ProfileSettings, Summary } from '../api';
import { Button, Card, Chip, Field, Notice } from '../ui';

export const COSTING_HELP: Record<string, string> = {
  'Moving average': 'Each location keeps one average cost per product. Every receipt re-averages it, and shipments go out at the current average. Systems that call their costing “layered” usually work this way.',
  FIFO: 'First in, first out: a shipment uses the oldest receipt lines first. Each shipped line records which receipt lines it drew from.',
  LIFO: 'Last in, first out: a shipment uses the newest receipt lines first. Each shipped line records which receipt lines it drew from.',
};

interface EditForm {
  id: number | null;
  name: string;
  companyName: string;
  costingMethod: string;
  timeZone: string;
  customerCap: string;
  vendorCap: string;
  defaultRate: string;
  staff: Record<string, string>;
  advanced: string;
  locked: boolean;
}

function toForm(p: Profile | null, defaults: ProfileSettings, jobs: string[]): EditForm {
  const s = p?.settings ?? defaults;
  return {
    id: p?.id ?? null,
    name: p?.name ?? '',
    companyName: p?.companyName ?? '',
    costingMethod: p?.costingMethod ?? 'Moving average',
    timeZone: s.TimeZone,
    customerCap: String(s.CustomerCap),
    vendorCap: String(s.VendorCap),
    defaultRate: String(s.DefaultRate),
    staff: Object.fromEntries(jobs.map((j) => [j, String(s.StaffCounts?.[j] ?? 0)])),
    advanced: JSON.stringify(s, null, 2),
    locked: p?.inUse === true,
  };
}

/**
 * The business profile card on the Seed screen. Before seeding, pick a profile (or create one);
 * once there's data, it shows the profile the data was seeded with.
 */
export default function ProfileCard({ summary, jobs, seeding, selectedId, onSelect }: {
  summary: Summary | null;
  jobs: string[];
  seeding: boolean;
  selectedId: number | null;
  onSelect: (p: Profile | null) => void;
}) {
  const [list, setList] = useState<ProfileList | null>(null);
  const [form, setForm] = useState<EditForm | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  const active = summary?.profile ?? null;
  const load = useCallback(() => api<ProfileList>('/profiles').then((l) => { setList(l); return l; }), []);

  useEffect(() => {
    load().catch((e) => setError(e.message));
  }, [load, active?.id]);

  // Keep the selection valid: the profile in use, the previous pick, or the only one there is.
  useEffect(() => {
    if (!list) return;
    const pick = list.profiles.find((p) => p.id === (active?.id ?? selectedId))
      ?? (list.profiles.length === 1 ? list.profiles[0] : null);
    if ((pick?.id ?? null) !== selectedId || pick) onSelect(pick);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [list, active?.id]);

  if (!list) return <Card title="Business profile">{error && <Notice tone="bad">{error}</Notice>}</Card>;
  const selected = list.profiles.find((p) => p.id === selectedId) ?? null;

  const save = async () => {
    if (!form) return;
    setBusy(true);
    setError('');
    try {
      let settings: ProfileSettings;
      try {
        settings = JSON.parse(form.advanced) as ProfileSettings;
      } catch {
        throw new Error('The advanced settings aren’t valid JSON.');
      }
      const num = (v: string, label: string) => {
        const n = Number(v);
        if (v.trim() === '' || !Number.isInteger(n)) throw new Error(`Enter a whole number for ${label}.`);
        return n;
      };
      settings = {
        ...settings,
        TimeZone: form.timeZone.trim(),
        CustomerCap: num(form.customerCap, 'the customer limit'),
        VendorCap: num(form.vendorCap, 'the vendor limit'),
        DefaultRate: num(form.defaultRate, 'the default rate'),
        StaffCounts: Object.fromEntries(Object.entries(form.staff).map(([j, v]) => [j, num(v, j + ' users')])),
      };
      const body = { name: form.name, companyName: form.companyName, costingMethod: form.costingMethod, settings };
      const saved = form.id == null
        ? await api<Profile>('/profiles', { method: 'POST', body })
        : await api<Profile>(`/profiles/${form.id}`, { method: 'PUT', body });
      const l = await load();
      onSelect(l.profiles.find((p) => p.id === saved.id) ?? null);
      setForm(null);
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    if (!selected || !window.confirm(`Delete the profile “${selected.name}”?`)) return;
    setBusy(true);
    setError('');
    try {
      await api(`/profiles/${selected.id}`, { method: 'DELETE' });
      onSelect(null);
      await load();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  if (form) {
    const set = (k: keyof EditForm) => (v: string) => setForm({ ...form, [k]: v });
    const row = { display: 'flex', gap: 12 } as const;
    return (
      <Card title={form.id == null ? 'New business profile' : `Edit profile: ${form.name}`}>
        {form.locked && <Notice tone="warn">The current data was seeded with this profile, so its costing method and time zone are locked until you reset. Other changes apply the next time the generator starts.</Notice>}
        <div style={row}>
          <div style={{ flex: 1 }}><Field label="Profile name" hint="How you’ll find it in the list, e.g. “Electronics, FIFO”."><input value={form.name} onChange={(e) => set('name')(e.target.value)} style={{ width: '100%' }} autoFocus /></Field></div>
          <div style={{ flex: 1 }}><Field label="Company name" hint="Stored with the data (public.company), so MCP users can see it."><input value={form.companyName} onChange={(e) => set('companyName')(e.target.value)} style={{ width: '100%' }} /></Field></div>
        </div>
        <Field label="Stock costing method" hint="Decides the cost each shipped line item gets. It can’t change while data seeded with this profile exists.">
          <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
            {list.costingMethods.map((m) => (
              <label key={m} style={{ display: 'flex', gap: 10, alignItems: 'flex-start', cursor: form.locked ? 'default' : 'pointer' }}>
                <input type="radio" name="costing" checked={form.costingMethod === m} disabled={form.locked} onChange={() => set('costingMethod')(m)} style={{ marginTop: 3 }} />
                <span><b style={{ fontSize: 13 }}>{m}</b><div style={{ fontSize: 12, color: 'var(--mute)' }}>{COSTING_HELP[m]}</div></span>
              </label>
            ))}
          </div>
        </Field>
        <div style={row}>
          <div style={{ flex: 2 }}><Field label="Time zone" hint="Business hours and holidays follow it, e.g. America/Chicago."><input value={form.timeZone} disabled={form.locked} onChange={(e) => set('timeZone')(e.target.value)} style={{ width: '100%' }} /></Field></div>
          <div style={{ flex: 1 }}><Field label="Customer limit"><input value={form.customerCap} onChange={(e) => set('customerCap')(e.target.value)} style={{ width: '100%' }} /></Field></div>
          <div style={{ flex: 1 }}><Field label="Vendor limit"><input value={form.vendorCap} onChange={(e) => set('vendorCap')(e.target.value)} style={{ width: '100%' }} /></Field></div>
          <div style={{ flex: 1 }}><Field label="Default rate"><input value={form.defaultRate} onChange={(e) => set('defaultRate')(e.target.value)} style={{ width: '100%' }} /></Field></div>
        </div>
        <Field label="Staff per job" hint="Pre-filled on the seed form.">
          <div style={{ display: 'flex', gap: 10 }}>
            {jobs.map((j) => (
              <label key={j} style={{ flex: 1, fontSize: 12, color: 'var(--mute)' }}>
                {j}
                <input value={form.staff[j] ?? ''} onChange={(e) => setForm({ ...form, staff: { ...form.staff, [j]: e.target.value } })} style={{ width: '100%', marginTop: 4 }} />
              </label>
            ))}
          </div>
        </Field>
        <details style={{ marginTop: 12 }}>
          <summary style={{ cursor: 'pointer', fontSize: 13, fontWeight: 600 }}>Advanced generator settings (JSON)</summary>
          <div style={{ fontSize: 12, color: 'var(--mute)', margin: '6px 0' }}>
            Schedules, odds, habits, holidays, price changes and terms: the same fields as generator-settings.json. The fields above override these.
          </div>
          <textarea value={form.advanced} onChange={(e) => set('advanced')(e.target.value)} spellCheck={false}
            style={{ width: '100%', height: 260, fontFamily: 'Consolas, monospace', fontSize: 12 }} />
        </details>
        {error && <div style={{ marginTop: 12 }}><Notice tone="bad">{error}</Notice></div>}
        <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 14 }}>
          <Button onClick={() => { setForm(null); setError(''); }} disabled={busy}>Cancel</Button>
          <Button kind="primary" onClick={save} disabled={busy}>{busy ? 'Saving…' : 'Save profile'}</Button>
        </div>
      </Card>
    );
  }

  const shown = active ? list.profiles.find((p) => p.id === active.id) ?? null : selected;
  return (
    <Card
      title="Business profile"
      right={
        <div style={{ display: 'flex', gap: 8 }}>
          {!active && <Button disabled={seeding || busy} onClick={() => setForm(toForm(null, list.defaults, jobs))}>New profile</Button>}
          {shown && <Button disabled={seeding || busy} onClick={() => setForm(toForm(shown, list.defaults, jobs))}>Edit</Button>}
          {!active && selected && <Button kind="danger" disabled={seeding || busy} onClick={remove}>Delete</Button>}
        </div>
      }
    >
      {active ? (
        <div style={{ fontSize: 13, color: 'var(--mute)', marginBottom: 10 }}>The current data was seeded with this profile. Reset to seed with a different one.</div>
      ) : (
        <Field label="Seed with" hint="Pick the business this history is for, or create a new profile.">
          <select value={selectedId ?? ''} disabled={seeding} onChange={(e) => onSelect(list.profiles.find((p) => p.id === Number(e.target.value)) ?? null)} style={{ width: '100%' }}>
            <option value="" disabled>Choose a profile…</option>
            {list.profiles.map((p) => <option key={p.id} value={p.id}>{p.name} — {p.companyName} ({p.costingMethod})</option>)}
          </select>
        </Field>
      )}
      {shown && (
        <div style={{ display: 'flex', gap: 28, fontSize: 13, flexWrap: 'wrap', marginTop: 8 }}>
          {[
            ['Company', shown.companyName],
            ['Costing', <Chip key="c" tone="acc">{shown.costingMethod}</Chip>],
            ['Time zone', shown.settings.TimeZone],
            ['Customers / vendors', `up to ${shown.settings.CustomerCap} / ${shown.settings.VendorCap}`],
          ].map(([k, v]) => (
            <div key={String(k)}>
              <div style={{ color: 'var(--mute)' }}>{k}</div>
              <div style={{ fontWeight: 600, marginTop: 2 }}>{v}</div>
            </div>
          ))}
        </div>
      )}
      {shown && <div style={{ fontSize: 12, color: 'var(--mute)', marginTop: 10 }}>{COSTING_HELP[shown.costingMethod]}</div>}
      {error && <div style={{ marginTop: 12 }}><Notice tone="bad">{error}</Notice></div>}
    </Card>
  );
}
