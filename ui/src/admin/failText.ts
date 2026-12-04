import type { ApiFailure } from '../api/http';

type Translate = (key: string, named?: Record<string, unknown>) => string;

export const failText = (t: Translate, failure: ApiFailure): string => t('admin.failed', { code: failure.code ?? String(failure.status) });
