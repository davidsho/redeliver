# Checking Redeliver with Lightdash

On 24 December 2026 we ran the published Redeliver 0.1.0 image next to [Lightdash](https://github.com/lightdash/lightdash) 3.554.0, an app we didn't write, on the same NATS server. **Redeliver captured every failure we caused, and Lightdash's stream and consumer settings didn't change.**

## Results

| Check | Result |
|---|---|
| A normal query completes through NATS | Yes. Redeliver listed nothing in the 40 seconds after it |
| The worker is killed during a query, then started again | One failure for each kill, for stream `WAREHOUSE_QUERY_JOBS` and consumer `worker-warehouse`, with 1 delivery. The first one's saved body was identical to the original |
| Lightdash terminates a message | Listed as "Message no longer available", with 1 delivery |
| A query completes after Redeliver is stopped | Yes |
| Lightdash's stream and consumer settings | Identical before Redeliver first started, while it ran and after it stopped |

Nothing differed from what we expected, but one open question was settled: we thought NATS might announce a killed query only when the restarted worker asked for messages. It announced it while the worker was still down.

### How long each failure took to appear

| Failure | What happened (UTC) | Announced by NATS | Delay |
|---|---|---|---|
| 1. Worker killed, left down for 77 seconds | Killed 10:26:14 | 10:26:44.4 | 30 seconds |
| 2. Worker killed, started again at once | Killed 10:30:16 | 10:30:43.8 | 28 seconds |
| 3. Query expired in the queue | Terminated 10:34:43.2 | 10:34:43.2 | None |

- **The wait after a kill is Lightdash's, not Redeliver's.** Its consumer allows 30 seconds for an acknowledgement, and a running query renews that every 5 seconds. So a killed query is announced 25 to 30 seconds after the kill.
- **Redeliver listed failures 1 and 3 within about a second** of the announcement. We asked for its list every half second. We didn't time failure 2, which was there when we next looked.

## Versions

| Part | Version |
|---|---|
| Redeliver | `ghcr.io/davidsho/redeliver:0.1.0`, digest `sha256:dd05641f33bcdeac5eb0ec6b1665d4e0f4fa741be06c3352372cb54c90310d64`, arm64 |
| Lightdash | `lightdash/lightdash:3.554.0`, digest `sha256:cfba327a73258265dd14e948b947ea33c7150c603cb23404cb830615827ec2ce`, amd64 under emulation, no licence key |
| NATS | 2.15.4 (`nats:2.15`) |
| Redeliver's database | PostgreSQL 19.0 (`postgres:19-alpine`) |
| Lightdash's database | `pgvector/pgvector:pg15` |
| Machine | Apple Silicon Mac, macOS 27.0, Docker 29.8.0 |

The Redeliver image wasn't a local build: its ID, `496052e071e6…`, is the one the registry gives for 0.1.0 on arm64.

## Steps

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
       image: coollabsio/minio:latest
       entrypoint: ["sh", "-c", "mkdir -p /data/default && exec minio server /data"]
       environment:
         MINIO_ROOT_USER: minioadmin
         MINIO_ROOT_PASSWORD: minioadmin

     nats-box:
       image: natsio/nats-box:latest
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

6. **Normal query.** Run it, and check that Redeliver lists nothing:

   ```bash
   result "$(query 'select 42 as answer')"
   ```

   If its status isn't `ready` yet, ask for the result again.

7. **Killed query.** `query` returns only after 120 seconds, because Lightdash first runs the SQL itself to find its columns, then queues it. Kill the worker within the next 120 seconds:

   ```bash
   query 'select pg_sleep(120)'
   sleep 10
   docker compose kill lightdash-worker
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

## What Redeliver showed

| Time | Subject | Sequence | Deliveries | What happened | Status |
|---|---|---|---|---|---|
| 10:34:43 | *Message no longer available* | 4 | 1 | Terminated | Open |
| 10:30:43 | `warehouse.query.jobs` | 3 | 1 | Reached the delivery limit | Open |
| 10:26:44 | `warehouse.query.jobs` | 2 | 1 | Reached the delivery limit | Open |

Opening a killed query showed no headers and a JSON body of 936 bytes, with the job's ID and the query's ID but not its SQL. Opening the terminated one said "It was removed from its stream before Redeliver could copy it, so its subject, headers and body can't be shown."

## Confusing or wrong

In Redeliver:

1. **The list is cut off in a window 1024 pixels wide.** "What happened" is cut and "Status" is out of sight.
2. **A normal first start looks broken in the log.** PostgreSQL wasn't ready yet, so Redeliver logged "can't use its database: NotAvailable (PostgreSQL version: (null))" with a stack trace, although it connected moments later. It also logged `Error: libgssapi_krb5.so.2: cannot open shared object file` and two warnings about how keys are stored. None of them needed action.
3. **Every request is logged in 8 or more lines**, which buries the messages that matter.
4. **"Terminated" doesn't say why.** Lightdash gives NATS no reason, but the page doesn't say that none was given.
5. **"Reached the delivery limit" with 1 delivery is hard to interpret.** It doesn't say that the limit was 1, or that the message was never acknowledged, which is what points to a crashed worker.
6. **Dates are in American format**, such as "Dec 24, 2026", while the filter's date fields follow the browser, here `dd/mm/yyyy`.

In Lightdash, which matters for replay:

7. **Replaying a killed query probably won't run it.** Lightdash still showed the first one as "executing" 10 minutes after the kill. Its code runs only jobs that are still waiting and terminates others, so a replay should lead to a new failure, "Terminated". We read this in the code and haven't tried it, because replay doesn't exist yet.
8. **Killed queries stay in Lightdash's stream.** Both were still there at the end, 10 minutes after the first kill. Redeliver doesn't mention that an original is still in its stream.
