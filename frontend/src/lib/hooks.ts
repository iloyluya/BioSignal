import { useCallback, useEffect, useRef, useState } from 'react';

/** Asenkron veri yükleme; bağımlılık değişince yeniden yükler, eski yanıtları yok sayar. */
export function useAsync<T>(fn: () => Promise<T>, deps: unknown[]) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<Error | null>(null);
  const [loading, setLoading] = useState(true);
  const seq = useRef(0);

  const load = useCallback(async (silent = false) => {
    const my = ++seq.current;
    if (!silent) setLoading(true);
    try {
      const d = await fn();
      if (my === seq.current) {
        setData(d);
        setError(null);
      }
    } catch (e) {
      if (my === seq.current) setError(e as Error);
    } finally {
      if (my === seq.current) setLoading(false);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps);

  useEffect(() => {
    load();
  }, [load]);

  return { data, error, loading, reload: load, setData };
}

/** Periyodik yoklama — sekme gizliyken durur (gereksiz istek yok). */
export function usePolling<T>(fn: () => Promise<T>, intervalMs: number, deps: unknown[] = []) {
  const state = useAsync(fn, deps);
  const { reload } = state;
  useEffect(() => {
    const id = window.setInterval(() => {
      if (document.visibilityState === 'visible') reload(true);
    }, intervalMs);
    return () => window.clearInterval(id);
  }, [reload, intervalMs]);
  return state;
}

export function useNow(intervalMs = 1000) {
  const [now, setNow] = useState(Date.now());
  useEffect(() => {
    const id = window.setInterval(() => setNow(Date.now()), intervalMs);
    return () => window.clearInterval(id);
  }, [intervalMs]);
  return now;
}
