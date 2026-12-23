# Redeliver for NATS

A self-hosted web tool for finding, fixing and replaying messages in NATS JetStream.

**Status:** early development. So far it only shows whether it can reach NATS.

Redeliver will show the messages your consumers failed to process and let you send them again, without changes to your services. It doesn't manage servers, streams or consumers.

## Run it

You need Docker. This builds Redeliver and starts it next to a NATS server with JetStream:

```bash
docker compose up --build
```

Then open <http://localhost:8080>. Only your own machine can reach it, because Redeliver has no sign-in yet.

### Settings

Redeliver needs **NATS 2.14 or later**, with JetStream on. Set these environment variables to use your own server:

| Variable | Needed | Value |
|---|---|---|
| `NATS_URL` | Yes | The server's address, such as `nats://nats.example.com:4222` |
| `NATS_CREDS_FILE` | If your server uses credentials files | The path to the `.creds` file. In a container, mount the file and make sure the app's user (id 1654) can read it |

## Work on it

You need .NET 10, Node 22 (22.22.3 or later) and Docker. One command builds, lints and tests the server and the UI, and CI runs the same one:

```bash
./verify.sh
```

The tests start their own NATS servers in containers, version 2.15 unless you choose another:

```bash
NATS_VERSION=2.14 ./verify.sh
```

The server is in `src/`, the Angular UI in `ui/` and the tests in `tests/`. The server serves the built UI, so build the UI before running the server's tests on their own. [How the scenarios work](tests/Redeliver.Tests.Integration/Scenarios/README.md) explains the Reqnroll tests.

## Licence

[Apache 2.0](LICENSE)

NATS™ is a trademark of The Linux Foundation. Redeliver is an independent project, not affiliated with or endorsed by The Linux Foundation or the NATS project.
