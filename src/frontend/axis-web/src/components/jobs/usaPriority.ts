type Profile = {
  headquarters?: string | null;
  myFitRating: number;
  locations: { country?: string | null; isActive: boolean }[];
};

function isUS(value?: string | null) {
  const country = value?.split(',').at(-1)?.trim().toLowerCase().replaceAll('.', '');
  return ['us', 'usa', 'united states', 'united states of america', 'stany zjednoczone'].includes(country ?? '');
}

export function usaPriority(profile: Profile) {
  const headquarters = isUS(profile.headquarters);
  const office = profile.locations.some(location => location.isActive && isUS(location.country));
  const bonus = headquarters ? 2 : office ? 1 : 0;
  const reason = headquarters ? 'US headquarters' : office ? 'Active US office' : 'US presence unconfirmed';
  return { score: Math.min(10, profile.myFitRating + bonus), bonus, reason };
}

export function hqSource(text?: string | null) {
  return text?.match(/^HQ source: (https?:\/\/\S+)$/mi)?.[1];
}
