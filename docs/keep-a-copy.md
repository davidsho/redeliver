# Is "keep a copy" safe for the stream it copies?

"Keep a copy" ([SPEC.md](../SPEC.md), criterion 5) would copy a stream with a NATS mirror, so that a terminated message can still be read after a work-queue or interest stream removes it. On 24 December 2026 we tested what that does to the user's own stream, on NATS 2.14.11 and 2.15.4.

**Recommendation: go ahead, with the [limits below](#limits-to-build-in).** The mirror copied every message in normal use, and never slowed the app measurably. But it isn't invisible: **even a healthy mirror makes the user's stream keep messages the app has already handled**. That can block publishing to a stream that refuses new messages when full, and can give the app some messages twice.

## Results

The results were the same on both versions, and for work-queue and interest streams, except where the table says so.

| Question | Answer |
|---|---|
| Is a message copied if the app terminates it immediately, at 1,000 a second? | Yes. All 5,000 were copied, with the same sequences and bodies. We published 1,786 to 2,000 a second |
| Are messages held in the user's stream while the mirror is **healthy**? | Yes, up to about 1,000, for as long as messages keep arriving. They go after a quiet moment |
| While it is **paused or behind**? | Yes, all of them, without limit. They go once it catches up |
| While the copy is **full**? | Not if the copy drops its oldest messages. If it refuses new ones, the stream holds every later message for as long as the copy is full, and about 900 were neither held nor copied |
| Is publishing or consuming slowed? | Not measurably, even with the mirror paused |
| Is publishing blocked? | Yes, in two cases: the held messages fill a stream that refuses new messages when full, or a copy without a size limit uses up the server's storage |
| Does the mirror catch up after NATS restarts? | Yes, after both a clean stop and `kill -9`. Nothing was missed |
| Can users add, change and delete their own consumers? | Yes. But a consumer that is deleted and created again gets the held messages, which the app had already handled |
| Does deleting the mirror remove its consumer? | Yes, at once or a moment later |
| Does deleting it return the stream to normal? | Interest: yes. Work queue: only if the mirror held nothing at that moment. Otherwise the held messages stay until NATS restarts |

## What to know

### A healthy mirror holds messages

NATS removes a message from these streams only when every consumer has finished with it, and the mirror's consumer counts. It confirms messages in groups, after about 1,000 or after a quiet moment, not one by one. With 10 messages a second and no pause, the stream still held all 300 after 30 seconds. With faster traffic, the most it held was 999.

So a stream limited to 200 messages, or to 10,000 bytes, that refuses new ones when full refused to store more, although the app had handled every message and the mirror was working. Without the mirror it never filled.

We used small messages. We didn't test whether large ones are confirmed sooner.

### A stream that drops its oldest messages can lose unhandled ones

We tested this on 26 December 2026, while building the feature. A work queue limited to 200 messages held one that the app hadn't handled yet, and the app then handled 300 more. Without a mirror, the unhandled message stayed. With a healthy one, handled messages filled the stream, and NATS dropped the unhandled one.

### A copy's age counts from when the message was published

A mirror keeps each message's original time, and its age limit uses that. We tested this on the same day: with a limit of 10 seconds, a message published 8 seconds before it was copied left the copy about 2 seconds later. So a message that is terminated long after it was published may have left the copy already.

### The app can get a message twice

A held message is still in the stream, so the app gets it again if NATS forgets that the app handled it:

- **The app's consumer is deleted and created again.** It gets every held message.
- **NATS is killed.** It loses its record of the last messages handled. Over eight kills, the app got between 0 and 204 of 500 again. After a clean restart it got none, and in a trial without a mirror, `kill -9` caused none either, because the messages were already gone.

Redeliver already expects consumers to cope with a message arriving twice, because a replay goes to every matching consumer.

### Removing the mirror can leave messages in a work queue

Deleting a healthy mirror while messages were arriving left about 100 handled messages in the work queue, and could leave up to about 1,000. If the mirror was paused, all it held stayed. The app doesn't see them, but they count towards the stream's limits, and a consumer that is created again gets them. A NATS restart removed them. An interest stream removed them by itself.

### A mirror can miss messages without saying so

If someone deletes the mirror's `JS_MIRROR_…` consumer, NATS creates another by itself, but only after up to about 20 seconds. Messages handled in between are never copied. NATS then reports no error and that the copy is 0 messages behind.

It also reports 0 behind while the mirror is paused. The copy's last sequence compared with the stream's shows the truth.

### NATS 2.14 counts the mirror's consumer

On 2.14, a stream already at its `max_consumers` can't be mirrored: the copy is created but stays empty, with the error "maximum consumers limit reached". On 2.15 it works.

## Limits to build in

For [#14](https://github.com/davidsho/redeliver/issues/14):

1. **Always give the copy a size limit, and have it drop its oldest messages when full.** Never let it refuse new ones. Give it an age limit too. That is a recommendation rather than a test result: Redeliver needs a copy only until it has saved the failure, so older ones waste storage and keep the data for longer than necessary.
2. **Don't copy a stream with a limit on messages or bytes**, whether it refuses new messages when full or [drops its oldest](#a-stream-that-drops-its-oldest-messages-can-lose-unhandled-ones). Say why instead.
3. **Work out how far behind a copy is from the last sequences**, not from the number NATS reports. Show how many messages the user's stream is holding for it.
4. **Show the mirror's error**, for example when a 2.14 stream is at its consumer limit.
5. **When a copy is removed from a work queue, wait for a moment when the mirror holds nothing** if possible. Otherwise, say how many messages were left and that a NATS restart removes them.
6. **Explain in the README** that handled messages stay longer, that the app may get some twice, and that a copy can miss messages.

These leave one risk: if the mirror stops for any reason, the user's stream grows until it is resumed or deleted. That is why the page has to show it, and why the feature stays off by default.

## Not tested

- A cluster, or streams with replicas. Everything here ran on one server.
- A power cut. `kill -9` stops NATS but not the machine, so nothing the operating system had yet to write was lost.

## Speed

5,000 messages, published together in tens and then terminated one by one, in milliseconds. One run on an Apple Silicon Mac, so only large differences would mean anything:

| NATS, stream | No mirror: publish, terminate | Mirror running | Mirror paused |
|---|---|---|---|
| 2.14.11, work queue | 201, 1661 | 232, 1301 | 162, 1277 |
| 2.14.11, interest | 202, 1443 | 181, 1318 | 161, 1551 |
| 2.15.4, work queue | 214, 1377 | 268, 1499 | 162, 1283 |
| 2.15.4, interest | 190, 1379 | 202, 1329 | 162, 1289 |

## Run the tests

You need .NET 10 and Docker. The tests also run in CI on both versions, so if a newer NATS behaves differently, they fail.

```bash
NATS_VERSION=2.14 dotnet test --project tests/Redeliver.Tests.Integration --filter-class "*.MirrorCopyTests" "*.MirrorRestartTests" "*.MirrorGapTests" "*.MirrorHoldTests" "*.MirrorFullTests" "*.MirrorConsumerTests" "*.MirrorLossTests" --output Detailed --show-live-output on
```

`NATS_VERSION` can also be `2.15`. The seven files are in [tests/Redeliver.Tests.Integration](../tests/Redeliver.Tests.Integration). The test with 10 messages a second and the `kill -9` trial without a mirror were done once by hand on each version, and aren't among them. The test of a small full stream now leaves room for only one message, instead of 200 messages or 10,000 bytes, so that a slow machine is very unlikely to make it fail.
