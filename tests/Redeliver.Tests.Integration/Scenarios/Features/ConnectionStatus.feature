@ConnectionStatus
Feature: Connection status

    Redeliver reads messages from NATS JetStream and keeps its own data in PostgreSQL. When it can't reach one of
    them, it says which, rather than showing an empty or outdated page.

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

    Rule: Redeliver shows whether it is connected to PostgreSQL, and recovers by itself

        Scenario: PostgreSQL stops and comes back
            Given Redeliver is connected to PostgreSQL
            When PostgreSQL stops
            Then Redeliver reports that its database is not available
            When PostgreSQL starts again
            Then Redeliver reports that it is connected to PostgreSQL, with the server's version

    Rule: A problem with one server must not hide the state of the other

        Scenario: Only PostgreSQL stops
            Given Redeliver is connected to NATS
            And Redeliver is connected to PostgreSQL
            When PostgreSQL stops
            Then Redeliver reports that its database is not available
            And Redeliver reports that it is connected to NATS, with the server's version

        Scenario: Only NATS stops
            Given Redeliver is connected to NATS
            And Redeliver is connected to PostgreSQL
            When NATS stops
            Then Redeliver reports that it is not connected to NATS
            And Redeliver reports that it is connected to PostgreSQL, with the server's version
