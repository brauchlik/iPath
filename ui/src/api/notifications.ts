import { request } from './http';
import type { GroupSubscription, GroupSubscriptionValues, NotificationFilter, NotificationPage, NotificationSettings, UnreadCount } from './types';

const id = (value: string) => encodeURIComponent(value);

// N1a and N1b (api-for-ui.md §7e): the caller's own notifications only.
// N1b: a page of at most 50, newest first; nextCursor asks for the next (older) page, null on the last.
export const getNotifications = (filter: NotificationFilter, cursor: string | null = null) =>
  request<NotificationPage>('GET', `/api/notifications?filter=${filter}${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ''}`);

export const getUnreadCount = () => request<UnreadCount>('GET', '/api/notifications/unread-count');

export const markNotificationRead = (notificationId: string) => request<void>('POST', `/api/notifications/${id(notificationId)}/read`);

export const markAllNotificationsRead = (filter: NotificationFilter) => request<void>('POST', `/api/notifications/read-all?filter=${filter}`);

export const deleteMessage = (notificationId: string) => request<void>('DELETE', `/api/notifications/${id(notificationId)}`);

export const sendMessage = (userId: string, text: string, caseId: string | null) =>
  request<void>('POST', `/api/users/${id(userId)}/messages`, caseId ? { text, caseId } : { text });

// NOTIF1: the caller's own settings; the group routes name the group only, never a person.
export const getNotificationSettings = () => request<NotificationSettings>('GET', '/api/users/me/notification-settings');

// UIMOB2: the mail language is the account language now (the profile's Language); this call leaves it out, so it stays as it is.
// NOTIF3: emailNewCases and emailUnreadMessages are the opt-in mail switches (off by default). NOTIF4: emailIncludesCaseContent is the description in the new-case mail (on by default).
export const putNotificationSettings = (
  bodySiteCodes: string[], emailTaskAlerts: boolean, caseTypes: string[], emailNewCases: boolean, emailUnreadMessages: boolean, emailIncludesCaseContent: boolean) =>
  request<NotificationSettings>('PUT', '/api/users/me/notification-settings', { bodySiteCodes, emailTaskAlerts, caseTypes, emailNewCases, emailUnreadMessages, emailIncludesCaseContent });

export const getGroupSubscriptions = () => request<GroupSubscription[]>('GET', '/api/users/me/group-subscriptions');

export const putGroupSubscription = (groupId: string, values: GroupSubscriptionValues) =>
  request<GroupSubscription>('PUT', `/api/groups/${id(groupId)}/subscription`, values);

export const deleteGroupSubscription = (groupId: string) => request<void>('DELETE', `/api/groups/${id(groupId)}/subscription`);
