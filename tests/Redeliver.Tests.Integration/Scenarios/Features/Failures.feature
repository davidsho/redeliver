@Failures
Feature: Failures

    Redeliver lists the messages that consumers gave up on, across every service that uses the NATS account. It learns
    about them from the announcements NATS already makes, so no service, stream or consumer has to change.

    Rule: A message that a consumer gives up on appears as a failure

        Scenario: A message reaches its consumer's delivery limit
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            When "billing" fails to handle a message sent to "ORDERS.created"
            Then the list shows the failure in "billing" within 5 seconds, after 2 deliveries

        Scenario: A consumer terminates a message and says why
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            When "billing" terminates a message sent to "ORDERS.created" because "no such customer"
            Then the list shows the failure in "billing" within 5 seconds, with the reason "no such customer"

        Scenario: Two consumers give up on the same message
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "ORDERS" also has a consumer "shipping" that allows 2 deliveries
            When "billing" and "shipping" both terminate the same message
            Then the list shows one failure in "billing" and one in "shipping"

    Rule: A failure keeps its own copy of the message

        Scenario: The original message is deleted later
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When the original message is deleted from "ORDERS"
            Then Redeliver still has its copy of the message

    Rule: Opening a failure shows its message, even after the original is gone

        Scenario: A message is opened after the original was deleted
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When the original message is deleted from "ORDERS"
            Then opening the failure shows the message's subject and body

    Rule: The list can be filtered, and a subject filter accepts NATS wildcards

        Scenario: Only one of two failed messages has a matching subject
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated messages sent to "ORDERS.eu.created" and "ORDERS.eu.paid"
            When the list is filtered by the subject "ORDERS.*.created"
            Then it shows only the failure of the message sent to "ORDERS.eu.created"

    Rule: If the message was gone before it could be copied, the failure is still listed

        Scenario: A message is terminated in a work queue
            Given the work queue "JOBS" with a consumer "worker"
            When "worker" terminates a message sent to "JOBS.resize" because "no such image"
            Then the list shows the failure in "worker", whose message is no longer available
            And opening the failure says that its message is no longer available

    Rule: A failure shows who would receive its message if it were sent again

        Scenario: One of two consumers takes the message's subject
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "ORDERS" also has a consumer "refunds" that takes only "ORDERS.refunded"
            And "billing" has terminated a message, which is in the list
            Then the failure shows that "billing" in "ORDERS" would receive the message, and no other consumer

    Rule: An Operator can replay a failure, which sends its message again

        Scenario: The consumer receives the message again
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When an Operator replays the failure
            Then "billing" receives the same message again
            And the original message is still in "ORDERS"
            And the failure is no longer open, but replayed

    Rule: An Operator can replay every open failure that matches a filter, in one job

        Scenario: Only one of two failed messages matches
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated messages sent to "ORDERS.eu.created" and "ORDERS.eu.paid"
            When an Operator replays all open failures with the subject "ORDERS.*.created"
            Then "billing" receives another message sent to "ORDERS.eu.created"
            And the job finishes with 1 message sent
            And only the failure of the message sent to "ORDERS.eu.paid" is still open

    Rule: A Publisher can fix a failure's message and send the copy, to a subject that an administrator allows

        Scenario: The body was wrong
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When a Publisher changes the body to "a corrected order" and sends the copy to "ORDERS.created"
            Then "billing" receives the message "a corrected order"
            And the original message is still in "ORDERS"
            And the failure is no longer open, but replayed

        Scenario: The subject isn't allowed
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When a Publisher changes the body to "a corrected order" and sends the copy to "PAYMENTS.created"
            Then Redeliver refuses to send the copy
            And the failure is still open

    Rule: A Publisher can write a message that never existed, and send it to a subject that an administrator allows

        Scenario: A service should have published a message but didn't
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            When a Publisher writes the message "a missing order" and sends it to "ORDERS.created"
            Then "billing" receives the message "a missing order"

    Rule: A Publisher can send to a subject that no stream stores, but nothing confirms it, so the failure stays open

        Scenario: Nobody is listening
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When a Publisher accepts that nothing confirms it, and sends the copy "a late notice" to "NOTICES.created"
            Then Redeliver says that nobody received the copy
            And the failure is still open

        Scenario: A service is listening
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            And a service listens to "NOTICES.created", which no stream stores
            When a Publisher accepts that nothing confirms it, and sends the copy "a late notice" to "NOTICES.created"
            Then the service receives the message "a late notice"
            And Redeliver says that the copy was sent, but not that it was stored
            And the failure is still open

    Rule: An Operator can discard a failure that doesn't need fixing, and change their mind

        Scenario: A failure is discarded
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            When an Operator discards the failure because "a test order"
            Then the failure is no longer open, but discarded
            And the original message is still in "ORDERS"

        Scenario: A discarded failure is reopened
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And "billing" has terminated a message, which is in the list
            And an Operator has discarded the failure
            When the Operator reopens the failure
            Then the failure is open again

    Rule: Failures announced while Redeliver can't save them appear later, each once

        Scenario: PostgreSQL is down
            Given the stream "ORDERS" with a consumer "billing" that allows 2 deliveries
            And PostgreSQL is down
            When "billing" terminates 3 messages
            And PostgreSQL comes back
            Then the list shows the 3 failures in "billing", each once
