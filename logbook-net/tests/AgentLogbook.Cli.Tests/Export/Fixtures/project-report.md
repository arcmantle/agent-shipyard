---
type: "project-export"
generatedAt: "2026-05-06T07:08:09.000Z"
counts:
  entities: 11
  relations: 5
  initiatives: 2
  projectAdrs: 1
  orphans: 1
connections:
  -
    from: "INIT_1"
    type: "tracks"
    to: "ISS_1"
    createdBy: "00000000-0000-4000-8000-000000000001"
    createdAt: "2026-04-01T10:00:00.000Z"
  -
    from: "INIT_1"
    type: "tracks"
    to: "ISS_2"
    createdBy: "00000000-0000-4000-8000-000000000001"
    createdAt: "2026-04-02T10:00:00.000Z"
  -
    from: "ISS_1"
    type: "blocks"
    to: "ISS_2"
    createdBy: "00000000-0000-4000-8000-000000000001"
    createdAt: "2026-04-03T10:00:00.000Z"
  -
    from: "INIT_1"
    type: "owns"
    to: "PLAN_1"
    createdBy: "00000000-0000-4000-8000-000000000001"
    createdAt: "2026-04-04T10:00:00.000Z"
  -
    from: "INIT_1"
    type: "tracks"
    to: "OUTSIDE_1"
    createdBy: "00000000-0000-4000-8000-000000000001"
    createdAt: "2026-04-05T10:00:00.000Z"
sharedContext:
  key: "default:PROJ_1"
  scopeKind: "project"
  scopeEntityId: "PROJ_1"
  scopeLabel: "Project"
  title: "Context title"
  summary: "Context summary."
  createdBy: "00000000-0000-4000-8000-000000000001"
  updatedBy: null
  termCount: 0
  terms: []
---

# Project Export

Generated at: 2026-05-06T07:08:09.000Z
Initiatives: 2
Entities: 11
Relations: 5

## User Directory
- 00000000-0000-4000-8000-000000000001: subject-one (User One)

## Entities

### INIT_1 Export "quoted" \ title é

Kind: initiative
Status: in-progress
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-01T10:00:00.000Z
Updated: 2026-01-01T11:00:00.000Z
Body source: authored

_No body._

### PRD_1 The PRD

Kind: prd
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-02T10:00:00.000Z
Updated: 2026-01-02T11:00:00.000Z
Body source: authored

PRD body.


### US_1 The story

Kind: userStory
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-03T10:00:00.000Z
Updated: 2026-01-03T11:00:00.000Z
Body source: authored

_No body._

### ADR_1 The ADR

Kind: adr
Status: accepted
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-04T10:00:00.000Z
Updated: 2026-01-04T11:00:00.000Z
Body source: authored

ADR body.

### ISS_1 First issue

Kind: issue
Status: todo
Category: feature
Priority: high
Type: task
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-05T10:00:00.000Z
Updated: 2026-01-05T11:00:00.000Z
Body source: authored

First body.

Second paragraph.


#### Conversation

##### C_K1

Created by: User One (subject-one)
Updated by: subject-three
Created: 2026-02-01T10:00:00.000Z
Updated: 2026-02-01T11:00:00.000Z
References: none

A comment.


##### C_K2

Created by: User One (subject-one)
Updated by: subject-three
Created: 2026-02-01T10:00:00.000Z
Updated: 2026-02-01T11:00:00.000Z
References: ISS_2, ISS_3

Deleted comment

##### C_K3

Created by: 00000000-0000-4000-8000-000000000009
Updated by: 00000000-0000-4000-8000-000000000009
Created: 2026-02-01T10:00:00.000Z
Updated: 2026-02-01T11:00:00.000Z
References: none

Unknown author.

### ISS_2 Second issue

Kind: issue
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-06T10:00:00.000Z
Updated: 2026-01-06T11:00:00.000Z
Body source: authored

_No body._

#### Conversation

No comments.

### PLAN_1 The plan

Kind: plan
Status: in-progress
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-07T10:00:00.000Z
Updated: 2026-01-07T11:00:00.000Z
Body source: authored

_No body._

#### Current Plan

##### Questions

None.

##### Decisions

- PE_E2: Use PostgreSQL. References: ISS_1, ISS_2. Supersedes: PE_E1.

##### Included scope

- PE_E3: Included thing.

##### Excluded scope

None.

##### Constraints

None.

##### Preferences

None.

##### Considerations

None.

#### Plan Entry History

- PE_E1: Which engine?
- PE_E2: Use PostgreSQL. References: ISS_1, ISS_2. Supersedes: PE_E1.
- PE_E3: Included thing.
- PE_E4: Deleted entry Supersedes: MISSING.

### DEBT_1 A debt

Kind: debt
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-08T10:00:00.000Z
Updated: 2026-01-08T11:00:00.000Z
Body source: authored

Debt body.

### INIT_2 Empty initiative

Kind: initiative
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-09T10:00:00.000Z
Updated: 2026-01-09T11:00:00.000Z
Body source: authored

_No body._

### DEBT_9 An orphan

Kind: debt
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-10T10:00:00.000Z
Updated: 2026-01-09T11:00:00.000Z
Body source: authored

Orphan body.

### ADR_9 A project ADR

Kind: adr
Status: accepted
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-11T10:00:00.000Z
Updated: 2026-01-09T11:00:00.000Z
Body source: authored

Project ADR body.

## Relations
- INIT_1 --tracks--> ISS_1 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-01T10:00:00.000Z
- INIT_1 --tracks--> ISS_2 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-02T10:00:00.000Z
- ISS_1 --blocks--> ISS_2 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-03T10:00:00.000Z
- INIT_1 --owns--> PLAN_1 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-04T10:00:00.000Z
- INIT_1 --tracks--> OUTSIDE_1 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-05T10:00:00.000Z

## INIT_1 Export "quoted" \ title é

Kind: initiative
Status: in-progress
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-01T10:00:00.000Z
Updated: 2026-01-01T11:00:00.000Z
Body source: authored

_No body._

### Context

Scope: initiative
Label: Export title
Title: Context title
Created by: 00000000-0000-4000-8000-000000000001
Updated by: none
Summary: Context summary.

#### Terms

- Order: A request. Avoid: Purchase, Request. Created by: 00000000-0000-4000-8000-000000000001. Updated by: 00000000-0000-4000-8000-000000000002.

- Item: A unit. Created by: 00000000-0000-4000-8000-000000000001. Updated by: 00000000-0000-4000-8000-000000000001.

### PRDs

### PRD_1 The PRD

Kind: prd
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-02T10:00:00.000Z
Updated: 2026-01-02T11:00:00.000Z
Body source: authored

PRD body.


### User Stories

### US_1 The story

Kind: userStory
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-03T10:00:00.000Z
Updated: 2026-01-03T11:00:00.000Z
Body source: authored

_No body._

### ADRs

### ADR_1 The ADR

Kind: adr
Status: accepted
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-04T10:00:00.000Z
Updated: 2026-01-04T11:00:00.000Z
Body source: authored

ADR body.

### Issues

### ISS_1 First issue

Kind: issue
Status: todo
Category: feature
Priority: high
Type: task
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-05T10:00:00.000Z
Updated: 2026-01-05T11:00:00.000Z
Body source: authored

First body.

Second paragraph.


#### Conversation

##### C_K1

Created by: User One (subject-one)
Updated by: subject-three
Created: 2026-02-01T10:00:00.000Z
Updated: 2026-02-01T11:00:00.000Z
References: none

A comment.


##### C_K2

Created by: User One (subject-one)
Updated by: subject-three
Created: 2026-02-01T10:00:00.000Z
Updated: 2026-02-01T11:00:00.000Z
References: ISS_2, ISS_3

Deleted comment

##### C_K3

Created by: 00000000-0000-4000-8000-000000000009
Updated by: 00000000-0000-4000-8000-000000000009
Created: 2026-02-01T10:00:00.000Z
Updated: 2026-02-01T11:00:00.000Z
References: none

Unknown author.

### ISS_2 Second issue

Kind: issue
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-06T10:00:00.000Z
Updated: 2026-01-06T11:00:00.000Z
Body source: authored

_No body._

#### Conversation

No comments.

### Entities

### PLAN_1 The plan

Kind: plan
Status: in-progress
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-07T10:00:00.000Z
Updated: 2026-01-07T11:00:00.000Z
Body source: authored

_No body._

#### Current Plan

##### Questions

None.

##### Decisions

- PE_E2: Use PostgreSQL. References: ISS_1, ISS_2. Supersedes: PE_E1.

##### Included scope

- PE_E3: Included thing.

##### Excluded scope

None.

##### Constraints

None.

##### Preferences

None.

##### Considerations

None.

#### Plan Entry History

- PE_E1: Which engine?
- PE_E2: Use PostgreSQL. References: ISS_1, ISS_2. Supersedes: PE_E1.
- PE_E3: Included thing.
- PE_E4: Deleted entry Supersedes: MISSING.

### DEBT_1 A debt

Kind: debt
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-08T10:00:00.000Z
Updated: 2026-01-08T11:00:00.000Z
Body source: authored

Debt body.

### Relations
- INIT_1 --tracks--> ISS_1 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-01T10:00:00.000Z
- INIT_1 --tracks--> ISS_2 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-02T10:00:00.000Z
- ISS_1 --blocks--> ISS_2 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-03T10:00:00.000Z
- INIT_1 --owns--> PLAN_1 createdBy=00000000-0000-4000-8000-000000000001 created=2026-04-04T10:00:00.000Z

## INIT_2 Empty initiative

Kind: initiative
Status: todo
Created by: 00000000-0000-4000-8000-000000000001
Updated by: 00000000-0000-4000-8000-000000000002
Created: 2026-01-09T10:00:00.000Z
Updated: 2026-01-09T11:00:00.000Z
Body source: authored

_No body._

### Context

Scope: initiative
Label: Empty initiative
Title: Empty initiative Context
Created by: none
Updated by: none
Summary: 

No terms.

### PRDs

None.

### User Stories

None.

### ADRs

None.

### Issues

None.

### Entities

None.

### Relations

None.
