import { KpPoint, parseKpForecast } from './shared/aurora';

const URL = 'https://services.swpc.noaa.gov/products/noaa-planetary-k-index-forecast.json';
const MAX_AGE = 30 * 60_000;

export type KpLoader = () => Promise<KpPoint[]>;

/** Planetary Kp forecast from NOAA SWPC, cached per worker instance; [] when unavailable. */
export function kpLoader(): KpLoader {
  let cache: { at: number; points: KpPoint[] } | null = null;
  return async () => {
    if (cache && Date.now() - cache.at < MAX_AGE) return cache.points;
    try {
      const response = await fetch(URL, { signal: AbortSignal.timeout(10_000) });
      if (!response.ok) return cache?.points ?? [];
      cache = { at: Date.now(), points: parseKpForecast(await response.json()) };
      return cache.points;
    } catch {
      return cache?.points ?? [];
    }
  };
}
