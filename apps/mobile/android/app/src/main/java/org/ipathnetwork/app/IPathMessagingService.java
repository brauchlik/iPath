package org.ipathnetwork.app;

import android.app.ActivityManager;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.os.Build;
import androidx.annotation.NonNull;
import androidx.core.app.NotificationCompat;
import androidx.core.app.NotificationManagerCompat;
import com.google.firebase.messaging.FirebaseMessagingService;
import com.google.firebase.messaging.RemoteMessage;
import java.util.List;
import java.util.Map;

// PUSH1: a push message while the app is closed. The server sends DATA ONLY: a kind and the id of a bell row (ADR 0001), no title, no text, no name, no case. Android shows nothing
// for such a message, so this service shows the notification: "New task in iPath" or "New activity in iPath", chosen by the kind alone. Nothing about a patient, a case or a person ever
// reaches the lock screen; the content is read only after the person opens the app, through the app's own endpoints. While the app is in front the live stream and the app's own
// notices show what is new, so this stays quiet then. The plugin's own service (@capacitor/push-notifications) is removed from the manifest: it only hands messages to a running page.
//
// A token that Firebase renews while the app is closed is not sent anywhere from here: the app registers its token again whenever it opens (src/notices/pushRegistration.ts), and until
// then a push to the old token is refused by Firebase and the server drops it.
public class IPathMessagingService extends FirebaseMessagingService {
    // The same channel as the app's own notifications (src/platform/localNotifier.ts): one entry "iPath" in the phone's notification settings.
    private static final String CHANNEL_ID = "ipath-news";
    // Distinct from the ids of the app's own notices (8101 to 8105); one per class, so a later push replaces the earlier one.
    private static final int TASK_NOTIFICATION_ID = 8201;
    private static final int ACTIVITY_NOTIFICATION_ID = 8202;

    @Override
    public void onMessageReceived(@NonNull RemoteMessage message) {
        Map<String, String> data = message.getData();
        String kind = data.get("kind");
        if (kind == null || appInFront()) {
            return;
        }

        boolean task = "TaskProposed".equals(kind) || "TaskAssigned".equals(kind);
        NotificationManagerCompat manager = NotificationManagerCompat.from(this);
        if (!manager.areNotificationsEnabled()) {
            return;
        }

        ensureChannel();
        Intent open = getPackageManager().getLaunchIntentForPackage(getPackageName());
        if (open != null) {
            open.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        }

        PendingIntent tap = open == null
            ? null
            : PendingIntent.getActivity(this, 0, open, PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        NotificationCompat.Builder builder = new NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(getApplicationInfo().icon)
            .setContentTitle(getString(task ? R.string.push_new_task : R.string.push_new_activity))
            .setAutoCancel(true)
            .setPriority(NotificationCompat.PRIORITY_DEFAULT)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setContentIntent(tap);
        try {
            manager.notify(task ? TASK_NOTIFICATION_ID : ACTIVITY_NOTIFICATION_ID, builder.build());
        } catch (SecurityException refused) {
            // The notification permission was taken away meanwhile: nothing is shown.
        }
    }

    @Override
    public void onNewToken(@NonNull String token) {
        // Deliberately nothing: the token is never stored or sent from here (see the class comment).
    }

    private boolean appInFront() {
        ActivityManager activities = (ActivityManager) getSystemService(Context.ACTIVITY_SERVICE);
        List<ActivityManager.RunningAppProcessInfo> processes = activities == null ? null : activities.getRunningAppProcesses();
        if (processes == null) {
            return false;
        }

        for (ActivityManager.RunningAppProcessInfo process : processes) {
            if (process.processName.equals(getPackageName())) {
                return process.importance == ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND;
            }
        }

        return false;
    }

    // Importance default, private on the lock screen: the same settings the app's own channel is created with. An existing channel is left as the person set it.
    private void ensureChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) {
            return;
        }

        NotificationManager system = getSystemService(NotificationManager.class);
        if (system == null || system.getNotificationChannel(CHANNEL_ID) != null) {
            return;
        }

        NotificationChannel channel = new NotificationChannel(CHANNEL_ID, getString(R.string.push_channel_name), NotificationManager.IMPORTANCE_DEFAULT);
        channel.setLockscreenVisibility(NotificationCompat.VISIBILITY_PRIVATE);
        system.createNotificationChannel(channel);
    }
}
