import { expect, it, vi } from 'vitest';
import type { GridRequest } from '../../src/api/admin';
import { chipCountsRefresher } from '../../src/admin/chipCounts';

const request = (patch: Partial<GridRequest> = {}): GridRequest => ({ page: 1, pageSize: 25, sort: '', desc: false, search: '', filter: 'all', extra: '', ...patch });

function setup(load: (r: GridRequest) => Promise<Record<string, number> | null>) {
  const applied: Record<string, number>[] = [];
  const loader = vi.fn(load);
  return { refresh: chipCountsRefresher(loader, (c) => applied.push(c)), applied, loader };
}

it('refresh_PagingSortingAndChipChange_DoesNotAskAgain', async () => {
  const { refresh, loader } = setup(() => Promise.resolve({ all: 1 }));

  await refresh(request(), false);
  await refresh(request({ page: 2, sort: 'name', filter: 'banned' }), false);

  expect(loader).toHaveBeenCalledTimes(1);
});

it('refresh_SearchOrCommunityChange_AsksAgainAndForceAlwaysAsks', async () => {
  const { refresh, loader } = setup(() => Promise.resolve({ all: 1 }));

  await refresh(request(), false);
  await refresh(request({ search: 'a' }), false);
  await refresh(request({ search: 'a', extra: 'c' }), false);
  await refresh(request({ search: 'a', extra: 'c' }), true);

  expect(loader).toHaveBeenCalledTimes(4);
});

it('refresh_OverlappingRequests_LatestWinsEvenWhenTheOlderAnswersLast', async () => {
  const resolvers: ((c: Record<string, number>) => void)[] = [];
  const { refresh, applied } = setup(() => new Promise((resolve) => resolvers.push(resolve)));

  const first = refresh(request(), true);
  const second = refresh(request(), true);
  resolvers[1]!({ all: 2 });
  resolvers[0]!({ all: 1 });
  await Promise.all([first, second]);

  expect(applied).toEqual([{ all: 2 }]);
});

it('refresh_FailedLoad_IsAskedAgainForTheSameSearch', async () => {
  const answers = [null, { all: 3 }];
  const { refresh, applied, loader } = setup(() => Promise.resolve(answers.shift()!));

  await refresh(request({ search: 'x' }), false);
  await refresh(request({ search: 'x', page: 2 }), false);

  expect(loader).toHaveBeenCalledTimes(2);
  expect(applied).toEqual([{}, { all: 3 }]);
});
