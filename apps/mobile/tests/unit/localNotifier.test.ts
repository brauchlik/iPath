import { describe, expect, it, vi } from 'vitest';

const schedule = vi.fn(() => Promise.resolve({ notifications: [] }));
const createChannel = vi.fn(() => Promise.resolve());
vi.mock('@capacitor/local-notifications', () => ({
  LocalNotifications: { schedule, createChannel, checkPermissions: vi.fn(), requestPermissions: vi.fn(), removeAllDeliveredNotifications: vi.fn(), addListener: vi.fn() },
}));

describe('capacitor notifier', () => {
  it('show_ImmediateNotification_NoScheduleAndNotExact_SoThePluginNeverOpensTheAlarmSettings', async () => {
    const { capacitorNotifier } = await import('../../src/platform/localNotifier');
    await capacitorNotifier.show({ id: 8101, title: 'iPath', body: 'New task', channelName: 'iPath notifications' });
    expect(createChannel).toHaveBeenCalledOnce();
    expect(schedule).toHaveBeenCalledOnce();
    const sent = (schedule.mock.calls[0] as unknown as [{ notifications: Record<string, unknown>[] }])[0].notifications[0] ?? {};
    expect(sent).toMatchObject({ id: 8101, title: 'iPath', body: 'New task', channelId: 'ipath-news', isExactNotification: false });
    expect(sent).not.toHaveProperty('schedule');
  });
});
