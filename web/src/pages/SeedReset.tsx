import { useCallback, useEffect, useState } from 'react';
import { api, fmtN, fmtTime } from '../api';
import type { GeneratorStatus, Meta, Profile, Summary } from '../api';
import { Button, Card, Field, Notice, ProgressBar } from '../ui';
import ProfileCard from './Profiles';

// Rough yearly volume per unit of rate with the default schedules (measured: about 61,000 documents per year at 1/min).
const PER_RATE_PER_YEAR = 61_000;

export default function SeedReset({ gen, onChange }: { gen: GeneratorStatus | null; onChange: (g: GeneratorStatus) => void }) {
  const [summary, setSummary] = useState<Summary | null>(null);
  const [meta, setMeta] = useState<Meta | null>(null);
  const [years, setYears] = useState('3');
  const [staff, setStaff] = useState<Record<string, string>>({});
  const [seedValue, setSeedValue] = useState('');
  const [endDate, setEndDate] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [profile, setProfile] = useState<Profile | null>(null);

  // Picking a profile fills in its staff counts.
  const selectProfile = useCallback((p: Profile | null) => {
    setProfile((before) => {
      if (p && p.id !== before?.id) setStaff(Object.fromEntries(Object.entries(p.settings.StaffCounts).map(([j, n]) => [j, String(n)])));
      return p;
    });
  }, []);

  const loadSummary = useCallback(() => {
    api<Summary>('/summary').then(setSummary).catch((e) => setError(e.message));
  }, []);

  useEffect(() => {
    loadSummary();
    api<Meta>('/meta').then((m) => {
      setMeta(m);
      setStaff((s) => (Object.keys(s).length > 0 ? s : Object.fromEntries(m.jobs.map((j) => [j, String(m.defaultStaff[j] ?? 0)]))));
    }).catch((e) => setError(e.message));
  }, [loadSummary]);

  // Refresh the summary when a seed or reset finishes.
  const mode = gen?.mode;
  useEffect(() => {
    if (mode === 'paused') loadSummary();
  }, [mode, loadSummary]);

  const seeding = gen?.mode === 'seeding';
  const hasData = (summary?.staff ?? 0) > 0 || (summary?.transactions ?? 0) > 0;
  const y = Number(years);
  const validYears = years.trim() !== '' && Number.isInteger(y) && y >= 1 && y <= 20;
  const staffTotal = Object.values(staff).reduce((s, v) => s + (Number(v) || 0), 0);
  const estimate = validYears && summary ? y * PER_RATE_PER_YEAR * summary.rate : 0;

  const seed = async () => {
    setBusy(true);
    setError('');
    try {
      const counts = Object.fromEntries(Object.entries(staff).map(([k, v]) => [k, Number(v)]));
      onChange(await api<GeneratorStatus>('/seed', {
        method: 'POST',
        body: { years: y, endDate: endDate || null, seedValue: seedValue || null, staff: counts, profileId: profile?.id ?? null },
      }));
      loadSummary();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const reset = async () => {
    setBusy(true);
    setError('');
    try {
      onChange(await api<GeneratorStatus>('/reset', { method: 'POST', body: { confirm } }));
      setConfirm('');
      loadSummary();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const li = { margin: '4px 0', fontSize: 13 };

  return (
    <div>
      <Card title="Current data" right={<Button onClick={loadSummary}>Refresh</Button>}>
        {summary && (hasData ? (
          <div style={{ display: 'flex', gap: 32, fontSize: 13, flexWrap: 'wrap' }}>
            {[
              ['Company', summary.profile ? `${summary.profile.companyName} · ${summary.profile.costingMethod}` : '—'],
              ['Transactions', fmtN(summary.transactions)],
              ['History', `${fmtTime(summary.historyFrom).split(' ').slice(0, 3).join(' ')} → ${fmtTime(summary.simClock).split(' ').slice(0, 3).join(' ')}`],
              ['Staff', `${summary.staff} users`],
              ['Customers', fmtN(summary.customers)],
              ['Vendors', fmtN(summary.vendors)],
              ['Seed value', summary.seedValue ?? '—'],
            ].map(([k, v]) => (
              <div key={k}>
                <div style={{ color: 'var(--mute)' }}>{k}</div>
                <div style={{ fontWeight: 600, fontSize: 16, marginTop: 2 }}>{v}</div>
              </div>
            ))}
          </div>
        ) : (
          <div style={{ color: 'var(--mute)', fontSize: 13 }}>No generated data. The database holds the 5 locations, the 50 products at their original list prices, and the admin account.</div>
        ))}
      </Card>
      {error && <Notice tone="bad">{error}</Notice>}
      {gen?.message && !seeding && <Notice tone="ok">{gen.message}</Notice>}
      {meta && <ProfileCard summary={summary} jobs={meta.jobs} seeding={seeding} selectedId={profile?.id ?? null} onSelect={selectProfile} />}
      <div style={{ display: 'flex', gap: 16, alignItems: 'flex-start' }}>
        <Card title="Seed history" style={{ flex: 1 }}>
          <div style={{ color: 'var(--mute)', fontSize: 13, lineHeight: 1.5 }}>
            Creates the company’s staff, then runs the generator on a simulated clock from Y years ago up to the end date,
            ticking at the current rate as fast as the machine allows, one hour at a time. It uses the same schedules,
            holidays, odds and habits as live generation.
          </div>
          <Field label="Years of history (Y)"><input value={years} onChange={(e) => setYears(e.target.value)} disabled={seeding} style={{ width: '100%' }} /></Field>
          <Field
            label="Generated staff"
            hint={`${staffTotal} users with random names and passwords. Sales and Warehouse users are spread across the 5 locations (at least one each per location); each job sets its users’ access.`}
          >
            <div style={{ display: 'flex', gap: 10 }}>
              {meta?.jobs.map((j) => (
                <label key={j} style={{ flex: 1, fontSize: 12, color: 'var(--mute)' }}>
                  {j}
                  <input value={staff[j] ?? ''} disabled={seeding} onChange={(e) => setStaff((s) => ({ ...s, [j]: e.target.value }))} style={{ width: '100%', marginTop: 4 }} />
                </label>
              ))}
            </div>
          </Field>
          <Field label="Rate"><div style={{ color: 'var(--mute)' }}>{summary?.rate ?? '—'} per minute (peak) · change it on the Generator screen</div></Field>
          <Field label="Seed value (optional)" hint="The same seed value, end date and settings always produce the same database, staff included.">
            <input value={seedValue} onChange={(e) => setSeedValue(e.target.value)} placeholder="Blank = random" disabled={seeding} style={{ width: '100%' }} />
          </Field>
          <Field label="End date (optional)" hint="Blank = now.">
            <input type="date" value={endDate} onChange={(e) => setEndDate(e.target.value)} disabled={seeding} style={{ width: '100%' }} />
          </Field>
          <div style={{ marginTop: 16, padding: '10px 12px', background: '#f9fafb', border: '1px solid var(--line)', borderRadius: 8, fontSize: 13 }}>
            {validYears
              ? <>Estimate: <b>about {(estimate / 1e6).toFixed(1)} million transactions</b> at the current rate with the default schedules. Large histories take a while to write.</>
              : <span style={{ color: 'var(--bad)' }}>Enter a whole number of years from 1 to 20.</span>}
          </div>
          {hasData && !seeding && <div style={{ marginTop: 12 }}><Notice tone="warn">Seeding needs an empty database. Reset first.</Notice></div>}
          {!hasData && !profile && !seeding && <div style={{ marginTop: 12 }}><Notice tone="warn">Pick or create a business profile above first.</Notice></div>}
          {seeding && gen?.progress && (
            <div style={{ marginTop: 14 }}>
              <ProgressBar percent={gen.progress.percent} />
              <div style={{ marginTop: 6, fontSize: 13 }}>Simulated clock: <b>{fmtTime(gen.progress.at)}</b> · {gen.progress.percent}% · the generator is paused while seeding</div>
            </div>
          )}
          <div style={{ display: 'flex', justifyContent: 'flex-end', marginTop: 16 }}>
            <Button kind="primary" disabled={hasData || seeding || busy || !validYears || !profile} onClick={seed}>{seeding ? 'Seeding…' : 'Seed history'}</Button>
          </div>
        </Card>
        <Card title="Reset" style={{ width: 380, flexShrink: 0 }}>
          <div style={{ fontSize: 13, fontWeight: 600 }}>Removes</div>
          <ul style={{ paddingLeft: 18, margin: '4px 0 10px' }}>
            {['All generated transactions and their costs', 'Generated staff users, customers and vendors', 'Price history (list prices go back to the originals)', 'The change log', 'Which business profile the data uses'].map((x) => <li key={x} style={li}>{x}</li>)}
          </ul>
          <div style={{ fontSize: 13, fontWeight: 600 }}>Keeps</div>
          <ul style={{ paddingLeft: 18, margin: '4px 0 12px' }}>
            {['The 5 locations and 50 products', 'Admin accounts', 'Business profiles', 'The generator rate'].map((x) => <li key={x} style={li}>{x}</li>)}
          </ul>
          <Field label="Type RESET to confirm">
            <input value={confirm} onChange={(e) => setConfirm(e.target.value)} placeholder="RESET" disabled={seeding || !hasData} style={{ width: '100%' }} />
          </Field>
          <div style={{ display: 'flex', justifyContent: 'flex-end', marginTop: 14 }}>
            <Button kind="danger" disabled={confirm !== 'RESET' || seeding || !hasData || busy} onClick={reset}>Reset data</Button>
          </div>
        </Card>
      </div>
    </div>
  );
}
