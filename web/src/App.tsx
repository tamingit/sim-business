import { useCallback, useEffect, useState } from 'react';
import { api } from './api';
import type { GeneratorStatus, Status, Summary } from './api';
import { Shell } from './ui';
import type { Route } from './ui';
import { SignIn, Setup } from './pages/Auth';
import Browse from './pages/Browse';
import Generator from './pages/Generator';
import SeedReset from './pages/SeedReset';
import Users from './pages/Users';
import Database from './pages/Database';

const ROUTES: Route[] = ['browse', 'generator', 'seed', 'users', 'database'];

function readRoute(): Route {
  const r = window.location.hash.replace('#/', '') as Route;
  return ROUTES.includes(r) ? r : 'browse';
}

export default function App() {
  const [status, setStatus] = useState<Status | null>(null);
  const [route, setRoute] = useState<Route>(readRoute());
  const [gen, setGen] = useState<GeneratorStatus | null>(null);

  const loadStatus = useCallback(() => {
    api<Status>('/status').then(setStatus).catch(() =>
      setStatus({ mode: 'web', needsSetup: false, needsConnection: false, signedIn: false, email: null, database: null }));
  }, []);

  useEffect(() => {
    loadStatus();
    const onUnauthorized = () => setStatus((s) => (s ? { ...s, signedIn: false } : s));
    const onHash = () => setRoute(readRoute());
    window.addEventListener('tx-unauthorized', onUnauthorized);
    window.addEventListener('hashchange', onHash);
    return () => {
      window.removeEventListener('tx-unauthorized', onUnauthorized);
      window.removeEventListener('hashchange', onHash);
    };
  }, [loadStatus]);

  const signedIn = status?.signedIn === true;
  const connected = signedIn && status?.needsConnection === false;
  const refreshGen = useCallback(() => {
    api<GeneratorStatus>('/generator').then(setGen).catch(() => undefined);
  }, []);

  // Starting out with no data: open the Seed screen, where the business profile is picked or created.
  useEffect(() => {
    if (!connected || window.location.hash) return;
    api<Summary>('/summary').then((s) => {
      if (s.staff === 0 && s.transactions === 0 && !window.location.hash) {
        window.location.hash = '#/seed';
        setRoute('seed');
      }
    }).catch(() => undefined);
  }, [connected, status?.database]);

  useEffect(() => {
    if (!connected) return;
    refreshGen();
    const id = window.setInterval(refreshGen, 2000);
    return () => window.clearInterval(id);
  }, [connected, refreshGen]);

  if (!status) return null;
  const desktop = status.mode === 'desktop';
  if (desktop && !signedIn) return <OpenFromApp />;
  if (desktop && status.needsConnection) return <Database firstRun onConnected={loadStatus} />;
  if (status.needsSetup) return <Setup onDone={loadStatus} />;
  if (!signedIn) return <SignIn onDone={loadStatus} />;

  const navigate = (r: Route) => {
    window.location.hash = '#/' + r;
    setRoute(r);
  };
  const signOut = () => {
    api('/logout', { method: 'POST' }).finally(loadStatus);
  };

  return (
    <Shell route={route} onNavigate={navigate} email={status.email} gen={gen} onSignOut={signOut} desktop={desktop} database={status.database}>
      {route === 'browse' && <Browse />}
      {route === 'generator' && <Generator gen={gen} onChange={setGen} />}
      {route === 'seed' && <SeedReset gen={gen} onChange={setGen} />}
      {route === 'users' && <Users />}
      {route === 'database' && desktop && <Database onConnected={loadStatus} />}
    </Shell>
  );
}

function OpenFromApp() {
  return (
    <div style={{ minHeight: '100vh', display: 'flex', alignItems: 'center', justifyContent: 'center', color: 'var(--mute)' }}>
      Open Sim Business from its own window.
    </div>
  );
}
