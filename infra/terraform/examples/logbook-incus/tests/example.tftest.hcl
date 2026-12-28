mock_provider "azuread" {
  mock_data "azuread_client_config" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000005"
      tenant_id = "00000000-0000-4000-8000-000000000002"
    }
  }

  mock_data "azuread_service_principal" {
    defaults = {
      object_id = "00000000-0000-4000-8000-000000000061"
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

variables {
  entra_tenant_id       = "00000000-0000-4000-8000-000000000002"
  incus_address         = "https://incus.example.com:8443"
  public_domain         = "logbook.example.com"
  api_image             = "ghcr.io/arcmantle/logbook-api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  postgres_ipv4_address = "192.0.2.10"
  api_ipv4_address      = "192.0.2.20"
}

# Plan only: the shared data volume has prevent_destroy.
run "shared_server_and_logbook" {
  command = plan

  assert {
    condition = (
      output.service_url == "https://logbook.example.com" &&
      output.upstream_url == "http://192.0.2.20:8080" &&
      output.postgres_host == "192.0.2.10" &&
      output.database.control_database == "agent_logbook_control" &&
      output.database.data_database == "agent_logbook_data" &&
      length(output.admin_consent_commands) == 0
    )
    error_message = "The example must connect the Logbook API to the control and data databases of the shared PostgreSQL server."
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
      output.database.control_database == "logbook_control" &&
      output.database.data_database == "logbook_data"
    )
    error_message = "The example must pass the database names to the module."
  }
}
