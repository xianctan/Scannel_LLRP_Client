const PROFILES_KEY = "llrp.reader-profiles.v1";
const LAST_PROFILE_KEY = "llrp.last-reader-profile.v1";

// A profile never holds a tag password (access or kill): passwords exist only in the tag tools form, for one call.
export interface ReaderProfile {
  readerId: string;
  host: string;
  port: number;
  antennaCount: number;
  selectedAntennas: number[];
  antennaPowerIndices?: Record<string, number | null>;
  rfModeIdentifier?: number | null;
  gen2Session?: number | null;
  tagPopulation?: number;
  gen2Target?: number | null;
  epcPrefix?: string;
  includeMatchingEpcs?: boolean;
  inventoryDurationSeconds?: number | null;
}

export function loadProfiles(): ReaderProfile[] {
  try {
    const value = JSON.parse(localStorage.getItem(PROFILES_KEY) ?? "[]") as unknown;
    if (!Array.isArray(value)) return [];
    return value.filter((profile): profile is ReaderProfile => {
      const candidate = profile as Partial<ReaderProfile>;
      return typeof candidate.readerId === "string" &&
        typeof candidate.host === "string" &&
        typeof candidate.port === "number" &&
        typeof candidate.antennaCount === "number" &&
        Array.isArray(candidate.selectedAntennas);
    });
  } catch {
    return [];
  }
}

export function saveProfile(profile: ReaderProfile): ReaderProfile[] {
  const profiles = loadProfiles().filter((item) => item.readerId !== profile.readerId);
  const updated = [profile, ...profiles].slice(0, 20);
  localStorage.setItem(PROFILES_KEY, JSON.stringify(updated));
  localStorage.setItem(LAST_PROFILE_KEY, profile.readerId);
  return updated;
}

export function lastProfile(profiles: ReaderProfile[]): ReaderProfile | undefined {
  const readerId = localStorage.getItem(LAST_PROFILE_KEY);
  return profiles.find((profile) => profile.readerId === readerId) ?? profiles[0];
}
