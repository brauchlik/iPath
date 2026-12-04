// The development seed cases are titled "Sample ..." (DevelopmentContentSeed). Every other spec of the run adds, moves and changes cases in the
// same groups, so a spec that reads a seeded case picks it by that title and never takes whatever case comes first.
export const isSeedCase = (details: { title: string }): boolean => details.title.startsWith('Sample');
