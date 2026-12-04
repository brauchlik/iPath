import { Capacitor } from '@capacitor/core';
import { capacitorPlatform } from './capacitor';
import type { Platform } from './types';
import { webPlatform } from './web';

export type { Platform } from './types';

export const createPlatform = (): Platform => (Capacitor.isNativePlatform() ? capacitorPlatform() : webPlatform());
