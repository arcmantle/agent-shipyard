# Release evidence: final verification of the .NET API

Issue: ISS_33K2TRR6CK9CB98B8DC1FBY06W. Date of the run: 2026-12-11. Host: macOS, Apple silicon (arm64), Docker 27.1.1.

## Result

The release gate does not pass yet. The checks that ran on a local machine pass, except the items that this file names (the first whole `dotnet test` run had 40 failures from a PostgreSQL container problem; the same project passed alone). Release mode of the coverage check fails, because 21 surfaces (10 groups) stay in `notYetPorted` and 6 storage groups claim only some tests. The full storage-driver contract has 5 failing tests. One manual host-installation check needs a person. The issue stays in progress. Each open item has a follow-up issue (see "Open items").

## Image that was tested

The CI digest is not available. The image was built on this machine:

```sh
docker build --platform linux/amd64 -f docker/api.Dockerfile -t logbook-net-final-api:local .
```

- Image ID (manifest list digest): `sha256:2273f2e8e314f1fa29b806bf7fc2babafda85d15774dac262caf89c5d2a2416b`
- Platform: linux/amd64. Built from the source of this branch.
- The base images are pinned by their digest in `docker/api.Dockerfile`.

This ID names the local build only. It is not the registry digest of the release image. Cutover must test or compare the digest that CI publishes.

Check: `bun tests/verify-api-image.ts sha256:2273f2e8... --pg-name logbook-net-final-img-pg --pg-port 5487 --env DOTNET_EnableHWIntrinsic=0`. All image checks passed on the second run. The first run failed once at "role registration" (`NpgsqlException`) while another heavy job used the machine, and the same image passed on the next run with no change. The cause of the first failure is not known. The check cannot test Azure itself (principal registration, a real identity token, Entra sign-in). That is the scope of ISS_4M5DR3EDTW81KRPW9QXQXHSYA9.

## 1. Storage-driver contract through HttpStore

The TypeScript contract is `logbook/packages/core/src/features/storage-driver/storage-driver-contract.ts` (167 tests). It ran through the TypeScript `HttpStore` against the .NET API host and PostgreSQL 16 (`postgres:16-alpine`, a database owner without superuser right). The TypeScript packages came from the built `logbook/` checkout (`AGENT_LOGBOOK_TS_ROOT`); its tracked sources are equal to this branch.

| Run | Host | Result |
| --- | --- | --- |
| `tools/check-slices.ts --release`, claimed tests | Local API host | 141 passed, 26 not selected |
| `tools/check-slices.ts --release`, claimed tests | authenticated test host | 18 passed, 149 not selected |
| Full contract, no selection | Local API host (one shared tenant) | 149 passed, 18 failed |
| Full contract, no selection | authenticated test host (one tenant for each test) | 162 passed, 5 failed |

The Local API host has one tenant for the whole run, so tests that need an own tenant or empty tables fail there by design (user directory, import, archive, migration). The authenticated test host is the valid full run. Its 5 failures are real:

1. Three tests of "entity revision and reverse-delta chain": ranks a completed issue with the exact commit before the caller limit; orders completed issues by calculated-version compatibility; keeps normal issue order when workspace version calculation fails. The .NET issue query returns no `codeCompatibility` and does not order by it. This feature is missing.
2. Two tests of "project discovery": empty visible-project list for a sentinel-only tenant; typed unavailable result for a missing project. The tenant already holds 2 entities and 1 relation, so the expected empty snapshot signature differs. It is not known if this is a harness limit or a leak in the host.

Follow-up: ISS_7H9BJP0QY687QV7K85TYR3K146.

## 2. Golden corpus re-recorded from the current TypeScript release

`bun src/record.ts` recorded all 780 cases (`cli`, `mcp`, `rpc` and `site` surfaces) from the current TypeScript release again, with PostgreSQL 16 for the `rpc` and `site` cases. The result is byte-equal to the committed files in `contract/golden`: `git status` shows no changed golden file. No difference had to be reviewed, and no rule was added or changed. `contract/intended-differences.json` is unchanged, so the strict checks (null versus absent, JSON types, array order, literal hashes, HTTP status, exit code) stay as they are. No defect was normalized away.

- `bun tools/check-drift.ts`: 756 of 756 ported cases match their golden files; 24 cases of not-yet-ported surfaces were not compared.
- `bun tools/test-vectors.ts --check`: test vectors are current.
- `bun tools/export-workflow-schema.ts --check`: `workflow-schema.json` is current.
- Parity against the .NET tool: `tools/check-slices.ts --release` ran every claimed parity case on empty tables against the Local API host. No parity case failed. The only failed step of that run was the release-mode coverage check.

## 3. Test suites

| Check | Result |
| --- | --- |
| `bun tools/check-slices.ts --release` | Fails in step "coverage" only (see "Open items"). All parity cases and both storage-driver steps pass. |
| `bun tools/src/coverage.ts` (development mode) | 250 claimed, 3 removed, 21 not yet ported, 0 unclassified |
| `bun test` in `tools` (`--timeout 120000`) | 104 pass, 0 fail |
| `dotnet test AgentLogbook.slnx`, whole solution, first run | 1459 passed, 40 failed. All failures are in `AgentLogbook.Storage.Postgres.Tests`: `57P03 the database system is in recovery mode` and `Exception while reading from stream`. The PostgreSQL test containers failed while the test projects ran in parallel on a busy Docker host. |
| `dotnet test tests/AgentLogbook.Storage.Postgres.Tests` alone | 205 passed, 0 failed |
| Other test projects in the whole run | Core 642, Instructions 116, Client 102, ProductionApi 39, AppHost 2, Api 130, Cli 241, Contract 12 (parity through Testcontainers), Hosting 10: all passed |
| `tests/verify-packed-tool.sh` | Passed: guide matches the pack metadata; `Arcmantle.AgentLogbook 0.1.0` installed, ran, and uninstalled |
| `tests/verify-packed-skeleton.sh` (with PostgreSQL) | Passed after one fix (below). Startup of `project-identity --json`: median 103 ms of 7 runs, limit 1000 ms |
| `bun tests/verify-api-image.ts` | Passed on the second run (see "Image that was tested") |

Two earlier tools-test failures were a 5-second timeout under load, and one error came from a missing `node_modules` in this worktree. They passed with a longer timeout and the dependencies of the main checkout.

Defect found and fixed in the gate: `tests/verify-packed-skeleton.sh` expected the command `context` to be unknown, but `context` is ported now, so the check failed with "an unported command was not rejected explicitly". The check now uses the removed command `daemon`, which the tool must refuse with `unknown command 'daemon'` and exit code 1.

## 4. Remaining `notYetPorted` groups of `contract/slices.json`

Ten groups, 21 surfaces. The acceptance criterion needs zero. None was small and local, so each has a follow-up issue under INIT_3HE813DWZ69ZBTMCHMJ2PGJZV3 that blocks this issue.

| Group | Surfaces | Reason | Follow-up |
| --- | --- | --- | --- |
| CLI family: fallback | `cli:(default)` | No case drives it. Its output is the general help. | ISS_7KRH0GRGHM82ZTWV9D1HFV2HHT |
| CLI family: meta | `cli:capabilities`, `cli:help` | The TypeScript output lists every command, and the .NET tool has a different command set. Needs exact intended-difference rules. | ISS_7KRH0GRGHM82ZTWV9D1HFV2HHT |
| CLI family: comments | `cli:comment` | The bare command prints the general help (same reason). | ISS_7KRH0GRGHM82ZTWV9D1HFV2HHT |
| CLI family: issue-breakdowns | `cli:issue-breakdown` | The bare command prints the general help (same reason). | ISS_7KRH0GRGHM82ZTWV9D1HFV2HHT |
| CLI family: plugin | `cli:agent init` | Replaced by `plugin install`. A removal rule needs a decision that a person approves. | ISS_3RXJ1XEGD59JWVQ0B92PX3PTRK |
| CLI family: auth | `cli:auth login` | The success path needs a device-code sign-in by a person against a real Azure tenant. | ISS_4MJRGVRT6883KSJPGCZ7JWT2ZB |
| CLI family: cloud | `cli:cloud migrate` | The success path needs a remote service and a remote saved login that no case can create. | ISS_7HY8S95XXB9NBA12RYXXTSE7KR |
| MCP tools | `initiative_bundle`, `issue_breakdown_approve`, `issue_breakdown_create`, `issue_breakdown_preview`, `resource_body`, `resource_create`, `tenant_rename` | No parity case calls them. The .NET MCP process tests cover them. | ISS_1QQ8JDGBZF9DDBF6E6HXCT1PWC |
| Website routes | `GET /api/project-debt`, `GET /api/project-graph`, `GET /api/projects`, `GET /api/snapshot`, `POST /__agent_issues/stop` | The .NET host has no handler for the four GET routes. The stop route belongs to the removed daemon and needs an approved removal. | ISS_24JQACR9CP8HZ9MV5H8A67J66C |
| Storage-driver groups | `storage:project-scoped snapshots` | Not claimed. Together with the 5 failing tests and the 6 partly claimed groups (release mode needs all tests of a group). | ISS_7H9BJP0QY687QV7K85TYR3K146 |

## Open items before cutover

- Zero not-yet-ported groups: 7 follow-up issues above. Release mode of `tools/src/coverage.ts` fails until they are done.
- Full contract: 5 failing tests (item 1).
- Person step: the manual host-installation check of ISS_52JH8NTSSZ9T9TDJ796F0M3V7A (install the packed tool and the Local plugin in a real agent host) is not done and is not recorded here. It needs a person.
- Person step: the sign-in of `auth login` against a real Azure tenant (ISS_4MJRGVRT6883KSJPGCZ7JWT2ZB), the approval of the `agent init` and stop-route removals.
- The registry digest of the CI image: this run tested a local build.

## Update: storage-driver contract closed (ISS_7H9BJP0QY687QV7K85TYR3K146)

- The full contract passes through HttpStore on the authenticated test host: 167 of 167. The three compatibility tests pass because the .NET issue query now takes a `retrievalContext`, returns `codeCompatibility` for completed issues, and orders them as the TypeScript store does (stable order, completed issues take the places of completed issues, no reorder when the context has diagnostics).
- The two project-discovery failures were a defect of the .NET host, not a harness limit and not a leak between tenants. `getProjectDiscovery` resolved the current project, and so registered the default project (2 entities, 1 relation) in a tenant that had none. The TypeScript store reads discovery tenant-wide without a project. The .NET read is now tenant-wide too. A second tenant never showed the data of the first.
- `contract/slices.json`: the six partly claimed groups claim all tests, the tests that need an own tenant or empty tables run on the authenticated test host, `project-scoped snapshots` is claimed by the slice `database-snapshot`, and the entry "Storage-driver groups" is removed from `notYetPorted`.
