mock_provider "incus" {}

mock_provider "random" {}

override_resource {
  target          = random_password.database["runtime"]
  override_during = plan
  values = {
    result = "test-runtime-password"
  }
}

override_resource {
  target          = random_password.database["migration"]
  override_during = plan
  values = {
    result = "test-migration-password"
  }
}

variables {
  public_domain           = "logbook.example.com"
  api_image               = "ghcr.io/arcmantle/logbook-api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  ipv4_address            = "192.0.2.20"
  database_host           = "192.0.2.10"
  database_admin_password = "test-admin-password"
  oidc_issuer             = "https://auth.example.com"
  oidc_client_id          = "logbook-web-client"
  oidc_audience           = "logbook-project-id"
}

run "api_container" {
  command = plan

  assert {
    condition = (
      incus_instance.api.name == "logbook-api" &&
      incus_instance.api.image == "ghcr:arcmantle/logbook-api@sha256:1111111111111111111111111111111111111111111111111111111111111111" &&
      one(incus_instance.api.device).properties == tomap({ name = "eth0", network = "incusbr0", "ipv4.address" = "192.0.2.20" }) &&
      incus_instance.api.config["oci.uid"] == "1654" &&
      incus_instance.api.config["oci.gid"] == "1654" &&
      incus_instance.api.config["boot.autostart"] == "true" &&
      incus_instance.api.config["boot.autorestart"] == "true" &&
      output.upstream_url == "http://192.0.2.20:8080" &&
      output.service_url == "https://logbook.example.com"
    )
    error_message = "The API must run the exact image as a non-root user on a static address, port 8080, and restart."
  }

  # The exact set of settings: no Entra settings, no managed identity setting, and no database setup setting.
  assert {
    condition = (
      toset([for key in keys(incus_instance.api.config) : trimprefix(nonsensitive(key), "environment.") if startswith(nonsensitive(key), "environment.")]) == toset([
        "CONTROL_DATABASE_URL",
        "DATABASE_URL",
        "DATABASE_PASSWORD",
        "OIDC_ISSUER",
        "OIDC_AUDIENCE",
        "OIDC_CLIENT_ID",
        "OIDC_SCOPES",
        "ACCESS_APPROVAL_MODE",
        "HOST",
        "PORT",
      ]) &&
      incus_instance.api.config["environment.CONTROL_DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/agent_logbook_control?sslmode=disable" &&
      incus_instance.api.config["environment.DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/agent_logbook_data?sslmode=disable" &&
      nonsensitive(incus_instance.api.config["environment.DATABASE_PASSWORD"]) == "test-runtime-password" &&
      incus_instance.api.config["environment.OIDC_ISSUER"] == "https://auth.example.com" &&
      incus_instance.api.config["environment.OIDC_AUDIENCE"] == "logbook-project-id" &&
      incus_instance.api.config["environment.OIDC_CLIENT_ID"] == "logbook-web-client" &&
      incus_instance.api.config["environment.OIDC_SCOPES"] == "openid profile email offline_access" &&
      incus_instance.api.config["environment.ACCESS_APPROVAL_MODE"] == "required" &&
      incus_instance.api.config["environment.PORT"] == "8080"
    )
    error_message = "The API must get the runtime login, generic OIDC settings, and default ACCESS_APPROVAL_MODE=required."
  }

  assert {
    condition = (
      strcontains(incus_instance.api.exec["10-wait-ready"].command[2], "GET /health/ready") &&
      strcontains(incus_instance.api.exec["10-wait-ready"].command[2], "/dev/tcp/$API_ADDRESS/8080") &&
      incus_instance.api.exec["10-wait-ready"].environment["API_ADDRESS"] == "192.0.2.20" &&
      incus_instance.api.exec["10-wait-ready"].uid == 1654
    )
    error_message = "The apply must succeed only when the API is ready on its static address."
  }
}

run "optional_oidc_and_approval_settings" {
  command = plan

  variables {
    oidc_issuer             = "https://login.microsoftonline.com/00000000-0000-4000-8000-000000000002/v2.0"
    oidc_client_id          = "00000000-0000-4000-8000-000000000003"
    oidc_cli_client_id      = "00000000-0000-4000-8000-000000000009"
    oidc_audience           = "00000000-0000-4000-8000-000000000003"
    oidc_scopes             = ["openid", "profile", "email", "offline_access", "api://00000000-0000-4000-8000-000000000003/access_as_user"]
    oidc_subject_claim      = "oid"
    access_approval_mode    = "auto"
    bootstrap_admin_email   = "admin@example.com"
    bootstrap_admin_subject = "00000000-0000-4000-8000-000000000051"
  }

  assert {
    condition = (
      incus_instance.api.config["environment.OIDC_ISSUER"] == "https://login.microsoftonline.com/00000000-0000-4000-8000-000000000002/v2.0" &&
      incus_instance.api.config["environment.OIDC_CLIENT_ID"] == "00000000-0000-4000-8000-000000000003" &&
      incus_instance.api.config["environment.OIDC_CLI_CLIENT_ID"] == "00000000-0000-4000-8000-000000000009" &&
      incus_instance.api.config["environment.OIDC_AUDIENCE"] == "00000000-0000-4000-8000-000000000003" &&
      incus_instance.api.config["environment.OIDC_SCOPES"] == "openid profile email offline_access api://00000000-0000-4000-8000-000000000003/access_as_user" &&
      incus_instance.api.config["environment.OIDC_SUBJECT_CLAIM"] == "oid" &&
      incus_instance.api.config["environment.ACCESS_APPROVAL_MODE"] == "auto" &&
      incus_instance.api.config["environment.BOOTSTRAP_ADMIN_EMAIL"] == "admin@example.com" &&
      incus_instance.api.config["environment.BOOTSTRAP_ADMIN_SUBJECT"] == "00000000-0000-4000-8000-000000000051" &&
      incus_instance.setup.exec["10-setup"].environment["OIDC_CLI_CLIENT_ID"] == "00000000-0000-4000-8000-000000000009" &&
      incus_instance.setup.exec["10-setup"].environment["OIDC_SUBJECT_CLAIM"] == "oid" &&
      incus_instance.setup.exec["10-setup"].environment["ACCESS_APPROVAL_MODE"] == "auto" &&
      incus_instance.setup.exec["10-setup"].environment["BOOTSTRAP_ADMIN_EMAIL"] == "admin@example.com" &&
      incus_instance.setup.exec["10-setup"].environment["BOOTSTRAP_ADMIN_SUBJECT"] == "00000000-0000-4000-8000-000000000051"
    )
    error_message = "Optional OIDC, approval mode, and bootstrap admin settings must reach both the API and setup environments."
  }
}

run "isolated_database_and_setup" {
  command = plan

  assert {
    condition = (
      incus_instance.database.image == "docker:library/postgres:16-alpine" &&
      strcontains(incus_instance.database.exec["10-create-databases"].command[2], "for database in \"$CONTROL_DATABASE\" \"$DATA_DATABASE\"; do") &&
      strcontains(incus_instance.database.exec["10-create-databases"].command[2], "createdb \"$database\"") &&
      nonsensitive(incus_instance.database.exec["10-create-databases"].environment["CONTROL_DATABASE"]) == "agent_logbook_control" &&
      nonsensitive(incus_instance.database.exec["10-create-databases"].environment["DATA_DATABASE"]) == "agent_logbook_data" &&
      incus_instance.database.exec["10-create-databases"].environment["PGHOST"] == "192.0.2.10" &&
      incus_instance.database.exec["10-create-databases"].environment["PGUSER"] == "postgres" &&
      nonsensitive(incus_instance.database.exec["10-create-databases"].environment["PGPASSWORD"]) == "test-admin-password" &&
      output.database == { control_database = "agent_logbook_control", data_database = "agent_logbook_data", owner_role = "agent_logbook_owner", runtime = "agent_logbook_runtime", migration = "agent_logbook_migration" }
    )
    error_message = "The module must create the control and data databases on the shared server."
  }

  assert {
    condition = (
      incus_instance.setup.image == incus_instance.api.image &&
      incus_instance.setup.config["oci.uid"] == "1654" &&
      incus_instance.setup.exec["10-setup"].command == tolist(["dotnet", "AgentLogbook.ProductionApi.dll", "--setup-only"]) &&
      incus_instance.setup.exec["10-setup"].uid == 1654 &&
      incus_instance.setup.exec["10-setup"].working_dir == "/app" &&
      !strcontains(jsonencode(nonsensitive(incus_instance.setup.config)), "password")
    )
    error_message = "The setup must run --setup-only once with the API image and keep no secret in the instance settings."
  }

  assert {
    condition = (
      nonsensitive(incus_instance.setup.exec["10-setup"].environment["DATABASE_PASSWORD"]) == "test-runtime-password" &&
      nonsensitive(incus_instance.setup.exec["10-setup"].environment["DATABASE_MIGRATION_PASSWORD"]) == "test-migration-password" &&
      nonsensitive(incus_instance.setup.exec["10-setup"].environment["DATABASE_SETUP_PASSWORD"]) == "test-admin-password" &&
      !contains(keys(nonsensitive(incus_instance.setup.exec["10-setup"].environment)), "DATABASE_MANAGED_IDENTITY_CLIENT_ID") &&
      incus_instance.setup.exec["10-setup"].environment["CONTROL_DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/agent_logbook_control?sslmode=disable" &&
      incus_instance.setup.exec["10-setup"].environment["DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/agent_logbook_data?sslmode=disable" &&
      jsondecode(incus_instance.setup.exec["10-setup"].environment["DATABASE_SETUP_CONFIG"]) == {
        database_url = "postgres://192.0.2.10:5432/agent_logbook_data?sslmode=disable"
        owner_role   = "agent_logbook_owner"
        identities = {
          setup     = { role = "postgres" }
          runtime   = { role = "agent_logbook_runtime" }
          migration = { role = "agent_logbook_migration" }
        }
      }
    )
    error_message = "The setup must get three different passwords and the setup configuration of the API."
  }

  assert {
    condition = alltrue([
      for secret in ["test-admin-password", "test-runtime-password", "test-migration-password"] :
      !strcontains(jsonencode([output.service_url, output.upstream_url, output.api_instance_name, output.database]), secret)
    ])
    error_message = "No output may hold a password."
  }
}

run "configured_database_names" {
  command = plan

  variables {
    control_database_name = "logbook_control"
    data_database_name    = "logbook_data"
  }

  assert {
    condition = (
      nonsensitive(incus_instance.database.exec["10-create-databases"].environment["CONTROL_DATABASE"]) == "logbook_control" &&
      nonsensitive(incus_instance.database.exec["10-create-databases"].environment["DATA_DATABASE"]) == "logbook_data" &&
      incus_instance.api.config["environment.CONTROL_DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/logbook_control?sslmode=disable" &&
      incus_instance.api.config["environment.DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/logbook_data?sslmode=disable" &&
      incus_instance.setup.exec["10-setup"].environment["CONTROL_DATABASE_URL"] == incus_instance.api.config["environment.CONTROL_DATABASE_URL"] &&
      jsondecode(incus_instance.setup.exec["10-setup"].environment["DATABASE_SETUP_CONFIG"]).database_url == "postgres://192.0.2.10:5432/logbook_data?sslmode=disable" &&
      output.database.control_database == "logbook_control" &&
      output.database.data_database == "logbook_data"
    )
    error_message = "The configured database names must reach the database helper, the setup, and the API."
  }
}

run "one_database_for_control_and_data_is_refused" {
  command = plan

  variables {
    control_database_name = "logbook"
    data_database_name    = "logbook"
  }

  expect_failures = [var.data_database_name]
}

run "server_database_is_refused" {
  command = plan

  variables {
    control_database_name = "postgres"
  }

  expect_failures = [var.control_database_name]
}

run "database_name_with_shell_text_is_refused" {
  command = plan

  variables {
    data_database_name = "data; drop database postgres"
  }

  expect_failures = [var.data_database_name]
}

run "image_without_digest_is_refused" {
  command = plan

  variables {
    api_image = "ghcr.io/arcmantle/logbook-api:latest"
  }

  expect_failures = [var.api_image]
}

run "public_domain_with_scheme_is_refused" {
  command = plan

  variables {
    public_domain = "https://logbook.example.com"
  }

  expect_failures = [var.public_domain]
}

run "non_https_oidc_issuer_is_refused" {
  command = plan

  variables {
    oidc_issuer = "http://auth.example.com"
  }

  expect_failures = [var.oidc_issuer]
}

run "invalid_access_approval_mode_is_refused" {
  command = plan

  variables {
    access_approval_mode = "open"
  }

  expect_failures = [var.access_approval_mode]
}

run "empty_oidc_scopes_is_refused" {
  command = plan

  variables {
    oidc_scopes = []
  }

  expect_failures = [var.oidc_scopes]
}

run "invalid_bootstrap_admin_email_is_refused" {
  command = plan

  variables {
    bootstrap_admin_email = "not-an-email"
  }

  expect_failures = [var.bootstrap_admin_email]
}
