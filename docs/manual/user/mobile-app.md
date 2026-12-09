# The mobile app

> **Draft.** Lines marked `TODO (Kurt)` are open questions.

The iPath app lets you read cases and write comments on your phone. It keeps a copy of your cases on the phone, so you can read them without a connection. Comments you write offline are sent when the phone is online again.

Right now the app exists for **Android**.

> TODO (Kurt): How do users get the app? The repository builds a debug APK and says there is no release key. Is there a Play Store entry, or a download? Please give me the sentence for the manual.

## Pair the app with your account

The app does not ask for your password. You **pair** it with a code from the web page.

1. In the browser, open the account menu and choose **My devices**.
2. Press **Pair a device**. The page shows a **QR code** and a **Code**. It also shows the **Server** address. The code works **once** and ends after a short time ("Expires in …").
3. On the phone, open the iPath app and scan the QR code. Or type the server address and the code.
4. The page says "… is paired".

<!-- SCREENSHOT: the "My devices" page with the QR code and the list of paired devices -->

A paired phone can read and comment like you. It cannot change your account or pair other devices.

The list **Paired devices** shows each phone with the date it was paired and when it was last used. Press **Remove** to sign a phone out at once. It must be paired again to read iPath. Remove a phone from the list when you lose it.

## What the app can do

- Read the groups and cases that are in your copy, including images and Slide Scans in the viewer.
- Write comments. On a Slide Scan the box **Save view with comment** keeps the place you looked at.
- Show **My tasks** and let you **Accept**, **Decline** or **Return** a task. This needs a connection.
- Show the notification list (the bell). This needs a connection.
- Show a notice on the phone for a new task or new comments (see below).

Creating cases and uploading images are done in the browser.

> TODO (Kurt): I based this list on the app's README. I could not run the app. Please check it against the current app, especially whether new cases can be started on the phone.

## Notices on the phone

- While the app is running, it can show a notice such as "New task" or "3 new comments". The notice never contains case text. The app asks for permission once. A switch in the app's settings turns the notices on or off.
- When the app is closed, a notice needs **push notifications**. The administrators must switch them on on the server. The notice then says only "New task in iPath" or "New activity in iPath".

## Safety

- The copy on the phone is stored in encrypted form.
- The app can ask for the phone's own unlock (screen lock or fingerprint) when you come back to it.
- If the phone has not synced with iPath for **30 days**, the copy is locked until it syncs again.
- If the phone has not synced for **90 days**, the copy removes itself. The app warns you 14 days before.
- If you remove a phone under **My devices**, it is signed out at once.

> TODO (Kurt): I took the 30 and 90 days from the app's code (`policy.ts`). Please confirm that these are the numbers to publish, and that they are final.
