mock_provider "azuread" {
  override_during = plan

  mock_data "azuread_client_config" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000005"
      tenant_id = "00000000-0000-4000-8000-000000000002"
    }
  }

  # An existing registration with every setting that sign-in needs, and one SPA redirect URI of an earlier deployment.
  mock_data "azuread_application" {
    defaults = {
      id                             = "/applications/00000000-0000-4000-8000-000000000031"
      identifier_uris                = ["api://00000000-0000-4000-8000-000000000004"]
      fallback_public_client_enabled = true
      api = [{
        requested_access_token_version = 2
        oauth2_permission_scopes       = [{ value = "access_as_user" }]
      }]
      single_page_application = [{ redirect_uris = ["https://old.example.com/"] }]
    }
  }

  mock_data "azuread_service_principal" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000032"
    }
  }

  mock_resource "azuread_application_registration" {
    defaults = {
      id        = "/applications/00000000-0000-4000-8000-000000000041"
      client_id = "00000000-0000-4000-8000-000000000003"
    }
  }

  mock_resource "azuread_service_principal" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000042"
    }
  }
}

mock_provider "incus" {}

mock_provider "random" {}

override_data {
  target          = data.azuread_service_principal.microsoft_graph
  override_during = plan
  values = {
    object_id = "00000000-0000-4000-8000-000000000061"
  }
}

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
}

run "entra_app_registration" {
  command = plan

  variables {
    user_roles = { "00000000-0000-4000-8000-000000000051" = "admin" }
  }

  assert {
    condition = (
      azuread_application_registration.logbook[0].requested_access_token_version == 2 &&
      azuread_application_registration.logbook[0].sign_in_audience == "AzureADMyOrg" &&
      azuread_application_permission_scope.access_as_user[0].value == "access_as_user" &&
      azuread_application_identifier_uri.logbook[0].identifier_uri == "api://00000000-0000-4000-8000-000000000003" &&
      azuread_application_fallback_public_client.logbook[0].enabled &&
      azuread_service_principal.logbook[0].app_role_assignment_required &&
      [for role in azuread_application_app_role.logbook : role.value] == ["Logbook.Admin", "Logbook.Reader", "Logbook.Writer"]
    )
    error_message = "The app registration must issue v2 tokens with the access_as_user scope, device-code sign-in, required assignment, and the three roles."
  }

  assert {
    condition = (
      azuread_application_redirect_uris.site[0].type == "SPA" &&
      azuread_application_redirect_uris.site[0].redirect_uris == toset(["https://logbook.example.com/"])
    )
    error_message = "The site must sign in with the public HTTPS domain as its SPA redirect URI."
  }

  assert {
    condition = (
      azuread_app_role_assignment.users["00000000-0000-4000-8000-000000000051"].app_role_id == "7e8f467f-8d34-416e-9a54-4bb29c31be78" &&
      azuread_app_role_assignment.users["00000000-0000-4000-8000-000000000051"].resource_object_id == "00000000-0000-4000-8000-000000000042"
    )
    error_message = "user_roles must assign the role of the app registration."
  }

  # Users cannot consent when assignment is required, so a Reader or Writer needs this to sign in.
  assert {
    condition = (
      azuread_service_principal_delegated_permission_grant.api[0].service_principal_object_id == "00000000-0000-4000-8000-000000000042" &&
      azuread_service_principal_delegated_permission_grant.api[0].resource_service_principal_object_id == "00000000-0000-4000-8000-000000000042" &&
      azuread_service_principal_delegated_permission_grant.api[0].claim_values == toset(["access_as_user"]) &&
      azuread_service_principal_delegated_permission_grant.api[0].user_object_id == null &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].service_principal_object_id == "00000000-0000-4000-8000-000000000042" &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].resource_service_principal_object_id == "00000000-0000-4000-8000-000000000061" &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].claim_values == toset(["openid", "profile", "offline_access"]) &&
      length(output.admin_consent_commands) == 0
    )
    error_message = "A new app registration must get tenant-wide consent for its own scope and the sign-in scopes."
  }
}

run "consent_left_to_an_administrator" {
  command = plan

  variables {
    grant_admin_consent = false
  }

  assert {
    condition = (
      length(azuread_service_principal_delegated_permission_grant.api) == 0 &&
      length(azuread_service_principal_delegated_permission_grant.sign_in) == 0 &&
      output.admin_consent_commands == tolist([
        "az ad app permission grant --id 00000000-0000-4000-8000-000000000003 --api 00000000-0000-4000-8000-000000000003 --scope access_as_user",
        "az ad app permission grant --id 00000000-0000-4000-8000-000000000003 --api 00000003-0000-0000-c000-000000000000 --scope \"openid profile offline_access\"",
      ])
    )
    error_message = "Without the grants, the module must say which commands an administrator runs."
  }
}

run "existing_app_registration" {
  command = plan

  variables {
    existing_entra_client_id = "00000000-0000-4000-8000-000000000004"
    user_roles               = { "00000000-0000-4000-8000-000000000051" = "writer" }
  }

  assert {
    condition = (
      length(azuread_application_registration.logbook) == 0 &&
      length(azuread_service_principal.logbook) == 0 &&
      alltrue([for role in azuread_application_app_role.logbook : role.application_id == "/applications/00000000-0000-4000-8000-000000000031"]) &&
      azuread_app_role_assignment.users["00000000-0000-4000-8000-000000000051"].resource_object_id == "00000000-0000-4000-8000-000000000032" &&
      incus_instance.api.config["environment.ENTRA_CLIENT_ID"] == "00000000-0000-4000-8000-000000000004"
    )
    error_message = "With an existing app registration, the module must manage its app roles and assignments, and the API must use it."
  }

  assert {
    condition = (
      azuread_application_redirect_uris.site[0].application_id == "/applications/00000000-0000-4000-8000-000000000031" &&
      azuread_application_redirect_uris.site[0].redirect_uris == toset(["https://old.example.com/", "https://logbook.example.com/"])
    )
    error_message = "The module must add the public domain and keep the SPA redirect URIs that the registration has."
  }

  assert {
    condition = (
      length(azuread_service_principal_delegated_permission_grant.api) == 0 &&
      length(azuread_service_principal_delegated_permission_grant.sign_in) == 0 &&
      length(output.admin_consent_commands) == 2
    )
    error_message = "An existing registration may already have consent, so the module must not grant it unasked."
  }
}

run "existing_app_registration_with_consent" {
  command = plan

  variables {
    existing_entra_client_id      = "00000000-0000-4000-8000-000000000004"
    grant_admin_consent           = true
    manage_existing_redirect_uris = false
  }

  assert {
    condition = (
      azuread_service_principal_delegated_permission_grant.api[0].service_principal_object_id == "00000000-0000-4000-8000-000000000032" &&
      azuread_service_principal_delegated_permission_grant.sign_in[0].service_principal_object_id == "00000000-0000-4000-8000-000000000032" &&
      length(azuread_application_redirect_uris.site) == 0
    )
    error_message = "Consent and redirect URI management of an existing registration must be configurable."
  }
}

run "existing_app_registration_without_sign_in_settings_is_refused" {
  command = plan

  variables {
    existing_entra_client_id = "00000000-0000-4000-8000-000000000004"
  }

  override_data {
    target = data.azuread_application.existing
    values = {
      id                             = "/applications/00000000-0000-4000-8000-000000000031"
      identifier_uris                = []
      fallback_public_client_enabled = false
      api                            = []
      single_page_application        = []
    }
  }

  expect_failures = [data.azuread_application.existing]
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

  # The exact set of settings: no managed identity setting and no database setup setting.
  assert {
    condition = (
      toset([for key in keys(incus_instance.api.config) : trimprefix(nonsensitive(key), "environment.") if startswith(nonsensitive(key), "environment.")]) == toset(["CONTROL_DATABASE_URL", "DATABASE_URL", "DATABASE_PASSWORD", "ENTRA_TENANT_ID", "ENTRA_CLIENT_ID", "HOST", "PORT"]) &&
      incus_instance.api.config["environment.CONTROL_DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/agent_logbook_control?sslmode=disable" &&
      incus_instance.api.config["environment.DATABASE_URL"] == "postgres://agent_logbook_runtime@192.0.2.10:5432/agent_logbook_data?sslmode=disable" &&
      nonsensitive(incus_instance.api.config["environment.DATABASE_PASSWORD"]) == "test-runtime-password" &&
      incus_instance.api.config["environment.ENTRA_TENANT_ID"] == "00000000-0000-4000-8000-000000000002" &&
      incus_instance.api.config["environment.ENTRA_CLIENT_ID"] == "00000000-0000-4000-8000-000000000003" &&
      incus_instance.api.config["environment.PORT"] == "8080"
    )
    error_message = "The API must get only the runtime login and the Entra settings."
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
      !strcontains(jsonencode([output.service_url, output.upstream_url, output.api_instance_name, output.entra_client_id, output.entra_tenant_id, output.database]), secret)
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

run "unknown_role_is_refused" {
  command = plan

  variables {
    user_roles = { "00000000-0000-4000-8000-000000000051" = "owner" }
  }

  expect_failures = [var.user_roles]
}
