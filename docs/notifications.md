# Announcements and notification history

Orbit can fetch a small public announcement feed when it starts and no more than once every six hours while running. Use **Settings > Notifications > Check for announcements** to turn these checks on or off. The feed is separate from update checks under Settings > System.

Orbit stores notification history and read state in local settings. Turning off feed checks keeps that history and unread badge available, but hides announcement prompts. Turning checks back on may show an existing unread announcement that has not been shown before. Notification links open in your default browser only when you choose them.

Each release bundles its own announcement from `notifications.json`, so the notice can appear without a network connection. It uses the same history, read state, and once-only banner behavior as the public feed. The bundled notice is skipped when announcement checks are off; turning checks back on can show it if it has not expired or already been dismissed.

Feed requests contain no file contents, file names, conversion history, or settings. Offline or failed checks do not block file processing. Orbit limits the feed size, validates entries and action URLs, and ignores malformed or duplicate entries.
