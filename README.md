# Redeliver for NATS

A self-hosted web tool for finding, fixing and replaying messages in NATS JetStream.

**Status:** early development. So far you can sign in, and see whether it can reach NATS and its database.

Redeliver will show the messages your consumers failed to process and let you send them again, without changes to your services. It doesn't manage servers, streams or consumers.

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

### The database

Give Redeliver an empty database of its own, and a user that owns it:

```sql
CREATE ROLE redeliver LOGIN PASSWORD '...';
CREATE DATABASE redeliver OWNER redeliver;
```

Redeliver creates and upgrades its own tables when it starts, so its user must be able to create tables in the `public` schema. The owner can. It doesn't need to be a superuser.

- **Back up the database before you upgrade Redeliver.** An older version won't use a database that a newer one has upgraded, so going back means restoring that backup.
- **Protect it as you protect your messages.** It holds usernames and a record of who signed in. Passwords and sessions are stored only as hashes. It will also hold copies of the bodies of failed messages, which can contain personal data.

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
