# Shared Skill Operating Contract

All bundled `ai-*` skills follow this contract. They also follow the shared [language standard](./agent-logbook-language.md).

## Tracker is canonical

`agent-logbook` is the single tracker for work. A chat plan, a scratch note, a raw markdown document, and a test file are not work records.

- Use the exact operation recipe named by the active skill. Start with its MCP tool. Use the listed CLI fallback only when the MCP server is unavailable or lacks that operation.
- Before you plan, implement, migrate, or hand off work, run the **Entity Read** recipe, the **Relation Query** recipe, and the **Context Read** recipe to find the active tracked scope.
- Do not leave a new initiative, ADR, or implementation follow-up untracked. Run the **Entity Create And Edit** recipe to create the missing record when its parent is clear. If not, ask one routing question.
- For new feature planning, create a new initiative by default. Reuse an existing initiative only when the user asks for that directly.
- A Plan is required for every planning effort. Resolve an explicit Plan reference first. If it is unavailable in the current tracker scope, report that fact, then select an existing Plan under the active initiative or create a replacement Plan there. Do not use the unavailable reference for Plan-entry operations.
- Run the **Entity State And Structure** recipe to change issue status and Plan status. Derive user story and PRD status from their linked issues. An ADR is `current` unless it is `superseded` or `archived`.
- Treat each entity's complete `reference` field as its public tracker identity. Copy it exactly as returned by the tracker whenever you report or use an entity. Never abbreviate or truncate it, and never replace it with the internal `id`.

Issue comments use complete `COM_` references. They are issue discussion, not tracker state: use tracker records for scope, decisions, blockers, handoffs, and status.

## Operation Recipes

Every tracker operation uses one of these recipes.

The CLI fallback of an MCP tool is `agent-logbook tool <tool_name> '<json input>'`. It takes the same JSON input as the MCP tool and prints the same result. Use `-` in place of the JSON to read the input from standard input, for example for a body. `agent-logbook tool --list` lists the tools, and `agent-logbook tool <tool_name> --schema` shows the input schema of one tool. The instruction CLI fallbacks use `--json`.

**Kind** is `Read`, `Write`, `Destructive write`, or `Host`. A `Read` recipe does not change tracker data. A `Write` recipe changes tracker data. A `Destructive write` recipe requires the stated inspection or confirmation flow. A `Host` recipe changes the local environment and has no MCP equivalent.

### Result Files

**Kind:** Read.

- A tool result or CLI result above 2048 bytes is written to a file in `.agent-logbook/out/` of the workspace root. The tool or command returns `{"file":{"path","bytes","lines","format"}}` in place of the result. CLI text output is one line with the same data.
- Read the file at `file.path` with a file tool. Search it first, and read only the lines that you need, unless you need all of it. The file holds the complete result. There is no paging, no offset, and no continuation.
- A document (a body or an instruction) keeps its metadata in the first text block, and the metadata has `file`. A small result stays inline.
- The same result gives the same path. Files older than 24 hours are removed when a new file is written. Do not edit these files. A result file is a copy of a read, not tracker state: read again after tracker changes.

### Entity Read

**Kind:** Read.

- MCP: `resource_show({ request: { resource: "entity", reference } })`.
- CLI fallback: `agent-logbook tool resource_show '{"request":{"resource":"entity","reference":"<reference>"}}'`.
- MCP returns `entity` metadata and `reads` references for every entity kind. It does not return the body, relations, comments, or an initiative graph.
- Use `reads.body.tool` and `reads.body.arguments` for the **Entity Body Read** recipe. Use `reads.relations` for the **Relation Query** recipe.
- For complete Markdown through MCP, use the **Entity Body Read** recipe. Use an explicit **Initiative Read** for initiative-wide scope.

### Resource Metadata Read

**Kind:** Read.

- MCP: `resource_show({ request })`. Select one supported resource variant:
	- `resource: "entity"` with `reference` for entity metadata.
	- `resource: "planEntry"` with `entryId` and optional `view: "summary"` for current Plan-entry metadata. Use `view: "details"` with optional `revision` for complete metadata as JSON.
	- `resource: "context"` with optional `scopeRef` for context metadata and term summaries. Omit scope for global context.
	- `resource: "contextTerm"` with `term` and optional `scopeRef` for one term's metadata.
	- `resource: "instructionSource"` with `key` for the current owner's source metadata at the running CLI release.
	- `resource: "issueBreakdown"` with `action: "show"` and `draftId`, or `action: "latest"` and `targetId`, for stored draft metadata.
- Follow returned `reads.body` references for complete text. Context term summaries provide their own read references. Draft metadata retains the stored draft and snapshot identities. Use `issue_breakdown_preview({ draftId })` for its complete issue specifications.
- Metadata reads do not return authored bodies or implicitly load an initiative graph. Use **Resource Body Read**, **Relation Query**, and **Initiative Read** explicitly. Runtime loaders continue to use `instruction_retrieve`.
- Requests reject unsupported resource combinations before storage access. Reads use the same authorization, tenant, workspace, and instruction-owner selection as other MCP operations. Keep that selection when you use the CLI fallback.

### Entity Body Read

**Kind:** Read.

- MCP: `resource_body({ request: { resource: "entity", entityId, revision? } })`.
- CLI fallback: `agent-logbook tool resource_body '{"request":{"resource":"entity","entityId":"<reference>"}}'`. Add `"revision":<revision>` to `request` for a historical body.
- Omit `revision` for the current body. Set it for a historical body.
- The first text block contains JSON metadata: `reference` and `revision`. A small body is the second text block, as Markdown. A large body is a result file: the metadata has `file`. See **Result Files**. Responses do not duplicate the body in `structuredContent`.
- Read the whole body before use. An empty body is complete.
- Unavailable bodies and revisions return errors without partial Markdown. Use a file tool only for the result file that the tool names.

### Resource Body Read

**Kind:** Read.

- MCP: `resource_body({ request })`. This is the shared read-only tool for complete resource text. Use the resource variant and its identifiers:
	- `resource: "entity"` with `entityId` for an entity body.
	- `resource: "planEntry"` with `entryId` for a Plan-entry body.
	- `resource: "context"` with optional `scopeRef` for a context summary.
	- `resource: "contextTerm"` with `term` and optional `scopeRef` for a term definition.
	- `resource: "comment"` with `commentId` for a comment body.
	- `resource: "instructionSource"` with `key` for unexpanded instruction-source Markdown.
- Put optional `revision` inside `request`. Omit revision for current text. Retain a selected historical revision on every call.
- The first text block contains metadata with resource kind, canonical reference, revision, tenant, and scope. Instruction-source metadata also identifies the owner, requesting release, and source revision. A small body is the second text block, as Markdown. A large body is a result file, and the metadata has `file`. See **Result Files**. The body is not duplicated in `structuredContent`.
- Read the whole body before use. An empty body is complete.
- Invalid resource combinations and unavailable revisions return errors without partial text.
- Instruction source reads do not expand fragments. Continue to use `instruction_retrieve` for complete assembled skill and agent instructions. Runtime loaders must not use `resource_body`.
- CLI fallback: `agent-logbook tool resource_body '{"request":{...}}'` with the same request. Keep the same project, tenant, and database selection.

### Resource Collection Read

**Kind:** Read.

- MCP: `resource_list({ request })`. Put the resource kind and its required identifiers inside `request`.
- Supported requests: `resource: "entity"` with required `kind` and optional `statuses`, `parentId`, and `limit`; `resource: "orphanEntity"` with optional `kind`; `resource: "planEntry"` with required `planId`; `resource: "context"` with `view: "list"` or `view: "directory"`; `resource: "comment"` with required `issueId`; `resource: "instructionSource"`; and `resource: "tenant"`.
- Every collection returns the complete list in one result. A large list is a result file. See **Result Files**.
- Instruction catalogs return `version` and `items`. Items use ascending stable-key order and exclude source bodies. For the complete source of an item, use `resource_body` with `resource: "instructionSource"` and the `key` of the item.
- Complete bodies and metadata remain available through returned read references. Lists are live reads, not snapshots.
- CLI fallback: `agent-logbook tool resource_list '{"request":{...}}'` with the same request, for example `agent-logbook tool resource_list '{"request":{"resource":"orphanEntity"}}'`. Keep the same scope and database selection.

### Entity List

**Kind:** Read.

- MCP: `resource_list({ request: { resource: "entity", kind, statuses?, parentId?, limit? } })`.
- CLI fallback: `agent-logbook tool resource_list '{"request":{"resource":"entity","kind":"<kind>"}}'`. Add `statuses`, `parentId`, and `limit` to `request` as in the MCP input.
- MCP returns `entities` summaries. A large result is a result file. See **Result Files**. `limit` is a maximum item count.
- Summaries use ascending immutable entity ID order. Use each summary's `reads.body` for complete Markdown. Large bodies are not part of the list.
- Keep the same project, tenant, and database selection when you use the CLI fallback.

### Relation Query

**Kind:** Read.

- MCP: `relation_query({ entityId, direction?, types? })`.
- CLI fallback: `agent-logbook tool relation_query '{"entityId":"<entityId>"}'`. Add `direction` and `types` as in the MCP input.
- MCP returns entity identity, `incoming` and `outgoing` relation summaries, and linked `planEntries` summaries, in one result. A large result is a result file. See **Result Files**. Bodies are not part of this result. Plan provenance retains the storage contract: it is included independently of entity-relation direction and type filters.
- Summary keys use ascending JSON-encoded tuples of section, relation type, and immutable related-item ID. Sections are `incoming`, `outgoing`, and `planEntries`; Plan provenance uses `informs` as its key type.
- Use **Resource Metadata Read** with `resource: "entity"` for related entity metadata and **Resource Body Read** for complete Markdown. Plan-entry summaries provide body and complete detail read references.
- Keep the same project, tenant, and database selection when you use the CLI fallback.

### Initiative Read

**Kind:** Read.

- MCP: `initiative_bundle({ initiativeId })`.
- CLI fallback: `agent-logbook tool initiative_bundle '{"initiativeId":"<initiativeId>"}'`.
- Use this operation explicitly for the initiative graph. `resource_show` does not load or return the bundle.
- The result contains initiative metadata and every summary section: `entities`, `prds`, `userStories`, `adrs`, `issues`, `fixLinks`, `subIssueLinks`, `blockerLinks`, `constrainsLinks`, and `versionCoverage`. A large result is a result file. See **Result Files**.
- Entity and relation endpoints are summaries, not authored bodies. Follow their `reads.body` references through **Resource Body Read** for complete Markdown.
- The result reads current data, not a snapshot. Keep the same project, tenant, and database selection for CLI fallback.

### Next Work

**Kind:** Read.

- MCP: `entity_next_work({ scopeId, limit? })`.
- CLI fallback: `agent-logbook tool entity_next_work '{"scopeId":"<initiativeOrDescendantId>"}'`.
- The operation resolves the requested scope to its owning initiative. It returns up to five next-in-line candidates by default. Set `limit` from one to 20 only when a different candidate count is needed. The limit applies to `available` only.
- Each response contains `initiative`, `available`, `blocked`, `counts`, and `hasMore`. `blocked` contains every unfinished issue that has open blockers. `counts.available` and `counts.blocked` are initiative-wide totals. `hasMore` means that other available issues exist outside the returned list. There is no server recommendation.
- Candidates use descending `unfinishedUnblockCount`, then ascending immutable issue ID. Blocked issues use the same order. Each item contains issue summary metadata, body-read references, its unfinished-unblock count, `blockers` (the references of its open blockers and unfinished decomposed children), and `unblocks` (the references of the unfinished issues that wait for it). Availability and parent-child blocker rules remain unchanged.
- The calling skill chooses the recommendation from these candidates. Follow finalist body-read references only when authored outcomes are needed for comparison. Do not read every available issue or increase the limit only because `hasMore` is true.
- Zero available issues with a positive blocked count means blocked work. Both counts at zero mean that no unfinished, non-deferred issues remain. Use the `blockers` of each `blocked` item for blocker diagnostics.
- Reads use current work state, not a snapshot. Read again after work-state changes. Invalid limits return errors without partial candidates. Keep the same project, tenant, and database selection for the CLI fallback.

### Context Read

**Kind:** Read.

- MCP: `resource_show({ request: { resource: "context", scopeRef? } })`, `resource_list({ request: { resource: "context", view: "directory" } })`, `context_search({ query?, view?, termsOnly? })`, or `context_conflicts({ query?, view? })`.
- Use **Resource Metadata Read** with `resource: "contextTerm"`, `term`, and optional `scopeRef` for one term. Follow returned body references to read context summaries and term definitions in full before use.
- Collection MCP reads: `resource_list({ request: { resource: "context", view: "list" | "directory" } })` and `context_search({ query?, view?, termsOnly? })`. Each returns the complete result. A large result is a result file. See **Result Files**. In directory and search results, `shared` is the shared section; `initiatives`, `terms`, and `duplicateTerms` follow it. Set `termsOnly: true` in `context_search` to get only `query`, `view`, `conflictsOnly`, `terms`, and `duplicateTerms`.
- A list contains context metadata and term counts. A directory or search result contains context metadata and term-source summaries, not context bodies or definitions. Follow each `reads.body` reference through **Resource Body Read** for complete text. Keep the selected revision and scope from the reference.
- Lists use ascending immutable context-key order. Directory and search use ascending JSON tuples of section and context key or normalized term, with term spelling as a tie-breaker.
- These are live reads, not a snapshot.
- CLI fallback: run the same MCP read through `agent-logbook tool`, for example `agent-logbook tool context_search '{"query":"<query>"}'` or `agent-logbook tool resource_show '{"request":{"resource":"context","scopeRef":"<scope>"}}'`.

### Context Write

**Kind:** Write.

- MCP: `resource_create({ request: { resource: "context", scopeRef?, title, summary, expectedRevision?, expectedContentHash? } })`, `context_term_define({ scopeRef?, term, definition, avoid?, expectedRevision?, expectedContentHash? })`, or `resource_delete({ request: { resource: "contextTerm", action: "delete", scopeRef?, term, expectedRevision?, expectedContentHash? } })`.
- CLI fallback: run the same MCP call through `agent-logbook tool`, for example `agent-logbook tool context_term_define -` with `{ "term": "<term>", "definition": "<definition>", "scopeRef": "<scope>" }` on standard input.

### Entity Create And Edit

**Kind:** Write.

- MCP create: `resource_create({ request: { resource: "entity", kind, title, body?, parentId?, status?, category?, priority?, type?, links? } })`.
- MCP edit: first use the **Entity Read** recipe, then call `resource_edit({ request: { resource: "entity", entityId, title?, body?, category?, priority?, type?, expectedRevision, expectedContentHash } })`.
- CLI fallback: `agent-logbook tool resource_create -` or `agent-logbook tool resource_edit -` with the same JSON input on standard input.

### Entity State And Structure

**Kind:** Write.

- MCP: `entity_status({ entityId, status })`, `entity_move({ entityId, newParentId })`, or `entity_archive({ entityId })`.
- CLI fallback: `agent-logbook tool entity_status '{"entityId":"<entityId>","status":"<status>"}'`, `agent-logbook tool entity_move '{"entityId":"<entityId>","newParentId":"<newParentId>"}'`, or `agent-logbook tool entity_archive '{"entityId":"<entityId>"}'`.

### Entity Relations

**Kind:** Write.

- MCP: `relation_link({ fromId, relationType, toId })` or `relation_unlink({ fromId, relationType, toId })`.
- CLI fallback: `agent-logbook tool relation_link '{"fromId":"<fromId>","relationType":"<relationType>","toId":"<toId>"}'`, or `agent-logbook tool relation_unlink` with the same input.
- For dependencies, `A blocks B` means B cannot start until A is done. The blocker is the source and the blocked issue is the target. If B is blocked by A, link A with `blocks` to B.

### Plan Entry Read

**Kind:** Read.

- MCP: `resource_list({ request: { resource: "planEntry", planId } })` or `resource_history({ request: { resource: "planEntry", action: "list", entryId } })`.
- Both operations return the complete list of summaries in one result. A large result is a result file. See **Result Files**.
- Lists use ascending immutable entry ID order. History uses ascending revision order. Summaries retain identity, role, lifecycle state, revision, and linked-record references. Bodies are separate. Use each summary's `reads.body` and `reads.details` for complete body and metadata reads.
- These reads are current data, not a snapshot. They do not change Plan confirmation or issue-breakdown approval snapshots.
- CLI fallback: `agent-logbook tool resource_list '{"request":{"resource":"planEntry","planId":"<planId>"}}'` or `agent-logbook tool resource_history '{"request":{"resource":"planEntry","action":"list","entryId":"<entryId>"}}'`.

### Plan Entry Detail Read

**Kind:** Read.

- MCP: `resource_body({ request: { resource: "planEntry", entryId, revision? } })` for Markdown, or `resource_show({ request: { resource: "planEntry", view: "details", entryId, revision? } })` for complete metadata, including link and supersession collections. Omit `view`, or set `view: "summary"`, for current summary metadata and read references.
- The first text block is metadata. A small document is the second text block. A large document is a result file, and the metadata has `file`. See **Result Files**. Content is not duplicated in `structuredContent`. Omit revision for current content, or retain the selected revision from a summary on every call.
- Read the whole document before use. Metadata (`view: "details"`) is JSON: parse it after you read all of it.
- Unavailable revisions return errors without partial content.
- CLI fallback: `agent-logbook tool resource_body` or `agent-logbook tool resource_show` with the same request. Keep the same project, tenant, and database selection.

### Plan Entry Write

**Kind:** Write.

- MCP: `resource_create({ request: { resource: "planEntry", planId, role, body, scopeDirection?, referencedEntityIds?, supersededEntryIds? } })`, `resource_edit({ request: { resource: "planEntry", entryId, body, expectedRevision, expectedContentHash } })`, or `resource_delete({ request: { resource: "planEntry", action: "delete", entryId, expectedRevision, expectedContentHash } })`.
- CLI fallback: `agent-logbook tool resource_create -`, `agent-logbook tool resource_edit -`, or `agent-logbook tool resource_delete -` with the same JSON input on standard input.

### Plan Entry Issue Link

**Kind:** Write.

- MCP: `plan_entry_entity_link({ entryId, targetId })` or `plan_entry_entity_unlink({ entryId, targetId })`.
- CLI fallback: `agent-logbook tool relation_link '{"fromId":"<planEntryId>","relationType":"informs","toId":"<targetId>"}'`, or `agent-logbook tool relation_unlink` with the same input.
- The target must be an active entity in the current project.

### Issue Breakdown

**Kind:** Write.

- MCP create: `issue_breakdown_create({ targetId, issues })`.
- MCP read: `resource_show({ request: { resource: "issueBreakdown", action: "show", draftId } })` or `resource_show({ request: { resource: "issueBreakdown", action: "latest", targetId } })`. These return metadata, not issue specifications. The preview returns the issue specifications.
- MCP preview: `issue_breakdown_preview({ draftId })`.
- MCP approve: `issue_breakdown_approve({ draftId, snapshotDigest })`.
- CLI fallback: run the same MCP calls through `agent-logbook tool`, for example `agent-logbook tool issue_breakdown_create -` with `{ "targetId": "<targetId>", "issues": [...] }` on standard input, or `agent-logbook tool issue_breakdown_approve '{"draftId":"<draftId>","snapshotDigest":"<digest>"}'`.
- Each proposed issue requires `key`, `title`, `outcome`, `workMode`, `scope`, `acceptanceCriteria`, and `relationReferences`. `parentKey` is optional.
- Use optional `planEntryIds` to identify the active Plan entries that inform each proposed issue. Approval creates these `informs` links with the issue graph in one transaction.
- For a proposed `blocks` relation, place the relation reference on the blocker and set its target to the blocked issue. Before draft creation, express every dependency as `blocker -> blocked` and verify that each dependent has the required incoming blockers.
- Creating a draft does not create issue records. Approval creates the complete graph only when the digest matches the reviewed snapshot.

### Plan Preview

**Kind:** Write.

- MCP preview: `plan_preview({ planId })`.
- MCP confirm: `plan_confirm({ planId, snapshotDigest })`.
- CLI fallback: unavailable. Use the MCP tools.

### Issue Comment Read

**Kind:** Read.

- MCP list: `resource_list({ request: { resource: "comment", issueId } })`. The result has every comment in ascending creation-time and reference order, `users`, and `total`. A large result is a result file. See **Result Files**.
- MCP history: `resource_history({ request: { resource: "comment", action: "list", commentId } })`. The result has every revision in ascending revision order.
- Both operations return summaries. Bodies are separate.
- These are live reads, not a snapshot. Edits use current metadata, and `headRevision` can change.
- CLI fallback: `agent-logbook tool resource_list '{"request":{"resource":"comment","issueId":"<issueId>"}}'` or `agent-logbook tool resource_history '{"request":{"resource":"comment","action":"list","commentId":"<commentId>"}}'`.

### Issue Comment Body Read

**Kind:** Read.

- MCP: `resource_body({ request: { resource: "comment", commentId, revision? } })`. Use the body-read reference from a summary to retain its selected revision. Omit `revision` to read the current body.
- The first text block is JSON metadata. A small body is the second text block, as Markdown. A large body is a result file, and the metadata has `file`. See **Result Files**. Read the whole body before use.
- Unavailable revisions return an error with no body.
- CLI fallback: `agent-logbook tool resource_body` with the same request.

### Issue Comment Write

**Kind:** Write.

- MCP: `resource_create({ request: { resource: "comment", issueId, body, referencedIssueIds? } })`, `resource_edit({ request: { resource: "comment", commentId, body, referencedIssueIds?, expectedRevision, expectedContentHash } })`, or `resource_delete({ request: { resource: "comment", action: "delete", commentId, expectedRevision, expectedContentHash } })`.
- CLI fallback: `agent-logbook tool resource_create -`, `agent-logbook tool resource_edit -`, or `agent-logbook tool resource_delete -` with the same JSON input on standard input.

### Revision Read

**Kind:** Read.

- MCP: `resource_history({ request })`. Select one supported revision operation:
	- `resource: "entity"`, `action: "revision"`, `entityId`, and `revision` for selected entity metadata.
	- `resource: "context"`, `action: "revision"`, optional `scopeRef`, and `revision` for selected context metadata.
	- `resource: "contextTerm"`, `action: "revision"`, optional `scopeRef`, `term`, and `revision` for selected term metadata.
	- `resource: "instructionSource"`, `action: "list"`, and `key` for saved source revision summaries in ascending revision order.
	- `resource: "instructionSource"`, `action: "revision"`, `key`, and `revision` for selected source metadata.
- Comment and Plan-entry revision lists use the **Issue Comment Read** and **Plan Entry Read** recipes. Other resource kinds do not provide revision lists. Unsupported requests fail before storage opens.
- Selected revisions return metadata and `reads.body` references, not historical text. Follow the registered `resource_body` reference with its selected revision. Retain target and head revision meanings, canonical references, and lifecycle state. Instruction source remains unexpanded; runtime loaders continue to use `instruction_retrieve`.
- Histories are live reads, not snapshots. Later revisions can appear. A large history is a result file. See **Result Files**. Invalid requests return errors.
- CLI fallback: `agent-logbook tool resource_history` with the same request, for example `agent-logbook tool resource_history '{"request":{"resource":"entity","action":"revision","entityId":"<entityId>","revision":<revision>}}'`.
- Instruction CLI fallback: `agent-logbook instruction history <key> --json` or `agent-logbook instruction revision <key> --revision <revision> --json`. Keep the same tenant, workspace, database, and owner selection.
- Use **Resource Body Read** for complete historical Markdown. Keep the selected revision. Restore operations and writes remain separate.

### Instruction Inspect

**Kind:** Read.

- MCP comparison: `instruction_inspect({ request: { action: "compare", key } })`. The first text block contains metadata with `format: "json"`. A small comparison is the second text block, as JSON text. A large comparison is a result file, and the metadata has `file`. See **Result Files**. Parse the complete JSON.
- Comparison includes complete current and default sources, differences, and release information. Do not use incomplete JSON.
- MCP dependencies: `instruction_inspect({ request: { action: "dependencies", key } })`. The result has `dependencies`, `affectedInstructions`, and `modifiedFragments`, each in stable key order. A large result is a result file.
- Dependencies are a live read, not a snapshot.
- CLI fallback: `agent-logbook instruction compare <key> --json` or `agent-logbook instruction dependencies <key> --json`. Keep the same tenant, workspace, database, and owner selection. These complete CLI reads are unchanged.
- Pending preview remains `instruction_inspect({ request: { action: "preview", key, changes } })`. Runtime instruction loaders continue to use `instruction_retrieve`.

### Entity Restore

**Kind:** Destructive write.

- MCP: first call `entity_restore_inspect({ entityId, revision })`, then call `entity_restore({ entityId, revision, confirmationToken })` with its token.
- CLI fallback: `agent-logbook tool entity_restore_inspect '{"entityId":"<entityId>","revision":<revision>}'`, then `agent-logbook tool entity_restore '{"entityId":"<entityId>","revision":<revision>,"confirmationToken":"<token>"}'`.

### Context Restore

**Kind:** Destructive write.

- MCP: unavailable.
- CLI fallback: unavailable.

### Handoff Read

**Kind:** Read.

- MCP: `resource_list({ request: { resource: "entity", kind: "handoff" } })`, `relation_query({ entityId: handoffId, direction: "outgoing", types: ["handsOff"] })`, then `resource_show({ request: { resource: "entity", reference: handoffId } })` and its body read.
- CLI fallback: run the same three reads through `agent-logbook tool`: `resource_list`, `relation_query`, then `resource_show`.

### Handoff Write

**Kind:** Write.

- MCP: `resource_create({ request: { resource: "entity", kind: "handoff", title, body, links: [{ relationType: "handsOff", targetId: focusId }] } })`.
- CLI fallback: `agent-logbook tool resource_create -` with the same JSON input on standard input.

### Host Operations

**Kind:** Host.

These operations have no MCP equivalent. Use the plugin manager of the agent host (Claude Code, GitHub Copilot, Codex or Antigravity) for plugin lifecycle operations. Use `agent-logbook start`, `agent-logbook status` and `agent-logbook stop` for the Local API host and the live site. A tool call fails when the host does not run. Tell the user to run `agent-logbook start`; do not start it yourself.

## Record body recipes

Before you create or replace authored body content, identify the record type and read its matching recipe from the catalog below.

<!-- include:fragment/recipes/readme -->

- When the catalog has a recipe for the record type, use that recipe for the body. This applies to context summaries, context terms, entities, handoffs, issue comments, and Pioneer records.
- Do this before the **Entity Create And Edit** recipe, **Context Write** recipe, **Plan Entry Write** recipe, **Issue Comment Write** recipe, or **Handoff Write** recipe creates or replaces a body.
- Tracker actions that do not create or replace a body do not need a recipe.

## Current contracts replace obsolete tests

Do not keep old behavior or compatibility paths only because an old test expects them. When the active issue or a relevant ADR replaces behavior, update or remove the old implementation and its tests. Keep them only when a current compatibility or migration requirement says so.

## Resolve scope efficiently

Use compact, server-selected reads for routine discovery and graph navigation:

- Run the **Entity List** recipe to find candidates by kind. Narrow by status, parent, or limit when the scope is known.
- Run the **Relation Query** recipe with direction and type filters when the skill needs a specific edge set.
- Run the **Entity Read** recipe only when the skill needs an authored body or full stored record.
- Run the **Initiative Read** recipe only for a planned initiative-wide view. Do not use it for routine discovery or blocker checks.
- Prefer the structured MCP result directly. Do not parse presentation text or add downstream filtering that an MCP input can express.

To resume work, run the **Handoff Read** recipe.

## Context is database-backed

The canonical glossary lives in the `agent-logbook` database. Do not treat a raw `CONTEXT.md` or `CONTEXT-MAP.md` file as a source of truth.

- Run the **Context Read** recipe before you use project-specific terms.
- Run the **Context Read** recipe with its search or conflict input for project-wide discovery and before you standardize an ambiguous term.
- Run the **Context Write** recipe to create missing project or initiative context with authored title and body content.
- Run the **Context Write** recipe to save resolved terms right away or remove obsolete terms when the current glossary replaces them.
- Keep the shared context free of implementation detail. It is a glossary, not a specification and not a scratch pad.

## Referenced instruction documents

Local Markdown links are references, not includes. When a linked document is required, use `instruction_retrieve` to read it from the database. Do not assume that the installed plugin contains its source file.

Instruction retrieval returns a document, not a structured tracker result. The first text block contains JSON metadata. A small document is the second text block, as Markdown. A large document is a result file: the metadata has `file.path`, and you read the whole file with a file tool before use. Required fragments are already included. Use a file tool only for the file that `instruction_retrieve` names; do not use shell commands or other local files to retrieve instructions. On a failure, stop and report it. Do not use cached, bundled, or older-default instructions as a fallback.

Use the exact key from the linked document's **Referenced Instruction Keys** section. Each section names its source instruction. Do not resolve a relative link from the skill that included that source. Do not remove a directory or change its spelling. For example, `./CONTEXT-FORMAT.md` in `skill/domain-modeling` uses `fragment/domain-modeling/context-format`, not `fragment/context-format` or `fragment/domain-modelling/context-format`.

Use a fragment key for a supporting document. The key is its path relative to the canonical `skills` directory, without `.md`, in lowercase. For example, read the issue recipe with `instruction_retrieve({ "key": "fragment/recipes/issue" })` and TDD test guidance with `instruction_retrieve({ "key": "fragment/tdd/tests" })`. Use `skill/<name>` for another skill. If no key table is present, use **Resource Collection Read** with `resource: "instructionSource"` to find the exact key before retrieval. Do not guess a key from a filename.

## Preserve continuity

When work must resume in another session, run the **Handoff Write** recipe to create a graph entity that targets the active issue, user story, PRD, ADR, or initiative. Do not create a sidecar handoff file.