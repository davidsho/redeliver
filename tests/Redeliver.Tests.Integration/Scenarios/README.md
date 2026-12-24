# Scenarios

Reqnroll scenarios that run the real app against real NATS and PostgreSQL servers in containers. The feature files are the spec for what users see. Settings, credentials and other technical details are tested in plain xUnit tests, next to this folder.

| Folder | Holds |
|---|---|
| `Features/` | The `.feature` files |
| `Steps/` | Step definitions, one class per subject. A step makes one or two driver calls |
| `Drivers/` | How to act on and check each part of the system. `Require*` methods back a `Given`, `Assert*` methods back a `Then` |
| `Support/` | Starting and stopping the app, and the check for unused steps |

- **Each feature gets an app, a NATS server and a PostgreSQL server of its own**, so features run at the same time. Scenarios in one feature share them and run in order, so each one starts by putting the servers in the state it needs.
- **Stopping NATS or PostgreSQL** stops the server inside its container, which keeps its address the same when it returns.
- **Waiting:** the connection steps ask again until the expected state appears, for up to the 10 seconds the page has to show it. The failure steps do the same for up to 5 seconds, or 30 after a server was down.
- **Passing time:** the account steps make what is stored that much older, rather than waiting, and move the app's clock on for what it keeps in memory.
- A step definition that no feature uses fails the run. After renaming or deleting a feature file, delete `bin/`, because the old copy there still counts.

Run one feature by its tag, after building the UI once:

```bash
dotnet test --project tests/Redeliver.Tests.Integration --filter-trait "Category=ConnectionStatus"
```
