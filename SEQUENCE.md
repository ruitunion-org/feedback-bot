# Feedback Bot — Sequence Diagrams

The bot is a Telegram application (TgBotFrame). Every incoming `Update`
(message, edited message, reaction) first passes through the **middleware
pipeline** (registered in `RuItUnion.FeedbackBot/Program.cs`), and only then
reaches the **command controllers**. Data lives in PostgreSQL
(`FeedbackBotContext`), and all Telegram actions go through
`ITelegramBotClient` (Bot API).

Main data flows:

- **User → bot → topic**: a user message from the private chat is forwarded
  into a per-user forum topic in the feedback chat.
- **Operator → topic → user**: a reply to the bot's message inside a topic is
  copied into the user's private chat.
- **Edit sync**: edits inside a topic are mirrored to the user chat.

## Actors

| Actor | Description |
|-------|-------------|
| **User** | regular Telegram user, private chat with the bot |
| **Operator** | member of the feedback chat with the `admin` / `service_admin` role |
| **Telegram** | Telegram Bot API (`ITelegramBotClient`) |
| **Pipeline** | bot middleware chain (one diagram per middleware group) |
| **Commands** | command controllers (`/start`, `/help`, `ThreadController`, `TagController`, …) |
| **QueueService** | topic-to-operator assignment (feature flag `Queue`) |
| **DB** | PostgreSQL, EF Core (`FeedbackBotContext`) |

## 1. Update pipeline (overview)

Middleware order is exactly the registration order in `Program.cs`. Each
middleware may short-circuit the rest of the chain (e.g. anti-spam ban,
thread command filter).

```mermaid
sequenceDiagram
    autonumber
    participant T as Telegram
    participant RL as RateLimit
    participant CS as CultureForceSetter
    participant ARS as AdminRoleSync
    participant AU as Authorization
    participant AS as AntiSpam
    participant HM as Hash
    participant TCF as ThreadCommandFilter
    participant IR as InterceptReactions
    participant MC as MessageCopier
    participant MF as MessageForwarder
    participant ME as MessageEditor
    participant CC as Command controllers
    participant DB as PostgreSQL

    T->>RL: Update (message / edit / reaction)
    RL->>CS: rate limit 1 req/s (TgBotFrame)
    CS->>ARS: force locale (flag ForceCultureSet)
    ARS->>DB: sync chat admins (GetChatAdministrators -> RoleMembers, remove role on LeftChatMember)
    AU->>AS: role check for [Restricted] commands, reject banned users
    AS->>HM: spam check for plain messages from new users outside the feedback chat
    HM->>TCF: text starting with # inside a topic is rewritten as /tag command
    TCF->>IR: commands pass only for /start, inside feedback topics, or for role admin
    IR->>MC: handle like reactions on intercept messages (flag Queue)
    MC->>MF: reply to the bot in a topic -> CopyMessage to the user chat
    MF->>ME: plain message outside the feedback chat -> create/open topic and forward
    ME->>CC: edited message in a topic -> EditMessageText in the user chat
    CC->>T: /start, /help and all command controllers answer via Telegram
```

## 2. User message → forum topic (`MessageForwarderMiddleware`)

```mermaid
sequenceDiagram
    autonumber
    participant U as User
    participant T as Telegram
    participant MF as MessageForwarder
    participant DB as PostgreSQL
    participant TT as TopicTitleGenerator
    participant QS as QueueService

    U->>T: message in the private chat
    T->>MF: Update
    MF->>DB: SELECT topic WHERE UserChatId = user chat
    alt no topic yet
        MF->>DB: SELECT user by id
        MF->>TT: GetTopicTitle (header tag or user name)
        MF->>T: CreateForumTopic(feedback chat, title)
        T-->>MF: messageThreadId
        MF->>DB: INSERT DbTopic (IsOpen, IsQueued by QueuePercent)
        MF->>T: SendMessage user info card into the topic
        MF->>T: PinChatMessage(info card)
        MF->>DB: INSERT DbReply for the info card
        MF->>T: SendMessage new-topic notification to the General topic
        opt flag Queue is enabled
            MF->>QS: AssignQueue
        end
    else topic is closed
        MF->>DB: mark DbTopic.IsOpen = true (recreate if threadId is invalid)
        MF->>T: ReopenForumTopic
        MF->>T: EditForumTopic(title)
    end
    MF->>T: ForwardMessage(user message -> topic thread)
    T-->>U: visible in the feedback chat topic
    opt Telegram returns "message thread not found"
        MF->>DB: DELETE stale DbTopic row
        MF->>MF: retry: recreate topic and forward again
    end
```

## 3. Operator reply → user (`MessageCopierMiddleware`)

Triggered when a message inside a feedback topic replies to a message sent by
the bot itself (operator answers a user's message).

```mermaid
sequenceDiagram
    autonumber
    participant O as Operator
    participant T as Telegram
    participant MC as MessageCopier
    participant DB as PostgreSQL

    O->>T: reply to the bot's message inside a topic
    T->>MC: Update
    MC->>DB: SELECT topic by MessageThreadId
    alt flag Queue AND topic has an AssigneeId
        MC->>DB: is sender the assignee or their mentor?
        opt no
            MC->>T: SetMessageReaction(🙉) and send "replying is forbidden, use /intercept"
            Note over MC: message is NOT copied to the user
        end
    end
    opt flag ForbidMentionsOnAnswer AND the reply contains a mention
        MC->>T: send "user mentions are not allowed"
        Note over MC: message is NOT copied
    end
    MC->>T: CopyMessage(feedback topic -> user's private chat)
    opt "Forbidden: bot was blocked by the user"
        MC->>T: notify the topic that the bot was blocked
    end
    MC->>DB: INSERT DbReply(ChatMessageId, UserMessageId)
    MC->>T: SetMessageReaction(⚡ on the operator's message)
```

## 4. Edit sync (`MessageEditorMiddleware`)

```mermaid
sequenceDiagram
    autonumber
    participant E as Editor (operator or user)
    participant T as Telegram
    participant ME as MessageEditor
    participant DB as PostgreSQL

    E->>T: EditMessage
    T->>ME: Update (EditedMessage)
    alt edited message is inside the feedback chat
        ME->>DB: SELECT DbReply by (ThreadId, MessageId)
        ME->>T: EditMessageText(user chat, UserMessageId, new text)
        Note over ME: UserMessageId < 0 means system info card - skipped
    else edited message is in the user's private chat
        ME->>T: send "editing messages is not supported"
    end
```

## 5. Anti-spam (`AntiSpamMiddleware` + `SpamController`)

Spam filters: `ChinaSpamFilter` (CJK character ratio > 15%),
`UaPropagandaFilter` (regex patterns). Both are feature-flagged.

```mermaid
sequenceDiagram
    autonumber
    participant U as User
    participant T as Telegram
    participant AS as AntiSpam
    participant F as ISpamFilter (China / UaPropaganda)
    participant DB as PostgreSQL
    participant O as Operators (feedback chat)
    participant SC as SpamController

    U->>T: plain message, no topic yet, not a command
    T->>AS: Update
    AS->>DB: does the user have a topic or a spam record?
    alt user is new
        AS->>F: IsSpam(text)
        F-->>AS: spam detected
        AS->>DB: INSERT DbSpamMessage (full update JSON) and DbBan (permanent)
        AS->>T: SendMessage to the feedback chat with the spam id
        T-->>O: "spam detected, use /spamInfo /spamRestore"
        Note over AS: pipeline stops - the message is NOT forwarded
    end

    Note over O,SC: later, to restore a false positive
    O->>T: /spamRestore id
    T->>SC: command
    SC->>DB: DELETE ban for the user
    SC->>AS: BotService.HandleUpdate(stored update)
    Note over SC,AS: the saved message is re-injected into the pipeline and forwarded to a new topic
```

## 6. Queue: assignment and intercept (feature flag `Queue`)

Topics can be put into a queue (`IsQueued`, random `QueuePercent` on creation
or by `/abandon`), and operators can queue themselves (`/enqueue`).
`QueueService.AssignQueue` assigns the oldest queued topic to the best
available queue member (mentors first, cooldown + penalty applied).

```mermaid
sequenceDiagram
    autonumber
    participant A as Operator
    participant T as Telegram
    participant AC as AssignmentController
    participant QS as QueueService
    participant DB as PostgreSQL
    participant IR as InterceptReactions
    participant V as Voting operator

    A->>T: /enqueue, /dequeue, /abandon, /setMentor, /freeMentor, /addQueue, /removeQueue
    T->>AC: command
    AC->>QS: Enqueue / Dequeue / modify topic state in DB
    QS->>DB: lock, take oldest queued topic and best queue member
    QS->>DB: topic.AssigneeId = member, IsQueued = false, apply cooldown/penalty
    QS->>T: SendMessage(mention of the assignee) into the topic
    QS->>T: EditForumTopic(title with the assignee)

    Note over A,V: intercept - take over a topic that already has an assignee
    A->>T: /intercept (inside the topic)
    T->>AC: command
    AC->>DB: set InterceptCandidateId and InterceptMessageId
    AC->>T: post the intercept message ("reply with 👍 to vote")
    V->>T: 👍 reaction on the intercept message
    T->>IR: Update (MessageReaction)
    IR->>DB: add vote, check count is 2 or more (or 1 after the lock duration)
    IR->>DB: AssigneeId = candidate, IsQueued = false, +3d penalty for the previous assignee
    IR->>T: SendMessage result (new assignee mentioned) into the topic
```

## 7. Command controllers

Commands reach controllers only after the pipeline (see section 1).
`ThreadCommandFilterMiddleware` drops any command sent outside the feedback
chat topics, except `/start` and commands from users with the `admin` role.

| Controller | Commands | Effect |
|------------|----------|--------|
| built-in (TgBotFrame) | `/start`, `/help` | welcome text, command list |
| `ThreadController` | `/open`, `/close`, `/delete`, `/link`, `/forceSend`, `/sync` | open/close forum topic (title updated via `TopicTitleGenerator`), delete a reply pair from both chats, topic link, force-send a message to the user, resync all topic statuses |
| `TagController` | `/tag`, `/tagRemove`, `/tagList`, `#key value` shorthand | read/set topic tags (`header`, `type`, `result`, …); `header` is shown in the forum topic title |
| `ListController` | `/TopicList` | list of open topics with links to the last reply |
| `CsvController` | `/TopicCsv [dates]` | CSV report of topics with tags (flag `CsvReports`) |
| `SpamController` | `/spamInfo`, `/spamDownload`, `/spamRestore` | inspect, download and restore stored spam messages |
| `AssignmentController` | `/queue`, `/queueStatus`, `/enqueue`, `/dequeue`, `/abandon`, `/assignee`, `/intercept`, `/setMentor`, `/freeMentor`, `/addQueue`, `/removeQueue` | queue management and topic assignment (flag `Queue`) |
| `LegacyController` | `/addadmin`, `/closetask`, `/settaskname` | aliases for role/tag/thread commands (flag `LegacyCommands`) |
| TgBotFrame built-in | role commands (`/add`, `/remove`, …) | manage `admin` / `service_admin` roles in the DB |

Authorization roles (stored in `Roles` / `RoleMembers`):
`admin` (id -1, auto-granted to feedback chat administrators by
`AdminRoleSyncMiddleware`) and `service_admin` (id -50). Banned users are
rejected by the TgBotFrame authorization middleware.
