# Redeliver for NATS

A self-hosted web tool for finding, fixing and replaying messages in NATS JetStream.

**Status:** early development. So far you can sign in, find a failed message and read it, and see whether it can reach NATS and its database.

Redeliver shows the messages your consumers failed to process, without changes to your services. It will also let you send them again. It doesn't manage servers, streams or consumers.

## Run it

You need Docker. This builds Redeliver and starts it next to PostgreSQL and a NATS server with JetStream:

```bash
docker compose up --build
```

Then open <http://localhost:8080>. Only your own machine can reach it, because passwords would otherwise cross the network unencrypted.

### Create the first Admin

There is no default password. Until there is an Admin, Redeliver logs a new one-time setup code each time it starts. Find the latest one, and enter it on the page with the username and password you want:

```bash
docker compose logs redeliver | grep "setup code"
```

- Passwords need at least 12 characters.
- After 5 failed attempts for a username within 15 minutes, nobody can sign in with it until those 15 minutes have passed.
- A session ends after 8 hours without use.

### Let others reach it

Put Redeliver behind a proxy that serves HTTPS and passes on the original `Host` and `X-Forwarded-Proto` headers. Set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, so that browsers send the session cookie only over HTTPS, and make sure Redeliver can be reached only through the proxy.

### Settings

Redeliver needs **NATS 2.14 or later**, with JetStream on, and **PostgreSQL 16 or later** for its own data. Set these environment variables to use your own servers:

| Variable | Needed | Value |
|---|---|---|
| `NATS_URL` | Yes | The server's address, such as `nats://nats.example.com:4222` |
| `NATS_CREDS_FILE` | If your server uses credentials files | The path to the `.creds` file. In a container, mount the file and make sure the app's user (id 1654) can read it |
| `POSTGRES_CONNECTION_STRING` | Yes | Your database, such as `Host=db.example.com;Database=redeliver;Username=redeliver;Password=...` |
| `FAILURE_RETENTION_DAYS` | No | How many days failures are kept, 30 if not set |

### Which failures it captures

A message is listed when it reaches its consumer's delivery limit (`MaxDeliver`), or when a service terminates it. Redeliver learns this from announcements that NATS makes in each account, and holds them in a stream it creates, `REDELIVER_FAILURES`, until they are saved in its database. So failures that happen while Redeliver is down appear when it returns, but not those from before its first start.

- **Each failure keeps a copy of its message**, so it survives the original being removed.
- **Work-queue and interest streams** remove a message as soon as it is terminated, before Redeliver can copy it. The failure is still listed, as "message no longer available".
- **A rejected message can appear late.** When a service rejects a message (NAK) on its final attempt, NATS announces the failure only when the consumer next asks for messages.
- **Only one stream can record these announcements.** If you already have one, Redeliver names it on the page and doesn't capture failures until it is removed.
- **On a NATS cluster**, `REDELIVER_FAILURES` starts with one replica. Raise it with the NATS command line, and Redeliver keeps your change.

### Find and read a failed message

The page has two sections, **Failures** and **Message**. Open and minimise them as you like. Choosing a failure shows its message beside the list, or instead of it in a narrow window.

- **The address holds everything you see**: the filters, the page of the list, the open failure and which sections are open. Send it to someone, with **Copy link** or from the address bar, and they see the same after signing in.
- **The list shows open failures** unless you choose another status. You can also filter it by stream, consumer, subject and time.
- **A subject filter accepts NATS wildcards**, such as `orders.*.created` and `orders.>`. It leaves out failures whose message is no longer available, because their subject isn't known.
- **Until** isn't included: until 10:00 ends just before 10:00.
- **New failures don't move the list.** A button such as **Show 3 new** adds them.
- **Step through the list** with the up and down buttons, or the <kbd>K</kbd> and <kbd>J</kbd> keys. The arrow keys do the same in the list.
- **The page shows at most the first 1 MB of a body**, and you can download all of it.

### NATS permissions

If you limit what Redeliver's NATS user may do, allow at least:

| Allow | Subjects |
|---|---|
| Publish | `$JS.API.INFO`, `$JS.API.STREAM.NAMES`, `$JS.API.STREAM.INFO.*`, `$JS.API.STREAM.MSG.GET.*`, `$JS.API.STREAM.CREATE.REDELIVER_FAILURES`, `$JS.API.STREAM.UPDATE.REDELIVER_FAILURES`, `$JS.API.CONSUMER.CREATE.REDELIVER_FAILURES.>`, `$JS.API.CONSUMER.MSG.NEXT.REDELIVER_FAILURES.redeliver`, `$JS.ACK.REDELIVER_FAILURES.>` |
| Subscribe | `_INBOX.>` |

### The database

Give Redeliver an empty database of its own, and a user that owns it:

```sql
CREATE ROLE redeliver LOGIN PASSWORD '...';
CREATE DATABASE redeliver OWNER redeliver;
```

Redeliver creates and upgrades its own tables when it starts, so its user must be able to create tables in the `public` schema. The owner can. It doesn't need to be a superuser.

- **Back up the database before you upgrade Redeliver.** An older version won't use a database that a newer one has upgraded, so going back means restoring that backup.
- **Protect it as you protect your messages.** It holds usernames and a record of who signed in. Passwords and sessions are stored only as hashes. It also holds copies of the bodies of failed messages, which can contain personal data.

## Work on it

You need .NET 10, Node 22 (22.22.3 or later) and Docker. One command builds, lints and tests the server and the UI, and CI runs the same one:

```bash
./verify.sh
```

CI also builds the container image, starts `compose.yaml` and checks that Redeliver connects to both servers.

The tests start their own servers in containers, NATS 2.15 and PostgreSQL 19 unless you choose others:

```bash
NATS_VERSION=2.14 POSTGRES_VERSION=16 ./verify.sh
```

To change the database, change `RedeliverDbContext` and add a migration. The app applies it when it next starts. The settings only need to look valid, because this doesn't contact either server:

```bash
dotnet tool restore
```

```bash
NATS_URL=nats://localhost:4222 POSTGRES_CONNECTION_STRING=Host=localhost dotnet ef migrations add <Name> --project src/Redeliver && dotnet format Redeliver.slnx
```

The server is in `src/`, the Angular UI in `ui/` and the tests in `tests/`. The server serves the built UI, so build the UI before running the server's tests on their own. [How the scenarios work](tests/Redeliver.Tests.Integration/Scenarios/README.md) explains the Reqnroll tests.

## Licence

[Apache 2.0](LICENSE)

NATS™ is a trademark of The Linux Foundation. Redeliver is an independent project, not affiliated with or endorsed by The Linux Foundation or the NATS project.
