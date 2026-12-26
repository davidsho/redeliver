# Redeliver for NATS

## Goal

An open-source, self-hosted web tool for finding, fixing and replaying messages in NATS JetStream. A team can see what failed and send it again, without changing their services.

## Out of scope for 1.0

- Managing servers, streams or consumers
- Deleting messages from users' streams
- More than one environment or NATS account per installation
- More than one running copy of the app
- Per-stream permissions
- Bulk editing, searching message contents, and built-in alerts

## Acceptance criteria

### Stage 1: capture, inspect, replay

1. A message that hits its delivery limit or is terminated appears as a failure with its stream, consumer, sequence, delivery count, time and any termination reason. No service, stream or consumer needs changing.
2. Failures announced while the app is stopped or its database is down appear once both are running again. Failures from before the app's first start do not.
3. The failure keeps its own copy of the message, which survives the original being removed. Failures are kept for 30 days by default, configurable.
4. If the message was gone before it could be copied, the failure is still listed, marked "message no longer available", and can't be replayed.
5. An administrator can turn on "keep a copy" for a stream in configuration. Terminated messages from that stream can then be read and replayed, even in work-queue and interest streams. It is off by default. The docs explain its storage cost, the extra consumer it adds and the [limits we found](docs/keep-a-copy.md): the stream keeps handled messages for longer, and some may reach the app twice. A stream with a limit on its messages or size can't be copied, because the copy could block publishing or make the stream drop unhandled messages. Copies are kept for 24 hours after a message was published by default, configurable, with a configurable size limit.
6. If another stream already records NATS failure announcements, the app says which one and that capture isn't running.
7. Failures can be filtered by stream, consumer, subject, time and status (open, replayed, discarded).
8. A Viewer can browse messages in any stream, with headers and body, without affecting its consumers.
9. Before a replay, the user sees the streams and consumers that will receive it, including streams that copy from others, and a note that receivers outside this NATS account can't be shown.
10. A replay sends the original body to the original subject. It reports success only once JetStream confirms storage, and shows the resulting stream and sequence. Otherwise the failure stays open and shows the error.
11. A replay or edited copy keeps every header. Those starting with `Nats-` are renamed with an `Original-` prefix, such as `Original-Nats-Msg-Id`, and all others are unchanged. If the `Original-` header already exists from an earlier replay, its value is kept.
12. Discarding marks the failure as discarded. The original message is not touched.
13. Subjects starting with `$` or `_INBOX.`, and the app's own streams, must be refused for every kind of send.
14. Every replay, discard, publish, sign-in and user change is recorded with who, what, when and the result. The attempt is recorded before the action, and its result afterwards. If the attempt can't be recorded, the action must not happen. If the app stops in between, the result is shown as unknown. Sign-in and setup attempts refused because too many from the same address have failed are not recorded one by one. The app's log says once when it starts refusing an address.
15. On first start, a one-time code in the container log creates the first Admin. There is no default password.
16. The server checks the role on every request. Each role includes the one before it:

| Role | Can also |
|---|---|
| Viewer | See failures and messages |
| Operator | Replay and discard |
| Publisher | Edit and publish |
| Admin | Manage users and read the audit log |

### Stage 2: edit and publish

17. A Publisher can edit and send a copy of any message, or write a new one, with the preview from criterion 9. Once JetStream confirms an edited copy of a failure's message, the failure becomes replayed.
18. Edited and new messages can go only to subjects on the allow list, which is empty by default and set only in configuration.
19. Sending to a subject that no stream stores shows a warning first that delivery can't be confirmed. If nobody is listening, the result says so.

### Stage 3: SSO

20. Users can sign in through an OpenID Connect provider, tested with Entra. Roles come from the provider's groups or roles, and someone with no match is refused. People are recognised by the provider's own ID for them, never by a name that matches an existing user, and their role is read again at each sign-in, so it can't be changed in Redeliver. A session started through the provider ends 8 hours after sign-in, even if it is in use.
    - While this is on, only Admins can sign in with a password, and password sessions of anyone else stop working.
    - The last enabled Admin with a password can't be disabled or given another role.

### Stage 4: bulk replay

21. An Operator can replay a filtered set of open failures as a background job with a rate limit, oldest first and one job at a time. The set is fixed when the job starts. It shows sent, failed, skipped and remaining counts, and can be cancelled.
    - Before it starts, the user sees how many failures will be sent, how many can't be because their message is no longer available, and every stream and consumer that would receive any of them.
    - A failure is skipped if, by its turn, someone has replayed, discarded or otherwise changed it, or it has expired.
22. If the app restarts mid-job, the job shows as interrupted and can be resumed or cancelled. It must not resume by itself, and doesn't stop another job from starting. A message that was on its way when the app stopped is listed as one that may or may not have been sent, and resuming doesn't send it again.

### Releases

23. Merging a PR that calls for a new version, by criterion 24, publishes it with no manual step: a container image for amd64 and arm64, and a GitHub release listing what changed. Versions below 1.0.0 are marked as pre-releases.
24. Versions follow Semantic Versioning, and PR titles follow Conventional Commits. The first release is 0.1.0. After that, `fix` raises the patch number, `feat` the minor, and a breaking change of any type the major, so the first one after 0.x gives 1.0.0. Breaking means `!` before the title's colon, or a `BREAKING CHANGE:` footer in the squashed commit. Other types, such as `chore`, `test`, `docs`, `ci` and `refactor`, don't release by themselves. Their changes go out with the next release.
25. A published version is never replaced, and nothing is published unless the checks passed on the merged commit itself.

### Running it

26. Redeliver can offer Prometheus metrics on a port of its own, off by default. They include the open failures of each stream and consumer, and whether capture, NATS and the database are working. They never include subjects, message contents or usernames. While the database can't be read, the open failures are left out, not shown as 0.
27. One address says whether the app is running and another whether it can reach NATS and its database, both without signing in. The second answers with an error status if even one of them can't be reached. It is for monitoring, not for a Kubernetes readiness probe, which would hide the page that explains the problem. The container reports its own health, and losing NATS or the database must not make it unhealthy.
28. Redeliver can sign in to NATS with a username and password, a token, a credentials file, an NKey or a client certificate, and can trust a private certificate authority.

## Decisions

| Decision | Reason |
|---|---|
| Replay goes to every matching consumer | An ordinary publish can't target only the consumer that failed. Consumers are expected to be idempotent. |
| Replay ignores the allow list | The body and subject are unchanged, and Operators would otherwise be blocked by default. |
| `Nats-*` headers are renamed, not removed | Nothing is lost, and NATS no longer acts on them. Tested: under their own names, `Nats-Msg-Id` made NATS drop the replay as a duplicate and `Nats-Rollup` wiped other messages. Renamed, neither happened. |
| All `$` subjects are blocked | Tested: a plain publish to `$KV.…` overwrites key-value data. |
| PostgreSQL holds the app's own data: failures and their message copies, users, sessions, the audit log and jobs | Filtering failures needs indexed queries. Access to the NATS account must not give control over users or the audit log. Sign-in and history must survive a NATS outage. The cost is a second service to run. |
| JetStream, in the monitored account, holds only the stream that catches failure announcements and the optional "keep a copy" streams | Failure announcements stay within an account, and NATS has to hold them while the app or its database is down. An announcement is acknowledged only after it is saved in PostgreSQL. |
| "Keep a copy" uses a NATS mirror that always has a size limit, and drops its oldest messages when full | Tested on 2.14.11 and 2.15.4: it copied every message terminated at once at over 1,000 a second. A copy that refused new messages when full lost some and held the rest in the user's stream, and one without a size limit used up the storage the user's stream needed. |
| A "keep a copy" mirror also has an age limit, 24 hours by default | Redeliver needs a copy only until it has saved the failure, so older ones waste storage and keep the data for longer than necessary. Tested on 2.14.11 and 2.15.4: the age counts from when the message was published, so 1 hour would lose messages that waited or were retried for longer. |
| A stream with a limit on its messages or size is never copied | Tested on 2.14.11 and 2.15.4: held messages filled a stream limited to 200 that drops its oldest, and it lost one the app hadn't handled. Without the mirror it didn't. |
| PostgreSQL 16 is the oldest supported version, and no other database is supported | CI runs every test against 16 and 19. Each extra kind of database would add tests and upgrade steps. |
| EF Core reads and writes the app's own data, and its migrations upgrade the database | Several tables, combined filters and "someone else changed it first" checks need little code, and upgrades use a standard tool. |
| Admins keep password sign-in when single sign-on is on | Someone must be able to get in if the provider is down or set up wrongly. Everyone else is controlled in one place. |
| A single sign-on session has a fixed limit of 8 hours | Redeliver learns of a changed role, or of someone who has left, only when they sign in again. |
| Metrics have a port of their own, without sign-in | Prometheus can't use Redeliver's sign-in, and stream names shouldn't be readable by everyone who can reach the page. |
| The audit log is not described as tamper-proof | Anyone with full access to the database can change it. |
| One .NET 10 app serves an Angular UI from the same container and origin | The maintainer knows Angular and reviews every PR. One origin allows secure cookie sign-in, with no tokens kept in the browser. |
| NATS 2.14 is the oldest supported version | CI runs every test against 2.14 and 2.15. |
| Apache 2.0, public from the start | Same licence as the NATS server. |
| Images are published to `ghcr.io/davidsho/redeliver` | The workflow signs in with its own token, so there is no registry secret to keep. |
| PRs are merged only by squashing | The squashed commit takes the PR title, which sets the version. A rebase would drop that title and put each commit on `main` under its own. |
| Every `fix`, `feat` or breaking change is released when it is merged, starting before replay exists | It proves the release process early. The README says what is missing. |
| Named "Redeliver", described as "for NATS" | Linux Foundation policy says a mark such as NATS should not be part of a product name. |

NATS behaviour marked "Tested" was checked on a single 2.15.4 server, unless it names other versions.
