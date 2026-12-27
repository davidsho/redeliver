# Redeliver for NATS

A self-hosted web tool for finding, fixing and replaying messages in NATS JetStream.

**Status:** early development. So far you can sign in, see which streams and consumers are failing, find a failed message and read it, see who would receive it, send it again, on its own or with every other that matches, edit a copy and send that, or discard it, write and send a new message, keep a copy of streams that remove their messages, browse the messages in any stream, manage users and their roles, read who did what in the audit log, see whether it can reach NATS and its database, get alerts through Prometheus, and sign in with your work account. [SPEC.md](SPEC.md) describes what is planned.

Redeliver shows the messages your consumers failed to process, without changes to your services, and lets you send them again. It doesn't manage servers, streams or consumers.

Find a failed message and read why it failed:

![Redeliver's page. On the left, a list of five failed messages, each with its subject, time, reason, stream and consumer. On the right, the chosen one, orders.created, which billing failed because the payment provider didn't answer in 30 seconds, with its details and its JSON body.](docs/images/failure.png)

Then send it again, once you have seen who will receive it:

![The same message after choosing Replay. A table lists who would receive it: the consumers billing and confirmation-emails in the stream ORDERS, and sales-report in ANALYTICS. Below are the buttons Replay now and Cancel.](docs/images/replay.png)

## Run it

You need Docker, but not this repository. Save this as `compose.yaml` in an empty folder. It starts Redeliver next to PostgreSQL and a NATS server with JetStream:

```yaml
services:
  nats:
    image: nats:2.15
    command: ["--jetstream", "--store_dir", "/data"]
    volumes:
      - nats-data:/data

  postgres:
    image: postgres:19-alpine
    environment:
      POSTGRES_USER: redeliver
      POSTGRES_PASSWORD: redeliver
    volumes:
      - postgres-data:/var/lib/postgresql

  redeliver:
    image: ghcr.io/davidsho/redeliver:latest
    environment:
      NATS_URL: nats://nats:4222
      POSTGRES_CONNECTION_STRING: Host=postgres;Database=redeliver;Username=redeliver;Password=redeliver
    ports:
      - "127.0.0.1:8080:8080"
    depends_on:
      - nats
      - postgres

volumes:
  nats-data:
  postgres-data:
```

In that folder, run:

```bash
docker compose up
```

Then open <http://localhost:8080>. Only your own machine can reach it, because passwords would otherwise cross the network unencrypted.

### Create the first Admin

There is no default password. Until there is an Admin, Redeliver logs a new one-time setup code each time it starts. Find the latest one, and enter it on the page with the username and password you want:

```bash
docker compose logs redeliver | grep "setup code"
```

- Passwords need at least 12 characters.
- After 5 failed attempts for a username within 15 minutes, nobody can sign in with it until those 15 minutes have passed.
- After 20 failed attempts from one network address within 15 minutes, whatever the usernames, nobody can sign in or create the first Admin from it until those 15 minutes have passed. The log names the address. People who are already signed in carry on. An IPv6 /64 network counts as one address.
- A session ends after 8 hours without use. One started through [single sign-on](#let-people-sign-in-with-their-work-account) also ends 8 hours after signing in.

### Choose a version

`latest` is the newest version. To stay on one version, put its number in the image's address instead, such as `ghcr.io/davidsho/redeliver:0.1.0`. A published version never changes. The [releases](https://github.com/davidsho/redeliver/releases) say what changed in each.

**Versions that start with 0 may change in breaking ways.** From 1.0.0, a breaking change always raises the first number.

To upgrade, [back up the database](#the-database), then change the number if you chose one, and run:

```bash
docker compose pull && docker compose up
```

### Let others reach it

Put Redeliver behind a proxy that serves HTTPS, and make sure it can be reached only through the proxy. The proxy must:

- pass on the original `Host` header.
- set `X-Forwarded-Proto` to the original scheme, `https`.
- set `X-Forwarded-For` to the caller's address, or add it to the end of what the caller sent. It must not pass on the caller's own header unchanged, or callers could avoid the limit on failed sign-ins. In nginx, use `proxy_set_header X-Forwarded-For $remote_addr;`.

Set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` on Redeliver, so that it uses these headers. Browsers then send the session cookie only over HTTPS, and the limit on failed sign-ins applies to each caller. Without `X-Forwarded-For`, everyone shares the proxy's address, so one person's failed attempts can stop everyone from signing in.

Redeliver uses only the last address in `X-Forwarded-For`. If there are several proxies, the last one must put the caller's address there, not the previous proxy's.

### Let people sign in with their work account

With single sign-on, people sign in through your company's identity provider, such as Microsoft Entra ID, and their role comes from there. It works with any provider that supports OpenID Connect. The page offers it beside the password, once [the first Admin](#create-the-first-admin) has been created. While it is on, only Admins can use a password, so everyone else's access is controlled at the provider.

**Before you turn it on, make sure that at least one Admin has a password, and store it safely**, such as in your company's password manager. If the provider is down or set up wrongly, that is the only way in.

To set it up with Entra, in the [Microsoft Entra admin center](https://entra.microsoft.com):

1. Under **App registrations**, choose **New registration**. Keep it to accounts in your own organisation. As the redirect URI, choose **Web** and enter Redeliver's address followed by `/api/single-sign-on/callback`, such as `https://redeliver.example.com/api/single-sign-on/callback`.
2. From the registration's **Overview**, copy the **Application (client) ID** and the **Directory (tenant) ID**.
3. Under **Certificates & secrets**, add a client secret and copy its **Value**. Note when it expires, because single sign-on stops working then.
4. Under **App roles**, create a role for each one you want to use in Redeliver, such as one with the value `Redeliver.Operator`. Allow **Users/Groups** as its members.
5. Under **Enterprise applications**, open the same application, and give people or groups those roles under **Users and groups**. Giving a role to a group needs a paid Entra plan, and reaches only its direct members.
6. Set these on Redeliver, and restart it:

```yaml
OIDC_AUTHORITY: https://login.microsoftonline.com/<Directory (tenant) ID>/v2.0
OIDC_CLIENT_ID: <Application (client) ID>
OIDC_CLIENT_SECRET: <the secret's value>
OIDC_VIEWER: Redeliver.Viewer
OIDC_OPERATOR: Redeliver.Operator
OIDC_PUBLISHER: Redeliver.Publisher
OIDC_ADMIN: Redeliver.Admin
```

**Use app roles rather than groups.** Groups work too, if you add a groups claim to the ID token and set `OIDC_ROLE_CLAIM` to `groups`. But Entra sends them as IDs, not names, and leaves them out for anyone in more than 200 groups. Redeliver then refuses that person, and says why.

With another provider, register the same redirect address. Redeliver uses the authorization code flow with PKCE, and asks for the scopes `openid` and `profile`. The provider must put the roles in the ID token.

- **Behind a proxy**, set [the headers above](#let-others-reach-it). Without them, Redeliver gives the provider the wrong address to return to, and the provider refuses it.
- **If several values match, the highest role applies.** Values must match exactly, including upper and lower case.
- **Someone without a matching value is refused.** The audit log records the attempt.
- **The role is read again at each sign-in**, and a session ends after 8 hours even if it is in use. So a change at the provider, or someone leaving, takes at most 8 hours to have an effect. To stop someone at once, [disable them](#manage-users).
- **People get a user of their own the first time they sign in**, named after their account. If that name is taken, a number is added, such as `david-2`. Nobody ever gets an existing password user's account.
- **Don't change `OIDC_AUTHORITY` or `OIDC_CLIENT_ID` without need.** People are recognised by the provider's address and its ID for them, and Entra gives each person another ID for each application. So everyone would become a new user.
- **Turning it on ends the sessions of password users who aren't Admins** when Redeliver starts. They can't sign in with their password any more, and get a new user when they use single sign-on. The old one stays in the list of users.
- **Turning it off lets every enabled password user sign in again**, with the password and role they had. People who came through the provider can't, and their sessions end when Redeliver starts. To turn it off, remove `OIDC_AUTHORITY`, `OIDC_CLIENT_ID` and `OIDC_CLIENT_SECRET`, and restart Redeliver.
- **If the provider is down**, Redeliver still starts, and Admins can still sign in with a password.
- **Signing out of Redeliver doesn't sign you out of the provider.**
- **If single sign-on fails**, Redeliver's log says why.

### Check that it is working

Docker checks the container by itself, and `docker ps` shows it as healthy or unhealthy. Docker on its own doesn't restart an unhealthy container, but Docker Swarm does. For Kubernetes and monitoring tools, two addresses answer without signing in, within 5 seconds:

| Address | Answers 200 | Otherwise |
|---|---|---|
| `/health/live` | Whenever Redeliver can answer, even without NATS or its database | No answer |
| `/health/ready` | When Redeliver can use both NATS, with JetStream, and its database | 503, and which one it can't use, such as `{"nats":false,"database":true}` |

- **For a Kubernetes liveness probe, use `/health/live`** on port 8080, so that Kubernetes restarts Redeliver if it hangs. Kubernetes doesn't use Docker's check.
- **Don't use `/health/ready` as a readiness probe.** While NATS or the database is down, Kubernetes would send nobody to Redeliver, and so hide the page that explains the problem. Use it in your monitoring, with a time limit of at least 5 seconds.
- **Docker's check needs Redeliver to listen on HTTP.** It follows `ASPNETCORE_HTTP_PORTS` and `ASPNETCORE_URLS` if you change them.
- **If you set `AllowedHosts`**, include `127.0.0.1` for Docker's check, and give a Kubernetes probe a `Host` header with one of your hosts. Otherwise Redeliver refuses them.

### Get alerts through Prometheus

Set `METRICS_PORT`, such as `METRICS_PORT=9464`, and Redeliver answers `/metrics` on that port in the Prometheus text format. It is off by default. In a container, Prometheus must be able to reach the port, for example over a Docker network that both are on.

**Don't expose this port publicly.** It needs no sign-in, because Prometheus can't use Redeliver's, and it shows the names of your streams and consumers. It serves nothing else, and never shows subjects, usernames or anything from a message.

| Metric | Type | Value |
|---|---|---|
| `redeliver_open_failures` | Gauge | How many failures are open, for each `stream` and `consumer`, as on the page. A consumer without any isn't listed. While they can't be read from the database, none are |
| `redeliver_captured_failures_total` | Counter | How many failures Redeliver has captured since it started, for each `stream` and `consumer` that has had any |
| `redeliver_last_captured_failure_timestamp_seconds` | Gauge | When Redeliver last captured a failure, for the same ones, in seconds since 1970 |
| `redeliver_capture_running` | Gauge | 1 while Redeliver captures new failures, otherwise 0 |
| `redeliver_nats_connected` | Gauge | 1 while Redeliver can use NATS, with JetStream, otherwise 0 |
| `redeliver_database_connected` | Gauge | 1 while Redeliver can use its database, otherwise 0 |

This Prometheus rule alerts you when a consumer has new failures, and stops 5 minutes after the last one:

```yaml
groups:
  - name: redeliver
    rules:
      - alert: NewFailures
        expr: time() - redeliver_last_captured_failure_timestamp_seconds < 300
        annotations:
          summary: "{{ $labels.consumer }} on {{ $labels.stream }} has new failures"
```

It uses the time and not the counter, because `increase` can't see a consumer's first failure, nor always one that is captured as Redeliver restarts.

**A restart of Redeliver ends the alert**, and a failure captured just before one can be missed, because the time is kept only while Redeliver runs. `redeliver_open_failures` still shows that failure, so alert on it too if you can't miss any.

### Read the log

`docker compose logs redeliver` shows Redeliver's log. It holds problems and a few milestones, such as the setup code, and nothing about requests that succeed.

- **When it starts, Redeliver waits 30 seconds for NATS and PostgreSQL** before it logs that it can't reach one, and why. Until then, the log only says what it is waiting for.
- **After that, it logs at once** when it loses either, and when it is connected again.
- **To log every request too**, set `Logging__LogLevel__Microsoft.AspNetCore=Information` on Redeliver.
- **To see each attempt to connect to NATS**, set `Logging__LogLevel__NATS=Debug`.
- **Keep the default level at `Information` until there is an Admin.** Setting `Logging__LogLevel__Default` to `Warning` hides the setup code.

### Settings

Redeliver needs **NATS 2.14 or later**, with JetStream on, and **PostgreSQL 16 or later** for its own data. Set these environment variables to use your own servers:

| Variable | Needed | Value |
|---|---|---|
| `NATS_URL` | Yes | The server's address, such as `nats://nats.example.com:4222`. It can hold a [username and password, or a token](#sign-in-to-nats) |
| `NATS_CREDS_FILE` | If your server uses credentials files | The path to the `.creds` file |
| `NATS_NKEY_FILE` | If your server uses NKeys | The path to a file with the user's seed, which starts with `SU`. It can't be set together with `NATS_CREDS_FILE` |
| `NATS_CA_FILE` | If a private authority signed your server's certificate | The path to that authority's certificate |
| `NATS_CERT_FILE`, `NATS_KEY_FILE` | If your server asks for a client certificate | The paths to the certificate and its private key. Set both or neither |
| `POSTGRES_CONNECTION_STRING` | Yes | Your database, such as `Host=db.example.com;Database=redeliver;Username=redeliver;Password=...` |
| `FAILURE_RETENTION_DAYS` | No | How many days failures and bulk replays are kept, 30 if not set |
| `AUDIT_RETENTION_DAYS` | No | How many days entries in the audit log are kept, 365 if not set. It doesn't depend on how long failures are kept |
| `ALLOWED_SUBJECTS` | No | The subjects that [edited](#edit-a-message-and-send-the-copy) and [new](#write-and-send-a-new-message) messages may be sent to, separated by commas, such as `orders.*,payments.>`. They can use NATS wildcards. None if not set, and then neither can be sent. It doesn't limit replays |
| `OIDC_AUTHORITY` | For [single sign-on](#let-people-sign-in-with-their-work-account) | Your identity provider's address. It must start with `https://`, unless the provider runs on `localhost` |
| `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` | For single sign-on | What the provider gave you for Redeliver. Set these and `OIDC_AUTHORITY`, or none of the three |
| `OIDC_VIEWER`, `OIDC_OPERATOR`, `OIDC_PUBLISHER`, `OIDC_ADMIN` | At least one, for single sign-on | The provider's values that give each role, separated by commas |
| `OIDC_ROLE_CLAIM` | No | The claim that holds those values, `roles` if not set |
| `METRICS_PORT` | No | The port to offer [metrics for Prometheus](#get-alerts-through-prometheus) on, such as `9464`. It can't be the page's own port. Metrics are off if not set |
| `COPY_STREAMS` | No | The work-queue and interest streams to [keep a copy](#keep-a-copy-of-a-stream) of, separated by commas, such as `ORDERS,PAYMENTS`. None if not set |
| `COPY_RETENTION_HOURS` | No | How many hours after a message was published its copy is kept, 24 if not set |
| `COPY_MAX_MB` | No | The most space each copy may use, in megabytes, 1024 if not set |

### Sign in to NATS

Use what your NATS server asks for: a username and password or a token in `NATS_URL`, or one or more of the files above.

| In `NATS_URL` | Write |
|---|---|
| A username and password | `nats://redeliver:s3cret@nats.example.com:4222` |
| A token | `nats://t0ken@nats.example.com:4222` |

- **Encode special characters** in a username, password or token, or Redeliver can't tell where it ends: `%40` for `@`, `%3A` for `:`, `%2F` for `/`, `%23` for `#`, `%3F` for `?`, `%2C` for `,` and `%25` for `%`. Neither the log nor the page ever shows what you put there.
- **If you name several servers**, separated by commas, put the username and password or the token in the first. Redeliver uses them for all, and doesn't start if a later one has different ones.
- **To send a password or token only over an encrypted connection**, start the address with `tls://`. With `nats://`, the connection is encrypted only if the server offers it.
- **With `NATS_CA_FILE`, or a client certificate, the connection is always encrypted**, and Redeliver refuses a server that doesn't support that. With `NATS_CA_FILE`, it trusts only certificates signed by that authority, for the name in `NATS_URL`.
- **Certificates and their keys must be in PEM format**, and the key can't have a password.
- **In a container**, mount the files and make sure the app's user (id 1654) can read them. After you change one, restart Redeliver.

### Which failures it captures

A message is listed when it reaches its consumer's delivery limit (`MaxDeliver`), or when a service terminates it. Redeliver learns this from announcements that NATS makes in each account, and holds them in a stream it creates, `REDELIVER_FAILURES`, until they are saved in its database. So failures that happen while Redeliver is down appear when it returns, but not those from before its first start.

- **Each failure keeps a copy of its message**, so it survives the original being removed.
- **Work-queue and interest streams** remove a message as soon as it is terminated, before Redeliver can copy it. The failure is still listed, as "message no longer available". To read and replay these too, [keep a copy](#keep-a-copy-of-a-stream) of the stream.
- **A rejected message can appear late.** When a service rejects a message (NAK) on its final attempt, NATS announces the failure only when the consumer next asks for messages.
- **Only one stream can record these announcements.** If you already have one, Redeliver names it on the page and doesn't capture failures until it is removed.
- **On a NATS cluster**, `REDELIVER_FAILURES` starts with one replica. Raise it with the NATS command line, and Redeliver keeps your change.

### Keep a copy of a stream

Work-queue and interest streams remove a message as soon as a service terminates it. If you name such a stream in `COPY_STREAMS`, Redeliver copies its messages as they arrive, so that a terminated one can still be read and replayed. It is off for every stream unless you name it.

**It affects the stream it copies**, so read this before you turn it on. We [tested it](docs/keep-a-copy.md) on a single server, not on a cluster.

- **It uses storage in NATS.** Each copy is a stream called `REDELIVER_COPY_` and the name of yours. It holds every message, not only those that fail, for 24 hours or until it reaches 1024 MB. When it is full, it drops the oldest.
- **NATS reserves that space at once**: the whole 1024 MB, or your `COPY_MAX_MB`, counts against the JetStream storage of your server and account as soon as the copy is created. If too little is left, NATS refuses the copy, and copies can leave too little for streams that you create later.
- **On a NATS cluster**, each copy starts with one replica. If its server goes down, copying stops, and your stream keeps every message until the server returns. Raise it with the NATS command line, and Redeliver keeps your change.
- **The time counts from when a message was published**, not from when it failed. If a message can wait or be retried for longer than that, raise `COPY_RETENTION_HOURS`. The same goes if Redeliver may be down for longer.
- **It adds a consumer to your stream**, called `JS_MIRROR_` and some letters. NATS creates it to fill the copy. On NATS 2.14 it counts towards the stream's `max_consumers`.
- **Your stream keeps handled messages for longer**: up to about 1,000 while messages keep arriving, and all of them if the copy stops. They count towards the storage that the stream uses.
- **Your services may get some messages twice.** That happens if a consumer is deleted and created again, or if NATS is killed, while the stream still holds messages they have handled.
- **A copy can miss messages** for up to about 20 seconds if someone deletes its consumer, and for a moment after you turn it on. NATS doesn't report it.
- **A failure can show the wrong message** if, while Redeliver isn't saving failures, its stream is created again more than once, or created again and then deleted. NATS doesn't say which of the streams the failure came from, and each numbers its messages from 1. Check the message before you replay it.

The **Streams** section shows, for each copy, how many messages it is behind, how much space it uses and how many messages your stream may be keeping for it. If a stream can't be copied, it says why, and everything else works as usual. Redeliver doesn't copy:

- **a stream with a limit on its messages or size** (`max_msgs`, `max_bytes` or `max_msgs_per_subject`). Handled messages could fill it, and it would then refuse new messages, or drop ones that your services haven't handled yet.
- **a stream with limits retention**, because it keeps terminated messages itself.

**To stop copying a stream**, take its name out of `COPY_STREAMS` and restart Redeliver. It deletes the copy, and NATS removes the consumer. First it saves the failures that need the copy, however long that takes. It then waits up to a minute for your stream to hold nothing for the copy. If a work-queue stream is too busy for that, up to about 1,000 handled messages can stay in it until NATS restarts, or more if the copy was behind. The page says how many. Do this before you uninstall Redeliver too, or the copies stay.

### Find and read a failed message

The page has three sections, **Streams**, **Failures** and **Message**. Open and minimise them as you like. Choosing a stream or consumer lists its failures, and choosing a failure shows its message. Each opens beside the last, or instead of it in a narrow window.

- **Streams counts the open failures** of each stream and consumer, whatever the list is filtered by. It leaves out those without any, unless you untick **With failures**, which lists every stream with its message count.
- **The address holds everything you see**: the stream and consumer, the filters, the page of the list, the open failure and which sections are open. Send it to someone, with **Copy link** or from the address bar, and they see the same after signing in.
- **The list shows open failures** unless you choose another status. You can also filter it by subject and time.
- **A subject filter accepts NATS wildcards**, such as `orders.*.created` and `orders.>`. It leaves out failures whose message is no longer available, because their subject isn't known.
- **Until** isn't included: until 10:00 ends just before 10:00.
- **New failures don't move the list.** A button such as **Show 3 new** adds them.
- **Step through the list** with the up and down buttons, or the <kbd>K</kbd> and <kbd>J</kbd> keys. The arrow keys do the same in the list. If you have changed a [copy to send](#edit-a-message-and-send-the-copy), the page asks before it opens another message.
- **The page shows at most the first 1 MB of a body**, and you can download all of it.

### See who would receive a message

**Receivers**, beside the message's body and headers, lists every stream that would store the message if it were sent again, and the consumers in it that would receive it. It includes streams that copy from others, as a source or a mirror, such as [Redeliver's own copies](#keep-a-copy-of-a-stream), and follows filters and renamed subjects.

- **It shows the streams and consumers as they are now**, not as they were when the message failed.
- **It can't show everyone.** Plain subscribers, receivers outside this NATS account or JetStream domain, and streams fed by another stream's `republish` setting are not listed.
- **It shows an error rather than an incomplete list**, such as when NATS can't describe a stream whose servers are down. A stream that renames subjects with a function other than `wildcard` and `partition` gives an error too.

### Replay a failed message

An Operator, Publisher or Admin can choose **Replay** above a failure's message. It shows the receivers, and sends nothing until you choose **Replay now**.

- **It goes to every consumer listed**, not only to the one that failed, so your services should be able to handle a message twice.
- **Success means JetStream confirmed it.** The page shows the new stream and sequence, and the failure becomes **Replayed**. Otherwise it stays as it was, and the page says why. If no confirmation arrives in time, the message may or may not have been stored, so look for it before you try again.
- **The original stays in its stream** if it is still there. A work queue can then hold both.
- **The body and subject are unchanged.** Headers that start with `Nats-` get an `Original-` prefix, such as `Original-Nats-Msg-Id`, because NATS would act on them again. If your service uses `Nats-Msg-Id` to spot duplicates, make it check `Original-Nats-Msg-Id` too.
- **Some subjects are always refused**: those that start with `$` or `_INBOX.`, and those stored by Redeliver's own stream.
- **Each replay is recorded** in the database with who, when, the failure, the subject and the result. If it can't be recorded, nothing is sent.

### Replay many failures at once

After an outage, an Operator, Publisher or Admin can send every failure that matches again in one go. Filter the list of open failures, and choose **Replay all** above it. The page shows how many will be sent, how many can't be because their message is no longer available, how many may already have been stored by an earlier attempt, and every stream and consumer that would receive any of them. Nothing is sent until you choose **Replay … now**.

- **You choose the rate**, from 1 to 50 messages a second, 10 unless you change it. It can be slower than that, but never faster.
- **The oldest failure is sent first**, and each one under the same rules as [a single replay](#replay-a-failed-message). One that fails stays open, and the rest carry on.
- **What is sent is fixed when you start.** Failures that match later aren't sent. If someone has replayed or reopened one that matches since the page counted them, nothing starts and the page counts again. One is skipped if, by its turn, someone has replayed, discarded or otherwise changed it, or it has expired.
- **It runs in the background**, also when the page is closed. Its own page counts what was sent, failed, was skipped and remains, and lists what needs a look, with the reason. **Bulk replays**, at the top of the page, lists all of them, newest first, for Viewers too.
- **Any Operator can cancel it.** Nothing more is sent after that, except a message that was already on its way, which is counted.
- **Only one runs at a time**, of at most 10,000 failures. If more match, narrow the filter.
- **It stops and shows as interrupted** if NATS doesn't answer for 5 messages in a row, if a replay can't be recorded, if the user who started or last resumed it is disabled, is no longer an Operator or can no longer use their password because of single sign-on, or if Redeliver stops. It never carries on by itself.
- **Any Operator can resume one that was interrupted**, unless another is running. It carries on at the same rate with what remains, and its counts carry on too. Nothing that was already sent, failed or wasn't confirmed is sent again. That includes a message that was on its way when Redeliver stopped, which is listed as one that may or may not have been stored. Those that failed are still open, so another bulk replay can include them. One that was cancelled or has finished can't be resumed.
- **Starting, resuming and cancelling are recorded** in the database with who, when and the filter, and so is each replay, under the name of whoever started it, or last resumed it. If the start or the resuming can't be recorded, nothing is sent.
- **Bulk replays are kept for as long as failures.**

### Edit a message and send the copy

A Publisher or Admin can choose **Edit and send** above a failure's message, or above any message they [browse](#browse-the-messages-in-a-stream), to correct its subject, headers or body. **Review** shows who would receive the copy, and nothing is sent until you choose **Send now**.

- **An administrator must first allow subjects**, with `ALLOWED_SUBJECTS`. Until then, nothing can be sent. The page shows the list, but only the configuration can change it.
- **Some subjects are always refused**, even if the list allows them: those that start with `$` or `_INBOX.`, and those stored by Redeliver's own streams.
- **What you don't change is sent byte for byte.** A body that isn't UTF-8 text, holds control characters or is over 1 MB can't be edited, but you can send it with another subject or other headers.
- **Headers that start with `Nats-`** get an `Original-` prefix, as in a replay. You can't add one that starts with `Nats-`, because NATS would act on it.
- **The page warns you** if the message was JSON and your version isn't valid JSON. You can still send it.
- **Success means JetStream confirmed it**, and the page shows the new stream and sequence. Otherwise it says why, and keeps what you typed. If no stream stores the subject, [nothing can confirm it](#send-to-a-subject-that-no-stream-stores).
- **If it came from a failure**, the failure becomes **Replayed** once JetStream has confirmed the copy. If someone else changed the failure first, nothing is sent.
- **The original isn't touched.** If it is still in its stream, it stays there.
- **Each copy is recorded** in the database with who, when, the subject, the failure or the original's stream and sequence, and the result, but never the body. If it can't be recorded, nothing is sent.

### Write and send a new message

A Publisher or Admin can choose **New message** at the top of the page to send a message that never existed, such as one that a service should have published but didn't. Enter a subject, headers if it needs any, and a body. **Review** shows who would receive it, and nothing is sent until you choose **Send now**.

- **It can go only where an edited copy can**: to the subjects in `ALLOWED_SUBJECTS`, except those that are always refused.
- **The body is sent as UTF-8, exactly as you typed it.** It can be empty. Line ends are sent as line feeds.
- **A message that is too large for your NATS server is refused**, and the page shows the limit. The headers count too.
- **A header that NATS can't carry is refused**, such as one with a space in its name. So is one that starts with `Nats-`, because NATS would act on it.
- **Success means JetStream confirmed it**, and the page shows the stream and sequence. Otherwise it says why, and keeps what you typed. If no stream stores the subject, [nothing can confirm it](#send-to-a-subject-that-no-stream-stores).
- **The page asks before you leave it** with something typed. If your session ends, what you typed is there again once you sign in, unless you close or reload the page, or use single sign-on. Redeliver doesn't save drafts.
- **Each new message is recorded** in the database with who, when, the subject and the result, but never the body. If it can't be recorded, nothing is sent.

### Send to a subject that no stream stores

Some services listen to a plain NATS subject, without a stream. An edited copy or a new message can go there too, but nothing can confirm that it was handled. **Review** warns you, and you have to tick **Send it without confirmation** before you can choose **Send now**.

| The page says | What happened |
|---|---|
| Nobody received the message | Nobody was listening, and NATS doesn't keep the message for later |
| Sent, but not confirmed | Somebody was listening. Redeliver can't tell whether they processed it |
| It may or may not have been sent | NATS didn't answer in time |

- **A failure stays open**, whatever the result, because nothing confirmed the copy. [Discard](#discard-a-failure) it if you know that it was handled.
- **If a stream starts or stops storing the subject** after you saw who would receive the message, nothing is sent, and the page shows the receivers again.
- **The message carries a reply address**, because that is how NATS tells Redeliver that nobody is listening. A service that answers requests may answer it. Redeliver ignores the answer.
- **The audit log tells these results apart.**
- **A replay to such a subject is refused.** To send the message anyway, edit a copy, and leave it as it is if nothing has to change.

### Discard a failure

If a failure doesn't need fixing, an Operator, Publisher or Admin can choose **Discard** above its message, and give a reason of up to 500 characters.

- **It leaves the list of open failures.** To find it again, filter the list by **Discarded**.
- **The original message isn't touched.** If it is still in its stream, it stays there.
- **You can change your mind.** **Reopen** puts a discarded failure back in the list of open ones.
- **It also works when the message is no longer available**, so failures that can't be replayed don't stay open.
- **If someone else changed the failure first**, the page says so and changes nothing.
- **Discarding and reopening are recorded** in the database with who, when, the failure and the reason. If that can't be recorded, the failure stays as it was. The page doesn't show the reason yet.

### Browse the messages in a stream

Choose a stream, then switch the middle section from **Failures** to **Messages**. To find a stream without failures, untick **With failures** first.

- **The newest messages come first**, 50 to a page. **Older** and **Newer** go through the rest. A page can be shorter if matching messages are hard to find.
- **Jump to** a sequence or a time to see the messages around it. If that message was deleted, you see the next one that exists.
- **New messages don't appear by themselves.** Choose **Newest** to see them.
- **Browsing changes nothing** in the stream or its consumers. Redeliver reads each message by its sequence, without a consumer.
- **Redeliver's own streams**, `REDELIVER_FAILURES` and those that start with `REDELIVER_COPY_`, can't be browsed.

### Manage users

An Admin can choose **Users** at the top of the page to give each teammate an account of their own, with one of these roles. Each can also do what the ones before it can:

| Role | Can also |
|---|---|
| Viewer | See failures and messages |
| Operator | Replay, one or many at once, and discard |
| Publisher | Edit messages and send the copies, and write and send new messages |
| Admin | Manage users and read the audit log |

- **You choose a temporary password** when you add a user or reset a password. Redeliver doesn't send it, so pass it on yourself. The user must change it before they can do anything else.
- **A new role applies at once**, even while the user is signed in.
- **While single sign-on is on, you can add only Admins**, because only they can use a password. An Admin with a password who is given another role is signed out at once and can't sign in again. The page warns you first.
- **Disabling a user or resetting their password signs them out everywhere.** Users can't be deleted, so that the record of what they did still makes sense.
- **There is always an Admin.** The last one who has a password and isn't disabled can't be disabled or given another role. Admins who use single sign-on don't count, because the provider can take their role away.
- **Users who sign in through [single sign-on](#let-people-sign-in-with-their-work-account)** appear after their first sign-in, and are marked. You can disable them, but their role and password are managed at the provider.
- **Upper and lower case are the same in usernames**, so there can't be both a `david` and a `David`.
- **Anyone who has a password can change it**, with **Change password** at the top of the page. That ends their other sessions. After 5 wrong attempts within 15 minutes, they must wait until those 15 minutes have passed.
- **Each change is recorded** in the database with who made it, when, whose account it was and what changed, but never a password. If a change can't be recorded, it isn't made.

### Read the audit log

An Admin can choose **Audit log** at the top of the page to see who did what, when, and with what result. It holds every replay, start, resumption and cancellation of a bulk replay, edited copy, new message, discard, reopening, sign-in, sign-out and change to a user, newest first. It leaves out the attempts to sign in that are refused because too many from the same network address have failed. Redeliver's own log names that address instead.

- **Filter it** by user, action and time. A user's entries include the changes that others made to their account. The address holds the filters, so you can send it to another Admin.
- **New entries don't appear by themselves.** Choose **Apply** to load them.
- **An entry links to its failure and its bulk replay** for as long as they are kept. After that, the entry still shows the failure's number and, for a replay or an edited copy, the subject.
- **"Result unknown"** means that Redeliver stopped, or lost its database, before it could save the result. An action that is still under way shows it too.
- **People who use single sign-on are marked**, whatever the entry is about. A sign-in of theirs that shows "Failed" is someone who tried a password. If someone who isn't a user yet is refused, the entry shows "Unknown username", and its details name their account.
- **"Unknown username"** otherwise means that no user has the username that was entered. Redeliver doesn't show what it was, because people sometimes type their password there. The database does hold it, until the entry is deleted.
- **It never shows passwords, setup codes or the bodies of messages.** It does show the reason someone gave for a discard, as they wrote it.
- **Entries are deleted after a year**, unless you set `AUDIT_RETENTION_DAYS`. Nobody can change or delete one in Redeliver.
- **It isn't tamper-proof.** Anyone with full access to the database can change it.

### NATS permissions

If you limit what Redeliver's NATS user may do, allow at least:

| Allow | Subjects |
|---|---|
| Publish | `$JS.API.INFO`, `$JS.API.STREAM.NAMES`, `$JS.API.STREAM.LIST`, `$JS.API.STREAM.INFO.*`, `$JS.API.STREAM.MSG.GET.*`, `$JS.API.STREAM.CREATE.REDELIVER_FAILURES`, `$JS.API.STREAM.UPDATE.REDELIVER_FAILURES`, `$JS.API.CONSUMER.LIST.*`, `$JS.API.CONSUMER.CREATE.REDELIVER_FAILURES.>`, `$JS.API.CONSUMER.MSG.NEXT.REDELIVER_FAILURES.redeliver`, `$JS.ACK.REDELIVER_FAILURES.>` |
| Publish, to copy ORDERS | `$JS.API.STREAM.CREATE.REDELIVER_COPY_ORDERS`, `$JS.API.STREAM.UPDATE.REDELIVER_COPY_ORDERS`, `$JS.API.STREAM.DELETE.REDELIVER_COPY_ORDERS`. The same for each other stream in `COPY_STREAMS`. Keep them until Redeliver has deleted the copy |
| Publish, to replay or to send edited copies and new messages | The subjects of the messages you want to replay, and those in `ALLOWED_SUBJECTS`, such as `orders.>`. Without this, NATS drops the message, and Redeliver can only say that it wasn't confirmed. If no stream stores the subject, it says that its user may not publish there |
| Subscribe | `_INBOX.>` |

### The database

Give Redeliver an empty database of its own, and a user that owns it:

```sql
CREATE ROLE redeliver LOGIN PASSWORD '...';
CREATE DATABASE redeliver OWNER redeliver;
```

Redeliver creates and upgrades its own tables when it starts, so its user must be able to create tables in the `public` schema. The owner can. It doesn't need to be a superuser.

- **Back up the database before you upgrade Redeliver.** An older version won't use a database that a newer one has upgraded, so going back means restoring that backup.
- **Protect it as you protect your messages.** It holds usernames and a record of who signed in, who replayed, edited, sent or discarded what, and who changed which user. Passwords and sessions are stored only as hashes, and nothing secret from the identity provider is stored. It also holds copies of the bodies of failed messages, which can contain personal data.

## Work on it

Before you open a PR, read [CONTRIBUTING.md](CONTRIBUTING.md). To report a vulnerability, read [SECURITY.md](SECURITY.md).

You need .NET 10, Node 22 (22.22.3 or later) and Docker. One command builds, lints and tests the server and the UI, and CI runs the same one:

```bash
./verify.sh
```

To run your own changes, this builds Redeliver from source and starts it next to both servers:

```bash
docker compose up --build
```

CI does the same, and checks that Redeliver connects to both without logging a problem, and that Docker shows its health correctly.

The tests start their own servers in containers, NATS 2.15 and PostgreSQL 19 unless you choose others:

```bash
NATS_VERSION=2.14 POSTGRES_VERSION=16 ./verify.sh
```

A few of them use the page in Chromium, which the first run downloads. When one fails, it saves a screenshot and prints where. In CI, you can download it from the run.

If you change how the page looks, take the screenshots in this README again. They use made-up data:

```bash
./screenshots.sh
```

To change the database, change `RedeliverDbContext` and add a migration. The app applies it when it next starts. The settings only need to look valid, because this doesn't contact either server:

```bash
dotnet tool restore
```

```bash
NATS_URL=nats://localhost:4222 POSTGRES_CONNECTION_STRING=Host=localhost dotnet ef migrations add <Name> --project src/Redeliver && dotnet format Redeliver.slnx
```

The server is in `src/`, the Angular UI in `ui/` and the tests in `tests/`. The server serves the built UI, so build the UI before running the server's tests on their own. [How the scenarios work](tests/Redeliver.Tests.Integration/Scenarios/README.md) explains the Reqnroll tests.

### PR titles and releases

A PR's title sets the version, so a check makes sure it follows [Conventional Commits](https://www.conventionalcommits.org/), such as `feat: add dark mode` or `fix(ui): show the whole subject`. Merging the PR publishes the version it calls for:

| Title | Version | After 0.2.3 | After 1.2.3 |
|---|---|---|---|
| `fix:` | Patch | 0.2.4 | 1.2.4 |
| `feat:` | Minor | 0.3.0 | 1.3.0 |
| Any type with `!`, such as `feat!:` or `chore(api)!:` | Major | 1.0.0 | 2.0.0 |
| `perf:`, `docs:`, `ci:`, `test:`, `chore:`, `refactor:`, `build:`, `style:`, `revert:` | None. It goes out with the next release | | |

- **A `BREAKING CHANGE: ...` line in a commit message** does the same as `!`, and the release notes show its text.
- **PRs are merged only by squashing**, because the squashed commit takes the PR's title, which sets the version.
- **If a release fails**, run its failed jobs again in GitHub Actions. That finishes the same version.

The rules and steps are in [.github/release](.github/release). Its `project` folder holds everything that only Redeliver needs.

## Licence

[Apache 2.0](LICENSE)

NATS™ is a trademark of The Linux Foundation. Redeliver is an independent project, not affiliated with or endorsed by The Linux Foundation or the NATS project.
