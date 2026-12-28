# Checking Redeliver with Lightdash

We have run Redeliver next to [Lightdash](https://github.com/lightdash/lightdash), an app we didn't write, twice:

- **28 December 2026, 0.23.0:** [replaying failures](#replaying-failures). Replays recovered queries that Lightdash still had as waiting, for up to 3 minutes, and couldn't recover one that it had started.
- **24 December 2026, 0.1.0:** [capturing failures](#capturing-failures), before Redeliver could replay.

## Replaying failures

On 28 December 2026 we ran Redeliver 0.23.0 next to Lightdash 3.556.1 and replayed what failed. **Every replay reached Lightdash's worker. Lightdash then ran 7 of the 9 queries. It refused one that had already started and one that had waited longer than its limit.**

| What failed | Lightdash's status for the query | After the replay |
|---|---|---|
| The worker was killed with a query it had received but not started | `queued` | The query ran and returned its result |
| Lightdash's database was down, so the worker terminated the message | `queued` | The query ran and returned its result, once the database was back |
| The same, with 5 queries, replayed together in one bulk replay at 5 a second | `queued` | All 5 ran and returned their results |
| The same, with 1 query, replayed from Redeliver's page 3 minutes and 6 seconds after it was asked for | `queued` | Lightdash marked it `expired`, because its limit is 3 minutes, and terminated the message |
| The worker was killed in the middle of a query | `executing` | Lightdash skipped it "because status is executing" and terminated the message. The query stayed `executing` |

- **Lightdash decides whether a replay does anything.** Before it runs a query, it checks in its own database that the query is still waiting and isn't too old. That also stops a replay from running a query twice.
- **The queries that failed while the database was down could run only because it was still down when the worker gave up.** The worker first tries to mark such a query as `error` (`failUnclaimedQuery` in [`NatsWorker.ts`](https://github.com/lightdash/lightdash/blob/3.556.1/packages/backend/src/nats/NatsWorker.ts)). Here that failed too, so the query stayed `queued`. After a shorter outage the query could be marked `error`, and Lightdash would then skip a replay. We read this in the code and didn't try it.
- **"Replayed" means that JetStream stored the message**, not that the service handled it. Both refused replays show as **Replayed**, and each led to a new failure, "Terminated, no reason given".
- **The terminated messages could be replayed only because Redeliver kept a copy.** Lightdash's stream is a work queue, so we set `COPY_STREAMS=WAREHOUSE_QUERY_JOBS`. Before we did, a terminated message was listed as no longer available.
- **Redeliver listed all 11 failures**: the 9 we caused, and the 2 that came from refused replays.
- **Lightdash's stream and consumer settings didn't change**, with the copy on, after it was turned off, or after Redeliver was stopped. While it was on, the stream had one more consumer, which NATS creates to fill the copy. A query still completed after Redeliver was stopped.

### How this run differed

- **We built the image from the source of the `v0.23.0` tag** instead of pulling the published one, because the machine couldn't reach the server that holds it. It was an amd64 Linux machine, so Lightdash ran without emulation.
- **Lightdash was `lightdash/lightdash:3.556.1`**, digest `sha256:033488004c34726dc4a340249ad95124f496051231391c09f6fcd3bdea0250c3`. NATS was 2.15.4 and PostgreSQL 19.0, as before.
- **We made the failures happen at the right moment by pausing the worker.** A paused worker still receives a query, but doesn't start it.
- **We ran each case once.** We replayed the query that expired from Redeliver's page, and all the others through its API.

### Steps for the replays

Follow steps 1 to 5 [below](#steps), with the versions above. Sign in, and open <http://localhost:8080> to replay.

1. **Killed before it started.** Pause the worker, ask for a query, and kill the worker:

   ```bash
   docker compose pause lightdash-worker
   id=$(query 'select 2 as never_started')
   docker compose kill lightdash-worker
   ```

   When the failure appears, about 30 seconds later, start the worker with `docker compose up -d --no-deps lightdash-worker`. Replay the failure within 3 minutes of asking for the query, and check it with `result "$id"`.

2. **Killed in the middle.** Do the same without the pause, with `select pg_sleep(20)`, and kill the worker 6 seconds after `query` returns.

3. **Database down.** Add `COPY_STREAMS: WAREHOUSE_QUERY_JOBS` to Redeliver's `environment` and run `docker compose up -d redeliver`. Then:

   ```bash
   docker compose pause lightdash-worker
   id=$(query 'select 3 as db_was_down')
   docker compose stop -t 2 lightdash-db
   docker compose unpause lightdash-worker
   ```

   When the failure appears, run `docker compose start lightdash-db`, and replay it. For a bulk replay, ask for several queries before stopping the database. To see one expire, wait more than 3 minutes before replaying it.

4. **Settings.** Compare them while the copy is on. `diff` should print nothing:

   ```bash
   settings > with-copy.json
   diff before.json with-copy.json
   ```

   Then remove `COPY_STREAMS`, run `docker compose up -d redeliver`, and wait until `nats stream ls --all` no longer lists `REDELIVER_COPY_WAREHOUSE_QUERY_JOBS`. Compare them again in the same way.

5. Stop Redeliver, compare the settings once more and remove everything, as in steps 9 and 10 [below](#steps).

## Capturing failures

On 24 December 2026 we ran the published Redeliver 0.1.0 image next to Lightdash 3.554.0 on the same NATS server. **Redeliver captured every failure we caused, and Lightdash's stream and consumer settings didn't change.**

### Results

| Check | Result |
|---|---|
| A normal query completes through NATS | Yes. Redeliver listed nothing in the 40 seconds after it |
| The worker is killed during a query, then started again | One failure for each kill, for stream `WAREHOUSE_QUERY_JOBS` and consumer `worker-warehouse`, with 1 delivery. The first one's saved body was identical to the original |
| Lightdash terminates a message | Listed as "Message no longer available", with 1 delivery |
| A query completes after Redeliver is stopped | Yes |
| Lightdash's stream and consumer settings | Identical before Redeliver first started, while it ran and after it stopped |

Nothing differed from what we expected, but one open question was settled: we thought NATS might announce a killed query only when the restarted worker asked for messages. It announced it while the worker was still down.

#### How long each failure took to appear

| Failure | What happened (UTC) | Announced by NATS | Delay |
|---|---|---|---|
| 1. Worker killed, left down for 77 seconds | Killed 10:26:14 | 10:26:44.4 | 30 seconds |
| 2. Worker killed, started again at once | Killed 10:30:16 | 10:30:43.8 | 28 seconds |
| 3. Query expired in the queue | Terminated 10:34:43.2 | 10:34:43.2 | None |

- **The wait after a kill is Lightdash's, not Redeliver's.** Its consumer allows 30 seconds for an acknowledgement: `ack_wait` is 30000000000 nanoseconds in the settings we recorded. Lightdash's code renews that every 5 seconds while a query runs (`ACK_PROGRESS_INTERVAL_MS` in [`NatsWorker.ts`](https://github.com/lightdash/lightdash/blob/3.554.0/packages/backend/src/nats/NatsWorker.ts)). From those two numbers, we expect the announcement 25 to 30 seconds after a kill, and both measured delays fit.
- **Kill times are to the nearest second**, from `date` straight after the kill. Announcement times are NATS's own, which Redeliver lists as `announcedAt`.
- **Redeliver listed failures 1 and 3 within about a second** of the announcement. We asked for its list every half second, with `watch_failures` in the steps below. We didn't time failure 2, which was there when we next looked.

### Versions

| Part | Version |
|---|---|
| Redeliver | `ghcr.io/davidsho/redeliver:0.1.0`, digest `sha256:dd05641f33bcdeac5eb0ec6b1665d4e0f4fa741be06c3352372cb54c90310d64`, arm64 |
| Lightdash | `lightdash/lightdash:3.554.0`, digest `sha256:cfba327a73258265dd14e948b947ea33c7150c603cb23404cb830615827ec2ce`, amd64 under emulation, no licence key |
| NATS | 2.15.4 (`nats:2.15`) |
| Redeliver's database | PostgreSQL 19.0 (`postgres:19-alpine`) |
| Lightdash's database | `pgvector/pgvector:pg15` |
| Lightdash's file storage | `coollabsio/minio@sha256:69b55a1c1c5dc285ce04db96689f5b2102317fc77a50680a1874ca6efd1c87f9` |
| NATS command line | 0.5.1 (`natsio/nats-box@sha256:5162fca0f56ebe6f78e612e1ded143ce978e088393476033020e6251358dba6f`) |
| Machine | Apple Silicon Mac, macOS 27.0, Docker 29.8.0 |

The Redeliver image wasn't a local build: its ID, `496052e071e6…`, is the one the registry gives for 0.1.0 on arm64.

### Steps

You need Docker, `curl` and `jq`. The passwords are only for this check.

1. Save this as `compose.yaml` in an empty folder:

   ```yaml
   name: lightdash-check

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
       image: ghcr.io/davidsho/redeliver:0.1.0
       environment:
         NATS_URL: nats://nats:4222
         POSTGRES_CONNECTION_STRING: Host=postgres;Database=redeliver;Username=redeliver;Password=redeliver
       ports:
         - "127.0.0.1:8080:8080"
       depends_on:
         - nats
         - postgres

     lightdash: &lightdash
       image: lightdash/lightdash:3.554.0
       platform: linux/amd64
       environment:
         PGHOST: lightdash-db
         PGPORT: 5432
         PGUSER: postgres
         PGPASSWORD: password
         PGDATABASE: postgres
         LIGHTDASH_SECRET: only for this check
         SITE_URL: http://localhost:8081
         PORT: 8080
         SECURE_COOKIES: "false"
         RUDDERSTACK_ANALYTICS_DISABLED: "true"
         NATS_ENABLED: "true"
         NATS_URL: nats://nats:4222
         S3_ENDPOINT: http://minio:9000
         S3_REGION: us-east-1
         S3_BUCKET: default
         S3_ACCESS_KEY: minioadmin
         S3_SECRET_KEY: minioadmin
         S3_FORCE_PATH_STYLE: "true"
       ports:
         - "127.0.0.1:8081:8080"
       depends_on:
         - nats
         - lightdash-db
         - minio

     lightdash-worker:
       <<: *lightdash
       command: ["node", "dist/natsWorker.js", "--stream", "warehouse"]
       ports: []

     lightdash-db:
       image: pgvector/pgvector:pg15
       environment:
         POSTGRES_PASSWORD: password

     minio:
       image: coollabsio/minio@sha256:69b55a1c1c5dc285ce04db96689f5b2102317fc77a50680a1874ca6efd1c87f9
       entrypoint: ["sh", "-c", "mkdir -p /data/default && exec minio server /data"]
       environment:
         MINIO_ROOT_USER: minioadmin
         MINIO_ROOT_PASSWORD: minioadmin

     nats-box:
       image: natsio/nats-box@sha256:5162fca0f56ebe6f78e612e1ded143ce978e088393476033020e6251358dba6f
       command: ["sleep", "infinity"]
       environment:
         NATS_URL: nats://nats:4222

   volumes:
     nats-data:
     postgres-data:
   ```

2. In that folder, in `bash`, define these:

   ```bash
   nats() { docker compose exec -T nats-box nats "$@"; }
   lightdash() { curl -s -b lightdash.jar -c lightdash.jar -X "$1" -H 'content-type: application/json' "http://localhost:8081$2" ${3:+-d "$3"}; }
   query() { lightdash POST "/api/v2/projects/$project/query/sql" "$(jq -n --arg sql "$1" '{sql: $sql, limit: 10}')" | jq -r .results.queryUuid; }
   result() { lightdash GET "/api/v2/projects/$project/query/$1" | jq -c '.results | {status, error, rows}'; }
   settings() {
     nats stream info WAREHOUSE_QUERY_JOBS --json | jq -S '{config, created}'
     nats consumer info WAREHOUSE_QUERY_JOBS worker-warehouse --json | jq -S '{config, created}'
   }
   redeliver() { curl -s -b redeliver.jar -c redeliver.jar -X "$1" -H 'content-type: application/json' "http://localhost:8080$2" ${3:+-d "$3"}; }
   # Prints the time and the whole list whenever the list changes.
   watch_failures() {
     local previous= current
     while true; do
       current=$(redeliver GET /api/failures | jq -c '.failures')
       [ "$current" = "$previous" ] || echo "$(date -u +%T) $current"
       previous=$current
       sleep 0.5
     done
   }
   ```

3. Start everything except Redeliver and the worker:

   ```bash
   docker compose up -d nats lightdash-db minio nats-box lightdash
   ```

   Once `curl http://localhost:8081/api/v1/health` answers, start the worker:

   ```bash
   docker compose up -d --no-deps lightdash-worker
   ```

4. Create a Lightdash user, organisation and project. The project has no dbt models and queries Lightdash's own database:

   ```bash
   lightdash POST /api/v1/user '{"firstName":"Test","lastName":"Admin","email":"admin@example.com","password":"lightdash-check-1"}'
   lightdash POST /api/v1/login '{"email":"admin@example.com","password":"lightdash-check-1"}'
   lightdash PUT /api/v1/org '{"name":"Check"}'
   project=$(lightdash POST /api/v1/org/projects '{"name":"Check","type":"DEFAULT","dbtVersion":"v1.11","dbtConnection":{"type":"none"},"warehouseConnection":{"type":"postgres","host":"lightdash-db","port":5432,"user":"postgres","password":"password","dbname":"postgres","schema":"public","sslmode":"disable"}}' | jq -r .results.project.projectUuid)
   ```

5. Record the settings, then start Redeliver. Create its Admin at <http://localhost:8080> as the [README](../README.md#create-the-first-admin) says:

   ```bash
   settings > before.json
   docker compose up -d redeliver
   ```

   Sign in with the username and password you chose, and leave `watch_failures` running in a second terminal, in the same folder and with the same functions:

   ```bash
   redeliver POST /api/session '{"username":"...","password":"..."}'
   watch_failures
   ```

6. **Normal query.** Run it, and check that Redeliver lists nothing:

   ```bash
   result "$(query 'select 42 as answer')"
   ```

   If its status isn't `ready` yet, ask for the result again.

7. **Killed query.** Lightdash runs the SQL twice, for 120 seconds each time: first itself, to find the columns, and then in the worker, from the queue. `query` returns after the first run, just as the worker starts the second, so killing the worker 10 seconds later stops it in the middle:

   ```bash
   query 'select pg_sleep(120)'
   sleep 10
   docker compose kill lightdash-worker
   date -u +%T
   ```

   Wait for the failure to appear, then start the worker with `docker compose up -d --no-deps lightdash-worker`. Do it again, starting the worker straight after killing it.

8. **Terminated message.** Leave a query in the queue for longer than Lightdash's limit, 3 minutes by default, then start the worker, which terminates it:

   ```bash
   docker compose stop lightdash-worker
   query 'select 7 as late'
   sleep 190
   docker compose up -d --no-deps lightdash-worker
   ```

9. **Without Redeliver.** Stop it, query again, and compare the settings. `diff` should print nothing:

   ```bash
   docker compose stop redeliver
   result "$(query 'select 43 as answer')"
   settings > after.json
   diff before.json after.json
   ```

10. Remove everything with `docker compose down --volumes`.

We sent the queries over HTTP, to the address that takes SQL queries, rather than typing them into Lightdash's page.

### What Redeliver showed

| Time | Subject | Sequence | Deliveries | What happened | Status |
|---|---|---|---|---|---|
| 10:34:43 | *Message no longer available* | 4 | 1 | Terminated | Open |
| 10:30:43 | `warehouse.query.jobs` | 3 | 1 | Reached the delivery limit | Open |
| 10:26:44 | `warehouse.query.jobs` | 2 | 1 | Reached the delivery limit | Open |

Opening a killed query showed no headers and a JSON body of 936 bytes, with the job's ID and the query's ID but not its SQL. Opening the terminated one said "It was removed from its stream before Redeliver could copy it, so its subject, headers and body can't be shown."

### Confusing or wrong

This is what we found in 0.1.0. By 0.23.0, items 2 to 5 were fixed, and the page for a replay says that the original stays in its stream (item 8). We haven't checked items 1 and 6 again.

In Redeliver:

1. **The list is cut off in a window 1024 pixels wide.** "What happened" is cut and "Status" is out of sight.
2. **A normal first start looks broken in the log.** PostgreSQL wasn't ready yet, so Redeliver logged "can't use its database: NotAvailable (PostgreSQL version: (null))" with a stack trace, although it connected moments later. It also logged `Error: libgssapi_krb5.so.2: cannot open shared object file` and two warnings about how keys are stored. None of them needed action.
3. **Every request is logged in 8 or more lines**, which buries the messages that matter.
4. **"Terminated" doesn't say why.** Lightdash gives NATS no reason, but the page doesn't say that none was given.
5. **"Reached the delivery limit" with 1 delivery is hard to interpret.** It doesn't say that the limit was 1, or that the message was never acknowledged, which is what points to a crashed worker.
6. **Dates are in American format**, such as "Dec 24, 2026", while the filter's date fields follow the browser, here `dd/mm/yyyy`.

In Lightdash, which matters for replay:

7. **Replaying a query that was killed part way doesn't run it.** Lightdash still showed the first one as "executing" 10 minutes after the kill, and it runs only queries that are still waiting. We read this in the code, and [the later run](#replaying-failures) confirmed it.
8. **Killed queries stay in Lightdash's stream.** Both were still there at the end, 10 minutes after the first kill. Redeliver doesn't mention that an original is still in its stream.
