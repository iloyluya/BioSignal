import { useEffect } from 'react';
import { api } from './api';
import { useAsync } from './hooks';
import { useRealtime } from './realtime';

/** Hasta listesi; sunucu "roster" olayı yayınladığında (ekleme, çıkarma, senaryo) sessizce yenilenir. */
export function usePatients() {
  const { rosterRevision } = useRealtime();
  const state = useAsync(() => api.patients(false), []);
  const { reload } = state;
  useEffect(() => {
    if (rosterRevision > 0) reload(true);
  }, [rosterRevision, reload]);
  return state;
}
