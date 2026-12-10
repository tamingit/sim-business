import { useEffect, useState } from 'react';
import { api, fmtN } from '../api';
import type { TableInfo, TablePage } from '../api';
import { Button, Card, Chip, Notice } from '../ui';

const AREAS = ['Inventory', 'Invoicing', 'Customer payments', 'Vendor payments', 'Staff', 'System', 'Other'];

const TONE: Record<string, 'acc' | 'ok' | 'warn' | 'bad' | 'mute'> = {
  Open: 'acc', Backordered: 'warn', Shipped: 'acc', Billed: 'ok', Canceled: 'mute',
  Paid: 'ok', 'Partially paid': 'warn',
  'On time': 'ok', Late: 'warn', Never: 'bad', 'Pay early': 'ok', 'When demanded': 'warn',
  Insert: 'ok', Update: 'acc',
};
const CHIP_COLUMNS = /^(status|payment_status|payment_habit|action)$/;

const short = (n: number) => (n >= 1e6 ? (n / 1e6).toFixed(1) + 'M' : n >= 1e4 ? Math.round(n / 1e3) + 'K' : fmtN(n));

export default function Browse() {
  const [tables, setTables] = useState<TableInfo[]>([]);
  const [selected, setSelected] = useState('customer_orders');
  const [page, setPage] = useState(1);
  const [data, setData] = useState<TablePage | null>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    api<TableInfo[]>('/tables').then(setTables).catch((e) => setError(e.message));
  }, []);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    api<TablePage>(`/tables/${encodeURIComponent(selected)}?page=${page}`)
      .then((d) => { if (!cancelled) { setData(d); setError(''); } })
      .catch((e) => { if (!cancelled) setError(e.message); })
      .finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, [selected, page]);

  const pages = data ? Math.max(1, Math.ceil(data.totalRows / data.pageSize)) : 1;
  const first = data ? (data.page - 1) * data.pageSize + 1 : 0;
  const last = data ? first + data.rows.length - 1 : 0;

  return (
    <div style={{ display: 'flex', gap: 16, alignItems: 'flex-start' }}>
      <nav style={{ width: 250, flexShrink: 0, background: 'var(--panel)', border: '1px solid var(--line)', borderRadius: 10, padding: '10px 8px' }}>
        {AREAS.filter((a) => tables.some((t) => t.area === a)).map((area) => (
          <div key={area} style={{ marginBottom: 6 }}>
            <div style={{ fontSize: 11, textTransform: 'uppercase', letterSpacing: 0.5, color: 'var(--mute)', fontWeight: 700, padding: '6px 8px' }}>{area}</div>
            {tables.filter((t) => t.area === area).map((t) => (
              <div
                key={t.name}
                title={t.comment ?? ''}
                onClick={() => { setSelected(t.name); setPage(1); }}
                style={{
                  display: 'flex', justifyContent: 'space-between', gap: 8, padding: '5px 8px', borderRadius: 6, cursor: 'pointer',
                  background: t.name === selected ? 'var(--acc-bg)' : 'transparent', color: t.name === selected ? 'var(--acc)' : 'var(--text)',
                  fontSize: 12, fontFamily: 'var(--mono)',
                }}
              >
                <span>{t.name}</span>
                <span style={{ color: 'var(--mute)' }}>{short(t.rows)}</span>
              </div>
            ))}
          </div>
        ))}
      </nav>
      <div style={{ flex: 1, minWidth: 0 }}>
        {error && <Notice tone="bad">{error}</Notice>}
        {data && (
          <Card
            title={<span className="mono">{data.name}</span>}
            right={
              <span style={{ color: 'var(--mute)', fontSize: 13 }}>
                {data.totalRows === 0 ? 'No rows' : `Showing ${fmtN(first)}–${fmtN(last)} of ${data.rowsEstimated ? 'about ' : ''}${fmtN(data.totalRows)} · newest first`}
              </span>
            }
          >
            <div style={{ color: 'var(--mute)', fontSize: 13, marginTop: -4, marginBottom: 12 }}>{data.comment}</div>
            <div style={{ overflowX: 'auto', border: '1px solid var(--line)', borderRadius: 8, opacity: loading ? 0.6 : 1 }}>
              <table style={{ width: '100%', fontSize: 13 }}>
                <thead>
                  <tr style={{ background: '#f9fafb' }}>
                    {data.columns.map((c) => (
                      <th key={c.name} title={c.comment ?? ''} style={{ textAlign: 'left', padding: '8px 10px', borderBottom: '1px solid var(--line)', color: 'var(--mute)', fontWeight: 600, whiteSpace: 'nowrap', fontFamily: 'var(--mono)', fontSize: 12 }}>
                        {c.name}
                      </th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {data.rows.map((row, i) => (
                    <tr key={i} style={{ background: i % 2 ? '#fcfcfd' : '#fff' }}>
                      {row.map((v, j) => (
                        <td key={j} style={{ padding: '6px 10px', borderBottom: '1px solid var(--line-soft)', whiteSpace: 'nowrap', color: v === null ? '#c0c4cc' : undefined }}>
                          {v === null ? 'null' : CHIP_COLUMNS.test(data.columns[j].name) && TONE[v] ? <Chip tone={TONE[v]}>{v}</Chip> : v}
                        </td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginTop: 12 }}>
              <span style={{ color: 'var(--mute)', fontSize: 13 }}>50 rows per page · read-only · hover a column name for its meaning</span>
              <div style={{ display: 'flex', gap: 6, alignItems: 'center' }}>
                <Button disabled={page === 1} onClick={() => setPage(1)}>Newest</Button>
                <Button disabled={page === 1} onClick={() => setPage((p) => p - 1)}>‹ Prev</Button>
                <span style={{ padding: '0 8px', color: 'var(--mute)', fontSize: 13 }}>Page {fmtN(page)} of {fmtN(pages)}</span>
                <Button disabled={page >= pages} onClick={() => setPage((p) => p + 1)}>Next ›</Button>
              </div>
            </div>
          </Card>
        )}
      </div>
    </div>
  );
}
