# Test layout: which tests check the database

This page is the work list for the tests of `logbook-net` that touch a database. It is the input for the issues that convert the Api, Cli, ProductionApi, Client, Hosting and Core tests.

## Rule

`tests/AgentLogbook.Storage.Postgres.Tests` is the only test project that checks database behavior. Database behavior is: ordering, row-level security, constraints, transactions and rollback, migration, search, paging, tenant isolation, owner isolation, and the shape of the schema and the roles.

Every other test project checks handler or process behavior. A handler or process test uses a fake store (`ApiHostOptions.Stores`, the interfaces in `src/AgentLogbook.Storage`), not a real database.

The storage project starts one PostgreSQL container for the run. Each test makes its own database and drops it at the end. The project does not use `AGENT_LOGBOOK_TEST_PG_URL`.

## Codes

| Code | Meaning |
| --- | --- |
| M | Handler or process behavior. A fake store can check it. |
| D | Database behavior. A storage test checks it (named in the row). Convert the test to a fake store and keep only the handler part. |
| N | The test uses no real database. Leave it as it is. |
| G | A gap that needs a decision. See "Open gaps". |

## Storage test names

The short names below stand for test classes in `tests/AgentLogbook.Storage.Postgres.Tests`.

| Short name | File |
| --- | --- |
| Entity | `EntityStoreTests.cs` |
| Lifecycle | `EntityLifecycleStoreTests.cs` |
| Query | `EntityQueryCompatibilityTests.cs` |
| Relation | `RelationStoreTests.cs` |
| Comment | `IssueCommentStoreTests.cs` |
| Plan | `PlanEntryStoreTests.cs` |
| Breakdown | `IssueBreakdownStoreTests.cs` |
| Context | `ContextStoreTests.cs` |
| Search | `SearchStoreTests.cs` |
| Orphan | `OrphanStoreTests.cs` |
| Project | `ProjectReadStoreTests.cs` |
| Workspace | `WorkspaceInitializerTests.cs` |
| Settings | `ProspectorSettingsStoreTests.cs` |
| Tenant | `TenantAdminStoreTests.cs` |
| Chain | `CanonicalChainStoreTests.cs` |
| Bundle | `MigrationBundleStoreTests.cs` |
| Instruction | `InstructionStoreTests.cs` |
| InstructionEdit | `InstructionEditStoreTests.cs` (new, through `IInstructionStore`) |
| Schema | `PostgresSchemaInitializerTests.cs` |
| Migration | `PostgresMigrationTests.cs` |
| RuntimeRole | `PostgresRuntimeRoleTests.cs` (new) |
| Compose | `LocalPostgresComposeTests.cs` |

## Part 1: database behavior and the storage test that checks it

| Database behavior | Storage test |
| --- | --- |
| Entity create: identity, hashes, first revision, trimmed title, status override, workflow rules, initial links roll back | Entity: `A_created_entity_keeps_its_identity_literal_hash_nulls_and_first_revision`, `The_first_revision_hash_is_the_hash_of_the_canonical_state_with_the_structural_parent`, `A_title_is_trimmed_before_it_is_stored_and_hashed`, `The_status_override_is_checked_against_the_kind_and_a_plan_always_starts_as_draft`, `A_request_that_breaks_a_workflow_rule_fails_with_the_message_of_the_rule_and_writes_nothing`, `Initial_links_are_created_with_the_entity_and_a_refused_link_leaves_nothing_behind` |
| Entity read, list order by id, derived status, query filters, total before the limit, open blockers | Entity: `A_list_is_ordered_by_id_carries_derived_statuses_and_knows_only_real_kinds`, `A_query_filters_by_derived_status_and_parent_and_reports_the_total_before_the_limit`, `A_query_with_an_unknown_parent_or_no_match_is_empty_and_issue_results_carry_open_blockers`, `A_query_for_an_unknown_kind_fails`, `Details_show_the_relations_the_derived_status_and_for_an_issue_an_empty_comment_page`, `Details_of_a_missing_entity_fail` |
| Order of results by compatibility | Query: `Completed_issues_take_the_places_of_completed_issues_in_the_order_of_their_compatibility_and_open_issues_keep_theirs`, `The_exact_commit_ranks_before_the_limit_and_a_diagnostic_keeps_the_normal_order_with_unknown_compatibility`, `A_query_without_a_retrieval_context_or_for_another_kind_reports_no_compatibility` |
| Tenant isolation of entities | Entity: `A_tenant_cannot_read_or_list_the_entities_of_another_tenant`; Schema: `The_runtime_role_sees_only_the_rows_of_its_tenant`, `Every_tenant_table_forces_row_level_security_with_a_tenant_policy` |
| Project isolation | Entity: `A_workspace_with_an_identity_sees_only_the_entities_of_its_project`, `A_project_identity_that_is_a_direct_selector_keeps_the_parent_inside_that_project`, `An_entity_created_under_a_parent_of_another_project_joins_the_project_of_the_parent`; Plan: `A_plan_entry_of_another_project_is_not_found`; Comment: `A_comment_needs_an_issue_of_the_project_and_a_body_and_issues_of_the_project_to_reference`; Project: `The_project_snapshot_holds_only_what_the_project_reaches_and_a_missing_project_is_unavailable` |
| Tombstones, delete and restore | Entity: `A_tombstoned_entity_is_not_found_listed_queried_or_used_as_a_parent`; Lifecycle: `A_deleted_entity_is_a_tombstone_that_history_reads_and_restore_brings_back`, `An_entity_with_outgoing_relations_cannot_be_deleted`, `A_restore_with_a_stale_head_fails_with_a_conflict` |
| Edit, stale revision, history, status, archive, move | Lifecycle: `An_edit_writes_one_revision_and_the_history_reads_every_state_back`, `A_stale_edit_fails_with_the_current_revision_and_hash`, `An_edit_without_a_field_or_with_an_invalid_value_is_refused`, `A_status_change_records_the_previous_status_and_the_chain_restores_it`, `An_issue_with_an_open_blocker_or_sub_issue_cannot_start_or_finish`, `A_derived_status_cannot_be_set_directly`, `Archive_sets_the_closing_status_of_the_kind`, `A_move_changes_the_parent_and_the_history_keeps_the_old_one`, `A_move_under_itself_a_descendant_or_a_wrong_kind_is_refused`, `A_revision_out_of_range_or_an_unknown_entity_fails_with_a_typed_reason` |
| Relations: link, unlink, cycle, forbidden pair, orphan guard, both ends | Relation: all four tests; Project: `Applying_relations_adds_only_the_new_ones` |
| Orphans: ordered by id, filtered by kind | Orphan: both tests |
| Concurrent creates give distinct short references | Entity: `Parallel_creates_in_one_tenant_all_succeed_with_distinct_short_references`; Workspace: `Concurrent_first_calls_for_one_identity_register_one_project` |
| Initiative bundle (what an initiative reaches, with links) | Entity: `An_initiative_bundle_holds_what_the_initiative_reaches_with_the_links_between_them`, `An_initiative_bundle_of_something_else_or_of_nothing_fails` |
| Issue comments: order, paging (50 and cursor), references, tombstone, history | Comment: all seven tests |
| Plan entries: paging, supersede, confirmation digest, reopen, coverage, tombstone, history | Plan: all fourteen tests |
| Issue breakdown: supersede, approval, atomic create, stale digest | Breakdown: all six tests |
| Context and glossary: heads, restore, tombstone, directory merge, depth | Context: all seven tests; Chain: `Term_and_glossary_reads_and_restores_record_their_depth` |
| Search: every source type, project scope, tenant scope, deleted records hidden, bad query states | Search: all four tests |
| Workspace: default and own project and epic, ambiguity, per-tenant counters | Workspace: all eight tests |
| Project summary, tabs, snapshot, snapshot signature, user directory | Project: all nine tests |
| Project settings (prospector) | Settings: all four tests |
| Tenant list, delete, rename, own-tenant guard, display name | Tenant: all six tests |
| Canonical chains: export, import, advance, divergence, tamper, rollback, depth diagnostics | Chain: all fourteen tests |
| Migration bundle: export, import into an empty tenant, count, rollback, owner of personal instructions, project restore | Bundle: all nine tests |
| Instruction defaults: release is immutable, import once, owner rows only, personal fragment against a release key | Instruction: `An_import_installs_a_release_once_and_a_release_never_changes`, `The_runtime_role_reads_the_defaults_and_only_the_rows_of_its_owner`, `A_personal_fragment_that_has_the_key_of_a_release_default_is_refused` |
| Instruction save: join of frontmatter and body, revision, stale revision, include rules | InstructionEdit: `A_save_stores_the_join_of_frontmatter_and_body_and_a_stale_revision_names_the_stored_source`, `A_save_that_breaks_the_include_rules_is_refused_and_changes_nothing` |
| Instruction owner isolation (row-level security on owner rows) | InstructionEdit: `The_edits_and_fragments_of_one_owner_stay_invisible_to_another_owner_and_another_tenant`; Instruction: `The_runtime_role_reads_the_defaults_and_only_the_rows_of_its_owner` |
| Personal fragment: create, duplicate, protected while referenced, remove, create again | InstructionEdit: `A_personal_fragment_is_created_protected_while_referenced_removed_and_created_again_with_the_next_revision` |
| Instruction commit: all or none, owner rows only | InstructionEdit: `A_commit_writes_every_change_or_none_and_works_on_the_rows_of_its_owner_only` |
| Instruction commit rolls back when the database refuses a later write | InstructionEdit: `A_commit_whose_later_write_fails_in_the_database_rolls_back_its_first_write` |
| Instruction compare and dependency inspection | InstructionEdit: `Compare_and_dependency_inspection_follow_the_saved_sources` |
| Instruction history, read revision, restore | InstructionEdit: `The_history_lists_saved_revisions_newest_first_and_a_restore_saves_an_older_text_as_the_next_revision` |
| Instruction reset: default as the next revision, release rows never change | InstructionEdit: `A_reset_writes_the_default_as_the_next_revision_and_never_changes_the_release` |
| Instruction Reset All: complete set, conflict, other owner untouched | InstructionEdit: `Reset_All_checks_the_complete_set_resets_it_and_leaves_the_rows_of_another_owner` |
| Instruction Reset All rolls back after a failed second write | InstructionEdit: `Reset_All_that_fails_after_its_first_write_changes_nothing` |
| Override of an older release reports release changes | InstructionEdit: `An_override_of_an_older_release_reports_what_the_requested_release_changed` |
| Instruction preview stores nothing | InstructionEdit: `A_preview_puts_the_pending_text_in_place_and_stores_nothing` |
| Clean-up of unused development releases (keep the running one, keep a release that an override names, keep plain releases, do nothing without row-level-security bypass) | InstructionEdit: `The_clean_up_removes_the_unused_development_releases_only_and_keeps_the_release_of_the_running_build` |
| Schema: baseline, ledger, final schema, full-text indexes, constraints, foreign or changed schema rejected, failed setup leaves nothing | Schema: all fourteen tests |
| Migrations: order, middle ledger, signature, backfill, concurrent start, rollback, lock per schema | Migration: all eleven tests |
| Runtime role: reviewed table access only, no create right, check fails after `GRANT CREATE` and passes after the repair | Schema: `The_runtime_role_has_only_the_reviewed_table_access`; RuntimeRole: `The_check_fails_while_the_runtime_role_can_create_objects_and_passes_again_after_the_repair` |
| Owner role owns the database and the tables (in the production setup the owner role owns the `public` schema; ProductionDatabaseTests asserts that), migration role has no runtime access | Schema: `The_migration_role_acts_as_the_owner_but_has_no_runtime_access`; RuntimeRole: `The_database_and_its_tables_belong_to_the_owner_role_and_the_ledger_holds_the_baseline_after_the_setup` |
| Local PostgreSQL compose service matches the built-in default; unreachable PostgreSQL fails | Compose: all three tests |
| Direct read-only query (`POST /direct-query`): read-only transaction, one statement, row limit, value types, SQL state | None. See gap G1. |

## Part 2: files that use a database

Paths are under `logbook-net/tests`. A line of the form "`Test_name` (D: ...)" names the storage tests that check the database part of that test.

### AgentLogbook.Api.Tests

Converted by ISS_0R35TNJQDC8MH8Q4R93JJFWNKD: every file below uses fake stores (`FakeStores.cs`, `ApiHostOptions.Stores`) and no database. The only real-database tests are in `RealDatabaseHostStartTests.cs` (see G2). The table keeps the audit of what each file checked before the conversion. A D check was removed from the Api tests because the named storage test covers it; the handler part stayed. The run takes about 7 seconds (it took about 20 seconds before).

| File | What it checks | Code and covering storage test |
| --- | --- | --- |
| `ApiHostTests.cs` | Loopback rule, no-auth provider, health and discovery routes, 405 on other methods. Uses a dead data source. | N (4 tests). Ready probe with a dead source: M (`Live_and_discovery_answer_without_the_database_and_ready_reports_not_ready_when_it_is_down`). |
| `StoreSeamTests.cs` | A host with fake stores serves RPC without a database. | N (2 tests). This is the pattern for the conversions. |
| `RpcEndpointTests.cs` | JSON-RPC envelope: id, null members, params, errors, 401, POST only, method registry. | M (10 tests). Uses a database only as a backing store. |
| `EntityRpcTests.cs` | Summary fields with JSON nulls, details, query, workflow error as server error, tenant from login and project from header, plan confirmation over the wire. | M for the wire shape. D: `A_created_entity_has_the_summary_fields_...`, `Details_carry_comments_...`, `A_query_has_open_blockers_...` (Entity); `Confirming_a_plan_over_the_wire_accepts_only_the_digest_...` (Plan: `Confirmation_accepts_only_the_digest_of_the_current_state`); `The_tenant_comes_from_the_login_and_the_project_from_the_header` (Entity tenant and project isolation tests; the handler part is M). |
| `SiteRoutesTests.cs` | JSON of results with line feed and no cache, 400 on missing parameter, project context, issue comments and plan entries routes. | M. D: `A_record_of_another_project_and_a_tenant_other_than_the_login_are_unavailable`, `The_project_context_route_...`, `The_issue_comments_route_...`, `The_plan_entries_route_...` (Project, Context, Comment, Plan project isolation tests). |
| `SiteMutationRoutesTests.cs` | Mutation route: event and result, 400 on bad write, 5 MB limit, 500 text, event scope of a deleted entity, entity detail route. | M. D: `A_mutation_event_names_the_scope_of_a_deleted_entity_from_before_the_write` and `The_entity_detail_route_answers_unavailable_for_another_project_...` (Lifecycle delete tests; Project isolation). |
| `SiteHostingTests.cs` | Embedded site files, headers, site config, 401 without login, event stream. | M (6 tests). The event stream test writes through a mutation: use a fake store. |
| `SiteInstructionRoutesTests.cs` | Instruction catalog and source routes, save with stale revision, include errors, preview, history, restore, compare, commit, fragment create and remove, Reset All token, 405. | M for token, routes, status codes. D: `A_save_writes_the_body_...`, `A_save_that_breaks_the_include_rules_...`, `Preview_history_revision_restore_compare_dependencies_and_reset_...`, `A_commit_and_a_fragment_create_and_remove_work_...`, `A_Reset_All_after_a_newer_save_...`, `A_Reset_All_with_stale_revisions_...` (InstructionEdit: save, history, commit, fragment, Reset All tests). |
| `InstructionRpcTests.cs` | Retrieve with expanded includes, embedded instructions, personal override and fragment, override of an older release, source split, preview, error messages. | M for the wire shape and error text. D: `A_personal_override_and_a_personal_fragment_...` (Instruction: `The_runtime_role_reads_the_defaults_and_only_the_rows_of_its_owner`; InstructionEdit owner test), `An_override_of_an_older_release_...` (InstructionEdit: `An_override_of_an_older_release_reports_what_the_requested_release_changed`), `A_preview_puts_the_pending_text_...` (InstructionEdit preview test). The include expansion is pure code in `AgentLogbook.Instructions` (N). |
| `InstructionEditRpcTests.cs` | Save, include rules, owner isolation, personal fragments, commit all or none, compare, bad revision numbers, removal and commit by owner, commit rollback, development host release. Also holds the shared helpers `CreateDatabaseAsync`, `StartHostAsync`, `CallAsync`, `StartAsync` that other files use. | M: `A_revision_that_is_not_a_whole_number_is_refused_as_an_invalid_save` (the JSON reader turns a bad number into revision 0). D: `A_save_with_separate_frontmatter_...`, `A_save_that_breaks_the_include_rules_...`, `Edits_of_one_owner_stay_invisible_to_another_owner`, `A_personal_fragment_is_created_protected_...`, `A_commit_writes_every_change_or_none`, `Compare_and_dependency_inspection_...`, `A_removal_and_a_commit_work_on_the_rows_of_their_owner_only`, `A_commit_whose_later_write_fails_rolls_back_its_first_write` (all InstructionEdit, one test each). `The_development_host_installs_a_development_release_...`: D for the release rows (InstructionEdit clean-up test), M for the start (G2). |
| `InstructionHistoryRpcTests.cs` | History order, restore, reset, Reset All, Reset All rollback. | D: all four, each in InstructionEdit (`The_history_lists_...`, `A_reset_writes_the_default_...`, `Reset_All_checks_the_complete_set_...`, `Reset_All_that_fails_after_its_first_write_...`). M: wire shape of errors (`instructionResetAllError`, `currentInspection`). |
| `LocalApiHostDevelopmentInstructionTests.cs` (deleted: its tests moved to `RealDatabaseHostStartTests.cs`) | Local host start on a persistent database: new development release, removal of the old one, release that an override names stays, release start with changed text fails. | D: release rows (InstructionEdit clean-up test; Instruction `An_import_installs_a_release_once_and_a_release_never_changes`). M: `LocalApiHost.StartAsync` calls import and clean-up in the right order (G2). |
| `SearchRoutesTests.cs` | Search route and RPC: whole tenant whatever the project parameter, project scope, capability route, other tenant unsupported, bad request. | M. D: scope and tenant reach (Search: `A_current_project_search_stays_in_its_project_and_a_search_never_crosses_the_tenant`, `Every_source_type_is_found_...`). |
| `SynchronizeRpcTests.cs` | Base64 reverse patches, conflict data, diagnostics keys. | M for base64 and wire keys. D: `The_export_carries_...` (Chain: `A_bundle_moves_every_chain_to_an_empty_tenant_...`), `A_conflict_answers_with_the_stored_head_...` (Chain: `A_divergent_chain_is_refused_with_the_stored_head_and_nothing_is_imported`), `The_diagnostics_name_...` (Chain: `The_export_has_lowercase_hashes_and_the_diagnostics_measure_every_chain_...`). |
| `MigrationRpcTests.cs` | Export sections, import counts, second import refused, personal instructions travel, bad bundle. | M for the sections and bad bundle. D: Bundle (`A_migration_bundle_moves_every_project_and_relation_into_an_empty_tenant_and_a_second_import_fails`, `The_personal_instructions_of_one_owner_move_with_the_bundle_and_stay_hidden_from_other_owners`). |
| `TenantAdminRpcTests.cs` | List, rename, delete of the login tenant only; own-tenant message. | M for the guard message. D: Tenant (all six tests). |
| `IdentityDisplayNameTests.cs` | Display name of the identity reaches the user directory. | M (handler passes the name). D: Project `A_user_is_registered_once_and_a_blank_display_name_keeps_the_stored_one`. |
| `DirectQueryTests.cs` | `POST /direct-query` on a fake `IDirectQueryStore`: rows JSON, empty result, deployment host has no route, store refusal and timeout and failure shapes, loopback and content-type checks, bad request. | M. Converted: the database behavior is in `DirectQueryStoreTests.cs` (storage). `The_started_Local_API_host_serves_...` moved to `RealDatabaseHostStartTests.cs` (G2). |
| `LocalHostControlTests.cs` | Local host process info, stop request rules, no control route on a deployment. | N or M (3 tests). Uses a database only as a backing store. |
| `DevelopmentApiHostTests.cs` | Refuses to start without a shipyard folder, connection string or valid port. | N (2 tests). |
| `ApiPostgresServer.cs` | The shared container of this project. | Removed. `RealDatabaseHostStartTests.cs` has its own server for the five start tests of G2. |

### AgentLogbook.Cli.Tests

All files start the CLI or the MCP server as a process with `LocalPostgresServer` (a second PostgreSQL container). The conversion issue is ISS_7BZWPDCQ3892MBKKS658T15B6R. The database is a backing store here: these tests check process, argument and output behavior. Each D entry needs no new storage test.

| File | What it checks | Code and covering storage test |
| --- | --- | --- |
| `Host/HostCommandTests.cs` | `host` command: status, stop with active request, restart, stale file, foreign process, refused stop, help. Two tests start a slow `SELECT pg_sleep` through the direct query to keep a request active. | M (11 tests). `pg_sleep` is a way to make a slow request: replace it with a fake store that waits. |
| `AutoStart/LocalApiAutoStartTests.cs` | Auto start of the host by a storage command, reuse, no idle stop, concurrent start gives one host, stale files, unrelated process, unreachable PostgreSQL fails fast, bounded log, signals, MCP shares the host. | M (10 tests). `An_unreachable_postgres_fails_fast_...`: M for the message; the database fact is Compose `Unavailable_postgres_fails_explicitly_and_does_not_use_another_database`. |
| `AutoStart/HostReplacementTests.cs` | Replacement of a host of another version, single replacement, same version kept, refused stop, failed start. | M (7 tests). |
| `AutoStart/CliProcess.cs`, `Mcp/McpProcess.cs`, `Serve/ServeProcess.cs`, `Serve/LocalPostgresServer.cs` | Test helpers. | Done: `LocalPostgresServer` is removed. The Cli tests use the fake-store host in `tests/AgentLogbook.Cli.FakeHost`. |
| `Serve/ServeCommandTests.cs` | `serve`: discovery, loopback only, idle, termination signal, unreachable database, tool-less database, stale discovery, second serve, two hosts together, arguments. | M. D: `A_database_that_the_tool_did_not_create_fails_visibly_without_discovery` (Schema: `A_schema_with_unknown_objects_fails_clearly_and_is_left_unchanged`, `A_database_that_the_typescript_storage_made_is_rejected_and_not_adopted`); `Two_hosts_that_start_together_...` (Schema: `Hosts_that_start_together_create_the_schema_once`). |
| `Serve/InitCommandTests.cs` | `init`: workspace of the folder, sentence output, project identity, override URL, errors, help. | M. D: Workspace `An_identity_registers_its_own_project_with_an_epic_once`; Schema `Repeated_startup_is_idempotent`. |
| `Serve/EntityCommandTests.cs` | `create`, `show`, `list`: output formats, filters, workspace isolation, refusal, graph, help. | M. D: `Two_workspaces_do_not_see_each_others_entities` (Entity project isolation); `A_refused_command_...` (Entity workflow rule test); filters (Entity list and query tests). |
| `Serve/TenantCommandTests.cs` | Delete and rename refuse another tenant. | M. D: Tenant `A_call_may_act_on_the_tenant_of_the_login_only_and_the_names_must_differ`. |
| `Serve/SqlCommandTests.cs` | `sql`: rows as JSON, write refused, two statements refused. | G1. M: output formats. D (no storage test yet): `A_write_and_a_missing_statement_fail_...`. |
| `Serve/ExportImportCommandTests.cs` | Archive export and import, non-empty target refused, folder and report output, personal instructions flag. | M for files and flags. D: `An_archive_that_the_export_wrote_restores_...` and `An_import_into_a_tenant_that_holds_records_fails_and_changes_nothing` (Bundle: `A_migration_bundle_moves_every_project_...`, `A_failed_import_writes_nothing`); instructions (Bundle: personal instruction tests). |
| `Serve/InstructionReadCommandTests.cs` | `instruction retrieve, read, list, compare, dependencies, preview, history`: output formats and input checks. | M. D: InstructionEdit (compare, history, preview) and Instruction (retrieve, list). |
| `Serve/InstructionWriteCommandTests.cs` | `instruction save, restore, reset, commit, fragment`: text output, stale save output, confirmation flags, input files. | M. D: InstructionEdit (save, history restore, reset, Reset All, commit, fragment). |
| `Site/SiteCommandTests.cs` | `site` command: foreground and background start, port rules, stop, help. | M (9 tests). Needs a database only because the host needs a store. |
| `Mcp/McpServerTests.cs` | MCP server info, tool list, project identity, resource show, lifecycle tools, tenant rename, next work, initiative bundle, relation, comment, context, plan and breakdown tools, orphan list, plan entry reads, text cut. | M for tool schema, arguments, paging tokens and output text (34 tests). D per test, covered in storage: lifecycle (Lifecycle), `The_tenant_rename_tool_...` (Tenant), `The_next_work_tool_...` (Entity `A_query_with_an_unknown_parent_or_no_match_is_empty_and_issue_results_carry_open_blockers`; the order by unblock count is Client code, M), `The_initiative_bundle_tool_...` (Entity initiative bundle), `The_relation_tools_...` (Relation), `The_comment_tools_...` (Comment), `The_context_*` (Context), `The_plan_tools_...` and `The_plan_entry_reads_...` (Plan), `The_issue_breakdown_*` (Breakdown), `The_orphan_list_...` (Orphan). |
| `Mcp/McpInstructionToolTests.cs` | Instruction read tools and update and reset tools with token. | M. D: InstructionEdit (all tests used by the tools). |

### AgentLogbook.ProductionApi.Tests

The conversion issue is ISS_5NSHW1FXCN8ZZA4RGE20C7TVKW. Done: probes, site, discovery, unreachable database, drain and all auth tests use fake stores (`FakeProduction.cs`). Only `ProductionDatabaseTests.cs` (startup setup, second start, foreign table, role check) uses a PostgreSQL container (`TestDeployment` in `ProductionFixture.cs`). The public schema belongs to the owner role in this setup (the test asserts that), not to `pg_database_owner`.

| Test (`ProductionHostTests.cs`) | What it checks | Code and covering storage test |
| --- | --- | --- |
| `Startup_setup_creates_the_roles_and_schema_and_the_host_serves_the_probes_and_the_site` | Startup order, probes, site, discovery, tokens per role. | M for the probes, site and token use. D: baseline ledger, owner of the database, release import (RuntimeRole `The_database_and_its_tables_belong_to_the_owner_role_and_the_ledger_holds_the_baseline_after_the_setup`, Schema `A_fresh_database_gets_the_final_schema_and_only_the_baseline_ledger_entry`, Instruction `An_import_installs_a_release_once_...`). Setup order needs a real server (G3). |
| `A_second_start_finds_the_current_schema_and_changes_nothing` | Second start. | D: Schema `Repeated_startup_is_idempotent`. |
| `The_host_refuses_to_start_on_a_database_that_it_did_not_create_and_listens_nowhere` | Foreign table stops the start. | M for the error text and no listener. D: Schema `A_schema_with_unknown_objects_fails_clearly_and_is_left_unchanged`. |
| `The_host_reports_not_ready_while_the_database_role_is_not_restricted_and_ready_again_after_the_repair` | Ready probe follows the role check. | M for the probe. D: RuntimeRole `The_check_fails_while_the_runtime_role_can_create_objects_and_passes_again_after_the_repair`. |
| `The_host_reports_not_ready_while_the_database_is_unreachable` | Ready probe with an unreachable host. | M. Needs no real database. |
| `Shutdown_drains_an_active_request_and_never_reports_ready_while_it_stops` | Drain. A table lock keeps the request active. | M. Replace the table lock with a fake store that waits. |
| `Shutdown_reports_failure_when_an_active_request_does_not_finish_before_the_deadline` | Drain deadline. | M. Same replacement. |

### AgentLogbook.Client.Tests, AgentLogbook.Hosting.Tests, AgentLogbook.Core.Tests

These three projects use no real database. Leave them as they are. The conversion issue ISS_5NSHW1FXCN8ZZA4RGE20C7TVKW needs no change here except as the checks below show.

| File | Database use | Code |
| --- | --- | --- |
| `AgentLogbook.Client.Tests/BackendRouterTests.cs` | One test starts an API host with a data source for `127.0.0.1:1` (nothing listens). No query runs. | N. May use a fake store host (`The_default_local_login_uses_the_host_of_the_discovery_file_when_it_answers_its_live_check`). |
| `AgentLogbook.Hosting.Tests/AddAgentLogbookTests.cs` | Checks the Aspire resource model of PostgreSQL. No server starts. | N. |
| `AgentLogbook.Core.Tests/LocalApi/LocalPostgresSelectionTests.cs` | Parses URLs and settings. No server starts. | N. |

`AgentLogbook.Contract.Tests`, `AgentLogbook.AppHost.Tests`, `AgentLogbook.Instructions.Tests` and `AgentLogbook.Api.TestHost` are outside this list.

## Open gaps

| Id | Gap | Proposal |
| --- | --- | --- |
| G1 | Closed. `DirectQuery` (`src/AgentLogbook.Api/DirectQuery.cs`) now calls `IDirectQueryStore` (`src/AgentLogbook.Storage`). `PostgresDirectQueryStore` runs the statement, and `DirectQueryStoreTests` (storage) checks the read-only transaction, one statement, row limit, SQL state and value types. `ApiHostOptions.DirectQueryStore` sets a fake. | `SqlCommandTests` in the Cli project can use a fake store: the conversion issue for the Cli tests does that. |
| G2 | Decided in ISS_0R35TNJQDC8MH8Q4R93JJFWNKD: kept as one real-database class, `RealDatabaseHostStartTests` in `tests/AgentLogbook.Api.Tests` (5 tests: direct query on a started Local API host, new development release and clean-up, release kept by an override, release start with changed text fails, Development API host). The start code builds its own PostgreSQL stores, so a fake store cannot check its order. Open item: put the import and clean-up steps behind a store interface and move these tests to fakes. Original gap: `LocalApiHost.StartAsync` and `DevelopmentApiHost.StartAsync` take a PostgreSQL URL, import the instruction bundle, and run the clean-up. The sequence is host behavior; only the release rows are database behavior (now covered). | Put the import and clean-up behind a store interface, or keep one small start test on a real database in the storage project. Decide in the Api conversion issue. |
| G3 (decided) | `ProductionHost.StartAsync` does the role setup and schema setup on a real server with token login. The role and schema facts are covered in storage. The order of the setup steps is not. | Put the setup steps behind an interface and check the order with a fake, or accept one documented host start test on a real server. Decision: `ProductionDatabaseTests` is the one documented host start test on a real server. It checks the setup order through the order of the token requests. The other host tests use `ProductionHostDependencies.Stores` and `ReadinessCheck` with fake stores. |

## Run time of the storage project

With the new tests, 225 tests pass in about 49 seconds (`dotnet run --project tests/AgentLogbook.Storage.Postgres.Tests --no-build`).
