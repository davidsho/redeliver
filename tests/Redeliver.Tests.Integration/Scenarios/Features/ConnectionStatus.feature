@ConnectionStatus
Feature: Connection status

    Redeliver reads everything it shows from NATS JetStream. When it can't, it says so, rather than showing an empty
    or outdated page.

    Rule: Redeliver shows whether it is connected to NATS, and recovers by itself

        Scenario: NATS stops and comes back
            Given Redeliver is connected to NATS
            When NATS stops
            Then Redeliver reports that it is not connected to NATS
            When NATS starts again
            Then Redeliver reports that it is connected to NATS, with the server's version

    Rule: Redeliver says when NATS is running without JetStream

        Scenario: JetStream is off
            Given Redeliver is connected to NATS
            When NATS restarts without JetStream
            Then Redeliver reports that JetStream is not available
