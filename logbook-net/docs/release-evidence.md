# Release evidence: verification of the .NET API

Issue: ISS_33K2TRR6CK9CB98B8DC1FBY06W. Date of the run: 2026-12-11. Host: macOS, Apple silicon (arm64), Docker 27.1.1.

## Result

The checks that ran on a local machine pass, except the items that this file names. The first whole `dotnet test` run had 40 failures from a PostgreSQL container problem. The same project passed alone. One manual host-installation check needs a person. See "Open items before cutover".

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

## Test suites

| Check | Result |
| --- | --- |
| `bun test` in `tools` (`--timeout 120000`) | 104 pass, 0 fail |
| `dotnet test AgentLogbook.slnx`, whole solution, first run | 1459 passed, 40 failed. All failures are in `AgentLogbook.Storage.Postgres.Tests`: `57P03 the database system is in recovery mode` and `Exception while reading from stream`. The PostgreSQL test containers failed while the test projects ran in parallel on a busy Docker host. |
| `dotnet test tests/AgentLogbook.Storage.Postgres.Tests` alone | 205 passed, 0 failed |
| Other test projects in the whole run | Core 642, Instructions 116, Client 102, ProductionApi 39, AppHost 2, Api 130, Cli 241, Contract 12 (golden files through Testcontainers), Hosting 10: all passed |
| `tests/verify-packed-tool.sh` | Passed: guide matches the pack metadata; `Arcmantle.AgentLogbook 0.1.0` installed, ran, and uninstalled |
| `tests/verify-packed-skeleton.sh` (with PostgreSQL) | Passed. Startup of `project-identity --json`: median 103 ms of 7 runs, limit 1000 ms |
| `bun tests/verify-api-image.ts` | Passed on the second run (see "Image that was tested") |

Two earlier tools-test failures were a 5-second timeout under load, and one error came from a missing `node_modules` in this worktree. They passed with a longer timeout and the dependencies of the main checkout.

`tests/verify-packed-skeleton.sh` checks that the removed command `daemon` is refused with `unknown command 'daemon'` and exit code 1.

## Open items before cutover

- Person step: the manual host-installation check of ISS_52JH8NTSSZ9T9TDJ796F0M3V7A (install the packed tool and the Local plugin in a real agent host) is not done and is not recorded here. It needs a person.
- Person step: the sign-in of `auth login` against a real Azure tenant (ISS_4MJRGVRT6883KSJPGCZ7JWT2ZB).
- The registry digest of the CI image: this run tested a local build.
