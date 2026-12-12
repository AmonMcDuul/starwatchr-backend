/**
 * Aurora visibility from the planetary Kp index (NOAA SWPC forecast) and the observer's
 * geomagnetic latitude. A deliberately simple, transparent model: the auroral oval moves
 * towards the equator by roughly 2–2.5° of geomagnetic latitude per Kp step.
 */

/** Geomagnetic north pole (dipole approximation, IGRF epoch 2025). */
const POLE_LAT = 80.8;
const POLE_LON = -72.7;
const DEG = Math.PI / 180;

export type AuroraLevel = 0 | 1 | 2;
export const AURORA_LABEL: Record<AuroraLevel, string> = {
  0: 'Unlikely',
  1: 'Possible low on the horizon',
  2: 'Likely',
};

export interface KpPoint {
  /** Start of the 3-hour interval (ms). */
  time: number;
  kp: number;
  observed: boolean;
}

/** Geomagnetic latitude in degrees (positive north). */
export function geomagneticLatitude(latitude: number, longitude: number): number {
  const s =
    Math.sin(latitude * DEG) * Math.sin(POLE_LAT * DEG) +
    Math.cos(latitude * DEG) * Math.cos(POLE_LAT * DEG) * Math.cos((longitude - POLE_LON) * DEG);
  return Math.asin(Math.max(-1, Math.min(1, s))) / DEG;
}

/** Lowest geomagnetic latitude where the aurora shows low on the poleward horizon (camera). */
export function horizonBoundary(kp: number): number {
  return 66 - 2.6 * Math.max(0, Math.min(9, kp));
}
/** Lowest geomagnetic latitude where the aurora is typically overhead or high in the sky. */
export function overheadBoundary(kp: number): number {
  return 66.5 - 2.0 * Math.max(0, Math.min(9, kp));
}

export function auroraLevel(kp: number, latitude: number, longitude: number): AuroraLevel {
  const mag = Math.abs(geomagneticLatitude(latitude, longitude));
  if (mag >= overheadBoundary(kp)) return 2;
  if (mag >= horizonBoundary(kp)) return 1;
  return 0;
}

/** Kp needed for a chance low on the horizon at this place (rounded up), or null if never. */
export function kpNeeded(latitude: number, longitude: number): number | null {
  const mag = Math.abs(geomagneticLatitude(latitude, longitude));
  const kp = Math.ceil((66 - mag) / 2.6);
  return kp <= 0 ? 0 : kp > 9 ? null : kp;
}

/** Which way to look: towards the geomagnetic pole of the observer's hemisphere. */
export function auroraDirection(latitude: number, longitude: number): 'north' | 'south' {
  return geomagneticLatitude(latitude, longitude) >= 0 ? 'north' : 'south';
}

/** The 3-hour Kp interval covering an instant. */
export function kpAt(points: readonly KpPoint[], time: number): KpPoint | null {
  return points.find((p) => time >= p.time && time < p.time + 3 * 3600_000) ?? null;
}

/** Parses NOAA's planetary Kp forecast JSON (array of objects, or the older array-of-arrays). */
export function parseKpForecast(json: unknown): KpPoint[] {
  if (!Array.isArray(json)) return [];
  const rows = json.map((row) =>
    Array.isArray(row)
      ? { time_tag: row[0], kp: row[1], observed: row[2] }
      : (row as { time_tag?: unknown; kp?: unknown; observed?: unknown }),
  );
  return rows
    .map((row) => ({
      time: Date.parse(String(row.time_tag) + (String(row.time_tag).endsWith('Z') ? '' : 'Z')),
      kp: Number(row.kp),
      observed: row.observed === 'observed',
    }))
    .filter((p) => Number.isFinite(p.time) && Number.isFinite(p.kp) && p.kp >= 0 && p.kp <= 9)
    .sort((a, b) => a.time - b.time);
}

/** Best (highest) chance over a period, for "aurora possible tonight" notes. */
export function auroraOutlook(
  points: readonly KpPoint[],
  start: number,
  end: number,
  latitude: number,
  longitude: number,
): { level: AuroraLevel; kp: number; time: number } | null {
  let best: { level: AuroraLevel; kp: number; time: number } | null = null;
  for (const p of points) {
    if (p.time + 3 * 3600_000 <= start || p.time >= end) continue;
    const level = auroraLevel(p.kp, latitude, longitude);
    if (!best || p.kp > best.kp) best = { level, kp: p.kp, time: p.time };
  }
  return best;
}
