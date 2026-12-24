@Messages
Feature: Messages

    A Viewer can look at what is in any stream, such as the messages around a failure, without the NATS command line.
    Redeliver only reads, so the services that use the stream don't notice.

    Rule: A Viewer sees every stream with its message count, and can page through its messages in both directions

        Scenario: A stream holds more messages than fit on a page
            Given the stream "ORDERS" holds 120 messages
            When the Viewer opens the messages of "ORDERS"
            Then the list of streams shows "ORDERS" with 120 messages
            And the page shows messages 120 to 71
            When the Viewer goes to the older messages
            Then the page shows messages 70 to 21
            When the Viewer goes to the newer messages
            Then the page shows messages 120 to 71

    Rule: They can jump to a sequence or a time, and filter by subject with wildcards

        Scenario: Jumping to a sequence shows the messages around it
            Given the stream "ORDERS" holds 120 messages
            When the Viewer jumps to message 60 in "ORDERS"
            Then the page shows messages 85 to 36

        Scenario: Jumping to a time shows the first message stored since
            Given the stream "ORDERS" holds 5 messages
            When the Viewer jumps to the time that message 3 was stored in "ORDERS"
            Then the page is at message 3

        Scenario: Only one of two messages has a matching subject
            Given the stream "ORDERS" holds messages sent to "ORDERS.eu.created" and "ORDERS.eu.paid"
            When the Viewer filters the messages of "ORDERS" by the subject "ORDERS.*.created"
            Then the page shows only the message sent to "ORDERS.eu.created"

    Rule: Jumping to a deleted message shows the next one that exists

        Scenario: The message was deleted
            Given the stream "ORDERS" holds 5 messages
            And message 3 has been deleted from "ORDERS"
            When the Viewer jumps to message 3 in "ORDERS"
            Then the page is at message 4

    Rule: Browsing leaves a stream's messages, its consumers and their positions unchanged

        Scenario Outline: The Viewer reads everything in a stream that keeps messages by <retention>
            Given the <retention> stream "JOBS" with a consumer "worker" that has handled message 1 of 4 and is handling message 2
            When the Viewer lists, filters, opens and downloads the messages of "JOBS"
            Then the messages of "JOBS" and the position of "worker" are unchanged
            And "worker" receives message 3 next

            Examples:
                | retention  |
                | limits     |
                | work-queue |
                | interest   |

    Rule: An empty stream and a deleted stream each say so

        Scenario: The stream is empty
            Given the stream "ORDERS" holds 0 messages
            When the Viewer opens the messages of "ORDERS"
            Then Redeliver says that "ORDERS" holds no messages

        Scenario: The stream is deleted while the Viewer looks at it
            Given the stream "ORDERS" holds 120 messages
            And the Viewer has opened the messages of "ORDERS"
            When the stream "ORDERS" is deleted
            And the Viewer goes to the older messages
            Then Redeliver says that there is no stream "ORDERS"

    Rule: Redeliver's own stream is not listed and can't be opened

        Scenario: The Viewer asks for it by name
            Given the stream "ORDERS" holds 1 messages
            And Redeliver has created its own stream
            Then the list of streams doesn't show Redeliver's own stream
            And Redeliver says that there is no such stream when the Viewer asks for its own
