export class ApiError extends Error {}

/** Calls the API. Errors come back as { error } and are thrown as ApiError. */
export async function api<T>(path: string, options: { method?: string; body?: unknown } = {}): Promise<T> {
  const res = await fetch('/api' + path, {
    method: options.method ?? 'GET',
    headers: options.body !== undefined ? { 'Content-Type': 'application/json' } : undefined,
    body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
    credentials: 'same-origin',
  });
  if (res.status === 401) {
    window.dispatchEvent(new Event('tx-unauthorized'));
    throw new ApiError('Please sign in again.');
  }
  const text = await res.text();
  const data = text ? JSON.parse(text) : null;
  if (!res.ok) throw new ApiError(data?.error ?? `Request failed (${res.status}).`);
  return data as T;
}

export interface Status {
  mode: 'web' | 'desktop';
  needsSetup: boolean;
  needsConnection: boolean;
  signedIn: boolean;
  email: string | null;
  database: string | null;
}

export interface ConnectionInfo {
  host: string;
  port: number;
  database: string;
  schema: string;
  username: string;
  sslMode: string;
  mcpRole: string;
  hasPassword: boolean;
  hasMcpPassword: boolean;
  saved: boolean;
  connected: boolean;
  display: string | null;
  error: string | null;
  warning: string | null;
  closeBehavior: 'ask' | 'tray' | 'stop';
  settingsFile: string;
}

export interface ConnectionTest {
  ok: boolean;
  error: string | null;
  serverVersion: string | null;
  user: string | null;
  canCreateRoles: boolean;
  hasAppSchema: boolean;
  canCreateSchema: boolean;
}

export interface FeedItem {
  at: string;
  action: string;
  record: string;
  location: string;
  amount: string;
}

export interface GeneratorStatus {
  mode: 'paused' | 'catching_up' | 'running' | 'seeding' | 'resetting';
  rate: number;
  now: string;
  simClock: string | null;
  progress: { from: string; to: string; at: string; percent: number } | null;
  message: string | null;
  error: string | null;
  counts: Record<string, number>;
  recent: FeedItem[];
}

export interface Summary {
  transactions: number;
  orders: number;
  receipts: number;
  invoices: number;
  customerPayments: number;
  supplierPayments: number;
  staff: number;
  customers: number;
  vendors: number;
  historyFrom: string | null;
  simClock: string | null;
  seedValue: string | null;
  rate: number;
  profile: { id: number; name: string; companyName: string; costingMethod: string } | null;
}

/** Generator settings as stored in a profile (the generator-settings.json fields). */
export type ProfileSettings = Record<string, unknown> & {
  TimeZone: string;
  DefaultRate: number;
  CustomerCap: number;
  VendorCap: number;
  StaffCounts: Record<string, number>;
};

export interface Profile {
  id: number;
  name: string;
  companyName: string;
  costingMethod: string;
  settings: ProfileSettings;
  inUse: boolean;
}

export interface ProfileList {
  activeId: number | null;
  costingMethods: string[];
  defaults: ProfileSettings;
  profiles: Profile[];
}

export interface TableInfo {
  name: string;
  area: string;
  rows: number;
  comment: string | null;
}

export interface TablePage {
  name: string;
  area: string;
  comment: string | null;
  totalRows: number;
  rowsEstimated: boolean;
  page: number;
  pageSize: number;
  columns: { name: string; type: string; comment: string | null }[];
  rows: (string | null)[][];
}

export interface Staff {
  id: number;
  name: string;
  email: string;
  job: string;
  password: string;
  locations: string[];
  dataTypes: string[];
}

export interface Meta {
  mode: 'web' | 'desktop';
  locations: { code: string; name: string }[];
  jobs: string[];
  dataTypes: string[];
  jobAccess: Record<string, { dataTypes: string[]; allLocations: boolean }>;
  defaultStaff: Record<string, number>;
  maxRate: number;
  timeZone: string;
  mcp: { role: string; password: string | null; host: string | null; database: string | null; schema: string; port: string | null };
}

/** 2026-12-09T12:06:00 or 2026-12-09 12:06:00 → Dec 9, 2026 12:06 PM */
export function fmtTime(s: string | null | undefined, withSeconds = false): string {
  if (!s) return '—';
  const m = /^(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2}):(\d{2})/.exec(s);
  if (!m) return s;
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  const h = Number(m[4]);
  const time = `${h % 12 || 12}:${m[5]}${withSeconds ? ':' + m[6] : ''} ${h < 12 ? 'AM' : 'PM'}`;
  return `${months[Number(m[2]) - 1]} ${Number(m[3])}, ${m[1]} ${time}`;
}

export const fmtN = (n: number) => n.toLocaleString('en-US');
