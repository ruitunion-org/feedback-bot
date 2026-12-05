# Queue Feature — User Guide

The queue assigns user topics (threads in the feedback chat) to operators in
turn, so that every request is worked by a single person and work is spread
evenly.

The feature is disabled by default. To enable it, set the feature flag in
`appsettings.json`:

```json
"Features": {
  "Queue": true
}
```

When the flag is off, all commands below are unavailable, no topic is marked
as queued, and messages in a topic can be answered by any operator.

## Configuration

| Option (`AppOptions`) | Default | Meaning |
|---|---|---|
| `QueuePercent` | `1.00` | probability that a **newly created** topic goes into the queue automatically (1.0 = always, 0.0 = never) |
| `QueueCooldownDuration` | `06:00:00` | base cooldown applied to a member on each assignment — the member is considered "busy" for at least this long after taking a topic |
| `QueueLockDuration` | `08:00:00` | how long an assignee "locks" their topic: while the topic is younger than this, an intercept requires **2** 👍 votes; older than this, **1** vote is enough |

## Concepts

**Topic state** (per forum topic):

- `IsQueued` — the topic waits in the assignment queue.
- `AssigneeId` — the operator currently responsible for the topic (the assignee).
- `LastLeavedUserId` — the operator who just left this topic (abandoned it or was intercepted); the next assignment of *this* topic skips that person.
- Intercept state — candidate, the intercept message id, collected 👍 votes, and `LockedFrom` (used for the single-vote window).

**Queue member state** (per operator):

- `InQueue` — participates in assignment.
- `LastAssignmentTime` — when the operator last took a topic.
- `AssignmentPenalty` — extra busy time on top of the cooldown (from abandoning, being intercepted, …).

**Mentorship** — a link between a *mentor* (experienced operator) and a
*novice*. A novice with an active mentor is served **first** in the queue,
the mentor is not in the regular queue at all and watches the novice work.

## Commands

All commands are restricted to operators with the `admin` role (feedback chat
administrators) and are only available while the `Queue` flag is enabled.
Commands with `[threadId]` accept the thread id explicitly; without it they
act on the topic the command is sent in.

### Participating in the queue

| Command | Effect |
|---|---|
| `/enqueue` | joins the queue. Rejected if already in the queue or if you are a mentor (topics come to your novices, not to you) |
| `/dequeue` | leaves the queue |
| `/queue` | shows the queue in priority order: numbered list of operators, novices printed as `name + mentor` |
| `/queue true` | same, plus each member's last assignment time and penalty in `<code>` |
| `/queueStatus` | your own position in the priority order |

### Topic state

| Command | Effect |
|---|---|
| `/assignee [threadId]` | shows the current assignee of the topic (or that it has none) |
| `/abandon [threadId]` | the assignee (or the assignee's mentor) returns the topic to the queue: assignee cleared, `LastLeavedUserId` set, the abandoner gets a **+1 day** queue penalty, and assignment runs immediately |
| `/addQueue [threadId]` | puts the topic into the queue |
| `/removeQueue [threadId]` | takes the topic out of the queue and clears the assignee. For a topic that already has an assignee, only the assignee or a `service_admin` may do this |
| `/intercept` | see [Intercept](#intercept-taking-over-a-topic) |
| `/assignee` on an unassigned topic | hints to use `/intercept` to take it on yourself |

### Mentorship

| Command | Effect |
|---|---|
| `/setMentor` *(reply to the novice's message)* or `/setMentor <noviceId>` or `/setMentor <mentorId> <noviceId>` | activates the mentor→novice link and automatically removes the mentor from the queue. Re-activating a previously freed link is allowed; duplicate and self-mentorship are rejected |
| `/freeMentor` *(reply to the novice's message)* or `/freeMentor <noviceId>` | deactivates the link (soft — the record is kept, `IsActive = false`) |

Mentorship rules:

- a **mentor cannot `/enqueue`** — topics are routed to their novices;
- a **novice cannot `/abandon` their own topic** — they must ask their mentor
  (a mentor *can* abandon the novice's topic);
- a mentor may answer the user in their novice's topic alongside the novice.

## How assignment works

Topics enter the queue in three ways:

1. on creation, with probability `QueuePercent`;
2. via `/addQueue` or `/abandon`.

Assignment runs automatically after any event that can change the situation:
new topic created, `/enqueue`, `/dequeue`, `/abandon`, `/addQueue`,
`/removeQueue`, mentorship change, a successful intercept, or a fast
`/intercept`. The process is serialized (only one run at a time) and loops:

1. take the **oldest queued topic** (by creation time);
2. take the **best available queue member** (priority order below); if that
   member is the topic's `LastLeavedUserId`, take the next one instead;
3. apply the cooldown to the member:
   `penalty = max(0, remainingPenalty / 2) + QueueCooldownDuration`,
   `lastAssignmentTime = now`;
4. mark the topic: `assigneeId = member`, `isQueued = false`, reset intercept state;
5. post a mention of the new assignee into the topic and update the forum
   topic title;
6. repeat until there are no more queued topics or available members.

Queue priority order (best first):

1. members who have an active **mentor** (mentored novices) — first;
2. then by **"next free" time** = `lastAssignmentTime + assignmentPenalty`,
   ascending — whoever has been waiting longest goes first;
3. finally by user id, descending.

## Penalties

| Event | Penalty | Who gets it |
|---|---|---|
| `/abandon` | **+1 day** | the abandoner |
| successful intercept | **+3 days** | the replaced assignee |
| every assignment | `QueueCooldownDuration` added, remaining penalty halved | the new assignee |

Penalties only make an operator wait longer; they never block them
permanently.

## Intercept — taking over a topic

`/intercept` must be sent **inside** the topic in the feedback chat.

- Topic **has no assignee and is not queued** — fast path: the topic is
  assigned to you immediately and the title is updated.
- Topic **is queued and has no assignee** — the bot tells you to use
  `/enqueue` instead.
- Topic **has an assignee** — a **vote** is started:
  1. the bot posts an intercept message in the topic and registers you as the candidate;
  2. other operators react with 👍 on that message to vote for the transfer
     (the candidate's own reaction does not count);
  3. the transfer happens on **2 votes**, or on **1 vote** if the topic has
     been with its current assignee longer than `QueueLockDuration`;
  4. on success: you become the assignee, the topic is removed from the
     queue and reopened, the previous assignee gets a **+3 day** penalty and
     is recorded as `LastLeavedUserId` (so it is not handed back to them
     immediately), and the result is posted in the topic.
  5. a vote can be withdrawn by removing the 👍 reaction.

Constraints: you cannot intercept a topic you are already assigned to, and
only one candidate can be active per topic at a time (a second `/intercept`
while a vote is running is rejected).

## Answering rules while the queue is on

Inside a topic that has an assignee, only the **assignee and their mentor**
can answer the user (their message is copied to the user's private chat).
Any other operator replying to the user's message receives a 🙉 reaction and
a hint to use `/intercept` instead — the message is **not** copied.

## Typical workflow

1. A user messages the bot → a topic is created and (per `QueuePercent`)
   enters the queue.
2. An operator runs `/enqueue`; the bot immediately assigns the oldest queued
   topic to the best free operator and mentions them in the topic.
3. The assignee works with the user via replies in the topic; the title shows
   the assignee.
4. If nobody is in the queue, `/intercept` (fast path) or the vote lets an
   operator take a specific topic manually.
5. If the assignee wants out, `/abandon` returns the topic to the queue with
   a +1 day penalty; a mentor can abandon on their novice's behalf.
