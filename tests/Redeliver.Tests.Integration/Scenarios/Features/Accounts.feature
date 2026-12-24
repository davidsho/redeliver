@Accounts
Feature: Accounts

    Messages can contain personal data, so only people with an account can use Redeliver. Whoever can read its log
    creates the first account, because there is no default password.

    Rule: The one-time setup code in the log creates the first Admin

        Scenario: Creating the first Admin
            Given Redeliver has no Admin
            When someone sets up "david" with the code from the log
            Then "david" can sign in as an Admin

        Scenario: A wrong code
            Given Redeliver has no Admin
            When someone sets up "mallory" with a wrong code
            Then the setup is refused, because the code is wrong
            And "mallory" can't sign in

        Scenario: An Admin exists already
            Given Redeliver has an Admin called "david"
            When someone sets up "mallory" with the code from the log
            Then the setup is refused, because there is an Admin already
            And "mallory" can't sign in

    Rule: Signing out ends the session

        Scenario: Signing out
            Given Redeliver has an Admin called "david"
            And "david" is signed in
            When they sign out
            Then a copy of their old session doesn't work

    Rule: A session ends after 8 hours without use

        Scenario Outline: Coming back after a break
            Given Redeliver has an Admin called "david"
            And "david" is signed in
            When they come back after <first break> minutes
            And they come back after <second break> minutes
            Then they are <state>

            Examples:
              | first break | second break | state      |
              | 479         | 479          | signed in  |
              | 1           | 481          | signed out |

    Rule: A failed sign-in doesn't reveal whether the username exists

        Scenario: A wrong password and an unknown username
            Given Redeliver has an Admin called "david"
            When someone tries to sign in as "david" with a wrong password
            And someone tries to sign in as "nobody" with a wrong password
            Then both get the same message

    Rule: After 5 failed attempts within 15 minutes, a username must wait until those 15 minutes have passed

        Scenario Outline: The right password after failed attempts
            Given Redeliver has an Admin called "david"
            When <failures> attempts to sign in as "david" fail
            And <minutes> minutes pass
            Then signing in as "david" with the right password is <result>

            Examples:
              | failures | minutes | result  |
              | 4        | 0       | allowed |
              | 5        | 0       | refused |
              | 5        | 14      | refused |
              | 5        | 15      | allowed |

    Rule: After 20 failed attempts from one address within 15 minutes, it must wait until those 15 minutes have passed

        Scenario Outline: The right password after failed attempts from the same address
            Given Redeliver has an Admin called "david"
            When <failures> sign-ins from one address fail, each with another username
            And <minutes> minutes pass
            Then signing in as "david" from that address is <result>
            And signing in as "david" with the right password is allowed

            Examples:
              | failures | minutes | result  |
              | 19       | 0       | allowed |
              | 20       | 0       | refused |
              | 20       | 14      | refused |
              | 20       | 15      | allowed |

    Rule: A temporary password must be changed before the user can do anything else

        Scenario: Signing in for the first time
            Given Redeliver has an Admin called "david"
            And "david" has added "olivia" as an operator with a temporary password
            When "olivia" signs in with the temporary password
            Then they can't see the failures
            When they change the temporary password to one of their own
            Then they can see the failures

    Rule: Disabling a user or resetting their password ends their sessions at once

        Scenario Outline: An Admin <change> a user who is signed in
            Given Redeliver has an Admin called "david"
            And "david" has added "olivia" as an operator with a temporary password
            When "olivia" signs in with the temporary password
            And "david" <change> "olivia"
            Then they are signed out

            Examples:
              | change                 |
              | disables               |
              | resets the password of |

    Rule: The last enabled Admin can't be disabled or lose the Admin role

        Scenario Outline: The only Admin <change> their own account
            Given Redeliver has an Admin called "david"
            When "david" <change> "david"
            Then the change is refused, because there would be no Admin left

            Examples:
              | change            |
              | disables          |
              | makes a viewer of |
