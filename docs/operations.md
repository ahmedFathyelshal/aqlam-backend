# Operations guide (pilot)

What to set up before real schools use Aqlam. Written 2026-11-18. Hosting itself (provider, region, paid tier) is still the owner's decision; nothing here depends on it.

## 1. Settings that must be set in production

| Setting (environment variable) | Why |
|---|---|
| `DatabaseSettings__ConnectionString` | The platform database. |
| `JwtSettings__Rsa__PrivateKeyXml`, `JwtSettings__Rsa__PublicKeyXml` | Signs sign-in tokens. **Back these up separately from the database**; losing them signs everyone out. |
| `Cell__BaseDomain` | The API's own host. Other hosts are read as a school's custom domain. |
| `Cors__AllowedOrigins__0` | The website's address. |
| `App__PublicBaseUrl` | Address used in emailed password-reset links, e.g. `https://app.example.com`. If missing, the link falls back to the first CORS origin, then to `http://localhost:4200`. |
| `Email__SmtpHost`, `Email__SmtpPort`, `Email__UserName`, `Email__Password`, `Email__FromAddress` | A real mail provider (section 2). Without a host, emails are only written to the log. Checked against a local mail catcher: the unread-chat email and its link arrive correctly. |
| `Push__PublicKey`, `Push__PrivateKey`, `Push__Subject` | Browser push (section 4d). Generate one key pair, keep it safe; empty = push off. |
| `ForwardedHeaders__Enabled` | `true` behind a hosting proxy, so rate limits and login records see the visitor's address. |

## 2. Email (password reset links, announcements)

Email is off until an SMTP host is set; until then messages are only written to the log, so the reset-by-email route does nothing visible. Any SMTP provider works (SES, SendGrid, Zoho, a school's own server).

```
Email__SmtpHost=smtp.example.com
Email__SmtpPort=587
Email__EnableSsl=true
Email__UserName=...
Email__Password=...            (secret)
Email__FromAddress=no-reply@your-domain
Email__FromName=أقلام
```

Use a sending domain you control and set up SPF and DKIM with the provider, or messages land in spam. To test: use "forgot password" with an account that has an email and check the inbox. Accounts without an email recover through their school (temporary password) or, for a child, through their linked parent. Text-message (SMS) recovery is not built; it would be added behind the same provider switch.

## 3. Health checks and uptime monitoring

| Address | Meaning |
|---|---|
| `GET /health` | The API process is up. Does not touch the database. Use this for the host's health check (already in `render.yaml`) and for an uptime monitor. |
| `GET /health/ready` | The API is up **and** the database answers. Use for a second, slower monitor. |

Both answer the single word `Healthy` (HTTP 200) or `Unhealthy` (503), need no sign-in and are not rate limited. Point any external uptime monitor (UptimeRobot, Better Stack, the host's own) at `/health` every minute and alert by email or phone.

Free hosting tiers sleep after inactivity, so a monitor also keeps the demo warm; real schools need a paid always-on plan.

## 4. Backups

Platform data (accounts, schools, memberships, audit log, acceptance records, payments, the activation-code secret and the data-protection keys) lives in the platform database. A school on a dedicated database tier has its own database too; back those up the same way.

**Rule: a backup that was never restored is not a backup.** Use the script, which takes the backup and proves it restores:

```powershell
$env:PGPASSWORD = '...'        # never on the command line or in Git
./tools/backup/backup-and-verify.ps1 -DbHost <host> -User <user> -Database <db> -OutDir <folder>
```

It writes a compressed dump, restores it into a temporary scratch database, compares the row count of every table with the original, deletes the scratch database and exits `0` only when everything matches. It needs the `CREATEDB` privilege (or run it from a machine that can create databases on another server). Tested on 2026-11-18 against the development database: 65 tables, 2410 rows identical after restore.

Recommended schedule for the pilot:
- A verified backup **daily**, kept 30 days, copied off the database host (another cloud account or storage).
- Also turn on the hosting provider's own point-in-time recovery if the plan offers it (Neon, RDS and similar do on paid tiers). That is a second layer, not a replacement.
- Take one manually before every release that includes a database migration.
- Keep the two JWT keys (section 1) in a password manager.

### Restoring after a disaster

1. Stop the API (so nothing writes during the restore).
2. Create an empty database and restore the newest verified dump:
   `pg_restore -h <host> -U <user> -d <new database> --no-owner --no-privileges <file.dump>`
3. Point `DatabaseSettings__ConnectionString` at it and start the API. Pending migrations apply on start.
4. Check `/health/ready`, sign in as the platform admin and open the audit log.
5. Write down what happened in the audit/incident notes. If personal data was exposed, the privacy policy promises notification as the law requires.

Practise this once on a spare database before the pilot starts.

## 4b. Course videos (storage)

Teachers upload MP4 or WebM videos (up to 2 GB by default). Files are kept in object storage and played through
short-lived signed links, with the viewer's name shown over the video. Choose the storage with the `Videos` settings:

| Setting | Meaning |
|---|---|
| `Videos__Provider` | `Local` (a folder, development only: the folder is lost on Render) or `S3` (any S3-compatible bucket) |
| `Videos__ServiceUrl` | Cloudflare R2: `https://<account-id>.r2.cloudflarestorage.com`; AWS S3: the regional endpoint |
| `Videos__Bucket` | bucket name |
| `Videos__AccessKey`, `Videos__SecretKey` | an access key limited to that bucket (never commit these) |
| `Videos__Region` | `auto` for R2, the region for S3 |
| `Videos__MaxUploadMegabytes` | largest file accepted (default 2048) |

Recommended: **Cloudflare R2** (no charge for downloads). The bucket must allow browser uploads and playback, so set its CORS
rules to allow your site's origin with methods `PUT` and `GET`, the header `Content-Type`, and expose `Content-Length`,
`Content-Range` and `Accept-Ranges`. Keep the bucket private: students never get the bucket address, only signed links.

The viewer's-name overlay discourages sharing recordings; it does not stop a determined person from screen-recording.
### Encrypted video streaming (HLS)

Uploaded videos are not played from the uploaded file. After an upload is confirmed, a background worker runs **ffmpeg** (it must be installed on the API server: the Dockerfile installs it; elsewhere set `Videos__FfmpegPath`) and makes an AES-128 encrypted HLS stream: six-second segments at up to 720p under `hls/{org}/{video}/`, with the key kept protected in the video's row (tenant migration `AddVideoStreams`). One video is prepared at a time; a 10-minute video takes a few minutes on a small server. A teacher can ask again for a failed one (`POST /api/orgs/{org}/videos/{id}/stream`); videos uploaded before this feature are prepared the first time a student or teacher opens them.

Playback: opening an unlocked lesson makes a stream token (encrypted, expires after `Videos__StreamMinutes`, default 180). The player (hls.js, or native HLS on Safari/iOS) fetches the playlist and the key through `/api/media/hls/{token}/...`; segment addresses are signed and expire; a token may fetch the key at most `Videos__MaxKeyFetchesPerToken` times (default 10). With `Videos__RequireStreaming=true` (default) a student whose video is not ready sees "being prepared" and is never given the uploaded file; set it to false only in development without ffmpeg.

Honest limits: this stops saving the video with a right-click or a download manager, and stops permanent links. A student who is determined can still run ffmpeg with their own live token and key and rebuild the file, or record the screen. Stopping that needs commercial DRM (Widevine/FairPlay) from a video service. The viewer-name overlay discourages sharing but is not burned into the video.

### Lesson attachments (PDF, Office, images)

Attachments are hosted in the same storage as videos (keys under `files/{org}/`), migration `AddHostedFiles`. A teacher uploads in three steps (`POST /api/orgs/{org}/videos/files`, send to the returned address, `POST .../videos/{id}/complete`) and attaches the file to a lesson resource. Allowed: PDF, Word, PowerPoint, Excel, PNG, JPG, plain text (no HTML, SVG or archives); limit `Videos__MaxFileMegabytes` (default 100). Students never see the storage address: opening an unlocked lesson makes a link that expires after `Videos__FileLinkMinutes` (default 30); a resource marked downloadable is saved under its name, a view-only one is shown in the browser. Free-preview lessons show visitors no hosted file. A file in use by a lesson cannot be deleted. Limits of this protection: a signed link works for anyone holding it until it expires, and a student who can view a file can save it; this stops public sharing of permanent links, not copying by an enrolled student.

### Shared accounts and lesson copying

Platform admins read these in the admin console, Audit tab (type a prefix in the action filter: `session` or `media`). Nothing is blocked automatically; a person decides.

- **Devices per account:** `JwtSettings__MaxDevices` (default 2) for students and parents, `JwtSettings__MaxDevicesStaff` (default 5) for anyone with an active owner, admin, coordinator, teacher, assistant or finance role (phone, laptop, classroom screen). A new sign-in beyond the limit ends the oldest session and writes `session.evicted` (with both addresses). `JwtSettings__SharedAccountEvictionsPerDay` (default 3) such evictions in 24 hours write `session.shared-account`, at most once a day per account.
- **Video watch:** each time a player fetches a stream key, `MediaWatch` notes the account and address. Settings section `MediaWatch`: `MaxAddressesPerDay` (default 4) writes `media.shared-account`; `MaxVideosPerHour` (default 15) writes `media.bulk-access`; a token fetching its key past the limit writes `media.key-replay`. Each kind is written once per account per day. `MediaWatch__Enabled=false` turns it off.
- **Limits:** counters are kept in memory, so a restart forgets them and a second API server would count separately. Attachments are not counted (their links go straight to storage). An address seen is the connection address: behind a proxy set `ForwardedHeaders__Enabled=true` or every viewer looks like the proxy.

## 4c. AI tutor (Al-Musa'id)

Teachers switch it on per course (AI tab). With the defaults it needs nothing: it answers from the course's lesson text with the built-in matcher and refuses what the lessons do not cover. To let Claude word the answers set `AiTutor__Provider=Anthropic` and `AiTutor__ApiKey=<key>` (optionally `AiTutor__Model`). Only the few matching passages and the question are sent; if the service is slow (over `TimeoutSeconds`) or down, the built-in answer is used. Each question is stored with its token counts in `Learning.AiQueries` for cost tracking.


### AI answers are kept short on purpose

The helper must not become a way to read a whole lesson. Settings (section `AiTutor`): `MaxAnswerChars` 500 (built-in tutor answers with the single best passage, cut at a sentence), `MaxAnswerTokens` 250 (Claude), `PassagesPerQuestion` 3, `MaxSourceChars` 100 (the quote under an answer) and `MaxQuestionsPerDay` 30 (platform ceiling per student per course, whatever the teacher sets). Claude is also told to explain in its own words and not repeat the materials. Raise a value only if teachers ask; each increase makes copying easier.

## 4d. Chat (messages)

One-to-one conversations inside a school or center (platform store, migration `AddChat`). Rules, enforced on every start and every send:

- both people are active members, and at least one is staff (owner, admin, coordinator, teacher, assistant); students never write to students, parents never to parents or students;
- a student may write to any staff of the school; a parent may write only while linked to a child who is an active member of that school (a parent needs no membership of their own);
- at most 20 messages per 5 minutes per sender (configurable: `Chat__MessagesPerWindow`, `Chat__WindowMinutes`); messages are 2000 characters at most and are never edited or deleted.

Safeguarding: any participant can report a message they received. Platform admins see open reports in the console ("Message reports"), with the four messages before and after, and can hide the message or close the report. Hiding keeps the text in the database and shows "hidden" to both sides. Listing reports and resolving them are written to the audit trail (`chat.reports.view`, `chat.report.resolve`); filing one is `chat.report`.

Delivery in the open app is by polling (the open thread every 8 seconds, the header badge every minute). **Browser push** (migration `AddPushSubscriptions`, table Communication.PushSubscriptions): every in-app notification, chat included, is also pushed to the browsers the person turned on in the bell menu, through the standard Web Push protocol (no Firebase project needed). Set `Push__PublicKey`, `Push__PrivateKey` (a VAPID pair, generate once and keep it; changing it drops every subscription) and `Push__Subject` (mailto: contact); empty keys = push is off and the switch is hidden. Development has a dev-only pair in appsettings.Development.json. The payload is encrypted for the browser and carries the notification title, text and link; the service worker is /push-sw.js and stays quiet while the app is open and focused. Browsers that report a subscription gone are dropped; the queue is in memory, so a push lost on restart still exists as a bell notification. Each person can mute kinds of notification for push in the bell menu (table Communication.PushPreferences, migration `AddPushPreferences`; the bell still lists them). Not built: iOS-specific handling (needs the app added to the home screen). A message still unread after `Chat__UnreadEmailAfterMinutes` (default 15, 0 = off) is announced by email, once per unread run and only for messages of the last two days; the email names the sender and organization and links to the conversation, never quoting the message (migration `ChatSwitchAndUnreadEmail`; link base `App__PublicBaseUrl`). A bell notification is raised for the first unread message of a run only. Suggested replies: a staff member presses "Suggest a reply" and gets a draft worded only from the lessons of courses the student is enrolled in and whose AI helper is switched on (same engine and `AiTutor__*` settings as 4c; Claude only when a key is set, otherwise the built-in matcher). It refuses when the lessons do not cover the question, is never sent automatically, and sends only the question text out (no names). Limit `Chat__SuggestionsPerDay` (default 50). A school or center can switch chat off in its settings: nothing new can be started or sent and it leaves the contact lists, while existing history stays readable. Not built: attachments, group chats.

"Message the teacher" goes to the teacher assigned to the course in a class, otherwise to the course's creator only if that person holds the Teacher role; with neither, the button is hidden.

## 5. Platform administration

The platform admin console (`/admin/console`) holds: user search, lock/unlock, temporary passwords for any account, suspending a school, personal-data requests (export/delete) and the audit log. A suspended school's members lose access within about two minutes and its courses leave the marketplace; data is kept.

Personal data requests: a user downloads a JSON copy of their own data from the privacy page (this also closes any open export request). A deletion request appears under "Data requests"; the admin presses "Delete account", which removes the person's name, contact details, birth year and sign-in, ends their access and leaves their school memberships as "left". Payment and audit records stay without identity. Accounts that own a school, and platform admins, cannot be deleted this way. The export covers what the platform holds; a school's own learning records (attendance, grades) belong to the school. Every step is in the audit log.

## 6. Before going live, still open

- Legal review of the terms and privacy texts (drafts, marked as such on the pages).
- Saudi hosting and data-location decision, then update the "where data is stored" paragraph of the privacy policy.
- An SMTP provider and `App__PublicBaseUrl` (sections 1 and 2), and a VAPID key pair for browser push (section 4d).
- Lessons that still use pasted external links for files or videos are not protected by Aqlam: the course builder now warns the teacher on each one; they should upload the file or video instead.
- A monitor on `/health` and a scheduled, off-site, verified backup (sections 3 and 4).
